#pragma once
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <algorithm>
#include <vector>

// The parent supplies a completed, private local file. No URL source resolver,
// streaming playlists or credentials in the audio process.
namespace voice {
using Microsoft::WRL::ComPtr;
using Time = LONGLONG;
constexpr Time ticksPerMillisecond = 10000;
constexpr Time maxMilliseconds = 86400000;
struct BadSource {};
struct DecodeError {};
inline void decodeCheck(HRESULT hr) {
    if (FAILED(hr)) throw DecodeError{};
}

inline bool localFile(const std::wstring& path) {
    if (path.size() < 4 || path[1] != L':' || path[2] != L'\\' ||
        path.find_first_of(L":/?*\r\n\t", 2) != path.npos) return false;
    const wchar_t root[]{path.front(), L':', L'\\', 0};
    switch (GetDriveTypeW(root)) {
        case DRIVE_FIXED: case DRIVE_REMOVABLE: case DRIVE_RAMDISK: break;
        default: return false;
    }
    WIN32_FILE_ATTRIBUTE_DATA attr{};
    if (!GetFileAttributesExW(path.c_str(), GetFileExInfoStandard, &attr) ||
        (attr.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) ||
        attr.nFileSizeHigh || attr.nFileSizeLow < 12 || attr.nFileSizeLow > 64 * 1024 * 1024) return false;
    return true;
}

class Decoder {
    ComPtr<IMFSourceReader> reader;
    std::vector<BYTE> pcm;
    size_t nextByte = 0;
    Time target = 0;
    bool exhausted = false;
    bool formatLocked = false;
    bool adts = false;
    UINT32 emptyReads = 0;
    static constexpr DWORD stream = static_cast<DWORD>(MF_SOURCE_READER_FIRST_AUDIO_STREAM);

    // The system ADTS reader estimates VBR duration from the first frames,
    // which can be very different from the duration of speech. For short clips
    // count the 1024-sample blocks using a single reusable buffer.
    static Time adtsDuration(IMFByteStream* file) {
        QWORD size = 0;
        if (FAILED(file->GetLength(&size)) || size > 8 * 1024 * 1024) return 0;
        static constexpr UINT32 rates[]{96000,88200,64000,48000,44100,32000,24000,22050,16000,12000,11025,8000,7350};
        BYTE buf[32768];
        QWORD offset = 0;
        Time samples = 0;
        UINT32 rate = 0;
        while (offset < size) {
            ULONG n{};
            decodeCheck(file->SetCurrentPosition(offset));
            decodeCheck(file->Read(buf,sizeof(buf),&n));
            if (n < 7) return 0;
            ULONG i = 0;
            while (i + 7 <= n) {
                const auto* p = buf + i;
                const UINT32 sr = (p[2] >> 2) & 15;
                if (p[0] != 0xff || (p[1] & 0xf6) != 0xf0 || sr >= std::size(rates)) return 0;
                if (!rate) rate = rates[sr];
                if (rates[sr] != rate) return 0;
                const ULONG bytes = ((p[3] & 3) << 11) | (p[4] << 3) | (p[5] >> 5);
                if (bytes < 7 || offset + bytes > size) return 0;
                samples += ((p[6] & 3) + 1) * 1024;
                offset += bytes;
                i += bytes;
            }
        }
        return rate ? (samples * 1000 + rate / 2) / rate : 0;
    }

    // Restrict the byte stream to audio containers. A missing extension is
    // common on NIM, and a .bin file may contain ordinary AAC or M4A data.
    void identify(IMFByteStream* file) {
        unsigned char bytes[16]{};
        ULONG count = 0;
        decodeCheck(file->Read(bytes, sizeof(bytes), &count));
        decodeCheck(file->SetCurrentPosition(0));
        if (count < 12) throw BadSource{};
        const wchar_t* type = nullptr;
        if (!memcmp(bytes,"RIFF",4) && !memcmp(bytes+8,"WAVE",4)) type = L"audio/wav";
        else if (!memcmp(bytes+4,"ftyp",4) || !memcmp(bytes+4,"moov",4) ||
                 !memcmp(bytes+4,"mdat",4)) type = L"audio/mp4";
        else if (bytes[0] == 0xff && (bytes[1] & 0xf6) == 0xf0) {
            type = L"audio/aac";
            adts = true;
            duration = adtsDuration(file);
            decodeCheck(file->SetCurrentPosition(0));
        }
        else if (!memcmp(bytes,"ID3",3) || (bytes[0] == 0xff && (bytes[1] & 0xe0) == 0xe0)) type = L"audio/mpeg";
        else if (!memcmp(bytes,"fLaC",4)) type = L"audio/flac";
        else if (!memcmp(bytes,"#!AMR",5)) type = L"audio/amr";
        else if (!memcmp(bytes,"OggS",4)) type = L"audio/ogg";
        else throw DecodeError{};
        ComPtr<IMFAttributes> attrs;
        if (SUCCEEDED(file->QueryInterface(IID_PPV_ARGS(&attrs))))
            attrs->SetString(MF_BYTESTREAM_CONTENT_TYPE, type);
    }

    void readFormat() {
        ComPtr<IMFMediaType> current;
        decodeCheck(reader->GetCurrentMediaType(stream, &current));
        UINT32 channels = 0, rate = 0, bits = 0;
        decodeCheck(current->GetUINT32(MF_MT_AUDIO_NUM_CHANNELS, &channels));
        decodeCheck(current->GetUINT32(MF_MT_AUDIO_SAMPLES_PER_SECOND, &rate));
        decodeCheck(current->GetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE, &bits));
        if (bits != 16 || channels == 0 || channels > 2 || rate < 7350 || rate > 192000) throw DecodeError{};
        if (formatLocked && (rate != format.nSamplesPerSec || channels != format.nChannels)) throw DecodeError{};
        format = { WAVE_FORMAT_PCM, static_cast<WORD>(channels), rate, rate * channels * 2,
                   static_cast<WORD>(channels * 2), 16, 0 };
    }
    void read() {
        DWORD flags{};
        Time timestamp{};
        ComPtr<IMFSample> sample;
        decodeCheck(reader->ReadSample(stream, 0, nullptr, &flags, &timestamp, &sample));
        if (flags & MF_SOURCE_READERF_ERROR) throw DecodeError{};
        // The raw AAC decoder can only finalize its sample rate and channel
        // count with the first decoded frame. Keep that frame.
        if (flags & MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED) readFormat();
        if (flags & MF_SOURCE_READERF_ENDOFSTREAM) exhausted = true;
        if (!sample) {
            if (++emptyReads > 64) throw DecodeError{};
            return;
        }
        emptyReads = 0;
        ComPtr<IMFMediaBuffer> block;
        decodeCheck(sample->ConvertToContiguousBuffer(&block));
        DWORD length{};
        decodeCheck(block->GetCurrentLength(&length));
        if (length > 2 * 1024 * 1024 || length % format.nBlockAlign != 0) throw DecodeError{};
        // A compressed source may land earlier than requested. Discard only
        // the seek preroll. At t=0 always include sample zero, even if the
        // demuxer reports a negative codec timestamp.
        size_t skip = 0;
        if (target > 0 && timestamp < target) {
            if (timestamp < -maxMilliseconds * ticksPerMillisecond) throw DecodeError{};
            Time frames = ((target - timestamp) * format.nSamplesPerSec + 5000000) / 10000000;
            if (frames >= length / format.nBlockAlign) return;
            skip = static_cast<size_t>(frames) * format.nBlockAlign;
        }
        target = 0;
        if (length == 0) return;
        formatLocked = true;
        const size_t offset = pcm.size();
        pcm.resize(offset + length - skip);
        BYTE* data = nullptr;
        decodeCheck(block->Lock(&data, nullptr, nullptr));
        memcpy(pcm.data() + offset, data + skip, length - skip);
        decodeCheck(block->Unlock());
    }

public:
    WAVEFORMATEX format{};
    Time duration = 0;
    Time base = 0;

    Decoder(const std::wstring& path, Time begin) {
        if (!localFile(path)) throw BadSource{};
        ComPtr<IMFByteStream> file;
        decodeCheck(MFCreateFile(MF_ACCESSMODE_READ, MF_OPENMODE_FAIL_IF_NOT_EXIST, MF_FILEFLAGS_NONE,
                                 path.c_str(), &file));
        identify(file.Get());
        decodeCheck(MFCreateSourceReaderFromByteStream(file.Get(), nullptr, &reader));
        decodeCheck(reader->SetStreamSelection(static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS), FALSE));
        decodeCheck(reader->SetStreamSelection(stream, TRUE));
        ComPtr<IMFMediaType> media;
        decodeCheck(MFCreateMediaType(&media));
        decodeCheck(media->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Audio));
        decodeCheck(media->SetGUID(MF_MT_SUBTYPE, MFAudioFormat_PCM));
        decodeCheck(media->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE,16));
        decodeCheck(reader->SetCurrentMediaType(stream, nullptr, media.Get()));
        readFormat();

        PROPVARIANT info{};
        if (!duration && SUCCEEDED(reader->GetPresentationAttribute(static_cast<DWORD>(MF_SOURCE_READER_MEDIASOURCE), MF_PD_DURATION, &info))
            && info.vt == VT_UI8 && info.uhVal.QuadPart <= maxMilliseconds * ticksPerMillisecond)
            duration = (info.uhVal.QuadPart + 5000) / ticksPerMillisecond;
        PropVariantClear(&info);

        base = duration > 0 && begin >= duration ? 0 : begin;
        if (base > 0) {
            target = base * ticksPerMillisecond;
            PROPVARIANT position{};
            position.vt = VT_I8;
            position.hVal.QuadPart = target;
            // Non-seekable local files are read up to the target. The discard
            // loop in prepare also checks for cancellation between samples.
            if (!adts) reader->SetCurrentPosition(GUID_NULL, position);
        }
        pcm.reserve(format.nAvgBytesPerSec / 3);
    }

    size_t buffered() const { return (pcm.size() - nextByte) / format.nBlockAlign; }
    bool drained() const { return exhausted && !buffered(); }

    // Decode only a short window, not the entire recording. The render loop
    // submits audio first and then replenishes this reservoir on its own thread.
    bool prepare(HANDLE command) {
        if (exhausted || buffered() >= format.nSamplesPerSec / 8) return true;
        if (nextByte) {
            pcm.erase(pcm.begin(), pcm.begin() + nextByte);
            nextByte = 0;
        }
        while (!exhausted && buffered() < format.nSamplesPerSec / 4) {
            if (WaitForSingleObject(command, 0) == WAIT_OBJECT_0) return false;
            read();
        }
        return true;
    }
    void copy(BYTE* dest, size_t frames) {
        const size_t bytes = frames * format.nBlockAlign;
        memcpy(dest, pcm.data() + nextByte, bytes);
        nextByte += bytes;
    }
};
} // namespace voice
