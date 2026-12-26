#pragma once
#include <audioclient.h>
#include <mmdeviceapi.h>
#include <memory>
#include "VoiceDecoder.h"

namespace voice {
struct OutputError {};
inline void outputCheck(HRESULT hr) {
    if (FAILED(hr)) throw OutputError{};
}
struct Event {
    HANDLE handle;
    explicit Event(bool manual = false) : handle(CreateEventW(nullptr, manual, FALSE, nullptr)) {
        if (!handle) throw OutputError{};
    }
    Event(const Event&) = delete;
    Event& operator=(const Event&) = delete;
    ~Event() { CloseHandle(handle); }
};

enum class Mode { normal, testClock, silentEndpoint };

class Output {
    const Mode mode;
    const UINT32 rate;
    const UINT32 stride;
    const UINT32 leadingFrames;
    Event refill;
    ComPtr<IAudioClient> client;
    ComPtr<IAudioRenderClient> render;
    UINT32 capacity{};
    UINT64 startedAt{}, lastChange{};
    UINT64 submitted{}, consumed{};
    std::vector<BYTE> scratch;
    bool running = false;

    // For marker checks inspect exactly the buffer submitted by the same
    // fill path. A fake clock never opens a device, and the optional endpoint
    // check discards every frame using the Windows SILENT flag.
    void inspect(const BYTE* buffer, UINT32 count) {
        for (UINT32 i = 0; i < count; ++i) {
            short sample;
            memcpy(&sample,buffer + i * stride,sizeof(sample));
            const int magnitude = std::abs(static_cast<int>(sample));
            if (magnitude > 4915) ++tail;
            else if (magnitude > 1147) ++head;
        }
    }

    UINT32 padding() {
        UINT32 queued{};
        const auto now = GetTickCount64();
        if (mode == Mode::testClock) {
            const UINT64 elapsed = running ? (now - startedAt) * rate / 1000 : 0;
            queued = elapsed < submitted ? static_cast<UINT32>(submitted - elapsed) : 0;
        } else {
            outputCheck(client->GetCurrentPadding(&queued));
        }
        if (queued > capacity || queued > submitted) throw OutputError{};
        const auto position = submitted - queued;
        if (!running || consumed != position) lastChange = now;
        else if (now - lastChange > 3000) throw OutputError{};
        consumed = position;
        return queued;
    }

public:
    Time head = 0, tail = 0;
    Output(Mode selected, const WAVEFORMATEX& format, bool cold)
        : mode(selected), rate(format.nSamplesPerSec), stride(format.nBlockAlign),
          leadingFrames(cold ? rate / 10 : 0) {
        if (mode == Mode::testClock) {
            capacity = rate * 15 / 100;
            scratch.resize(capacity * stride);
            return;
        }
        ComPtr<IMMDeviceEnumerator> devices;
        ComPtr<IMMDevice> endpoint;
        outputCheck(CoCreateInstance(__uuidof(MMDeviceEnumerator), nullptr, CLSCTX_INPROC_SERVER,
                                     IID_PPV_ARGS(&devices)));
        outputCheck(devices->GetDefaultAudioEndpoint(eRender,eMultimedia,&endpoint));
        outputCheck(endpoint->Activate(__uuidof(IAudioClient), CLSCTX_ALL, nullptr,
                                      reinterpret_cast<void**>(client.GetAddressOf())));
        constexpr DWORD flags = AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM |
                                AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY | AUDCLNT_STREAMFLAGS_NOPERSIST;
        outputCheck(client->Initialize(AUDCLNT_SHAREMODE_SHARED,flags,150 * ticksPerMillisecond,0,&format,nullptr));
        outputCheck(client->GetBufferSize(&capacity));
        if (!capacity || capacity > rate * 2) throw OutputError{};
        outputCheck(client->SetEventHandle(refill.handle));
        outputCheck(client->GetService(IID_PPV_ARGS(&render)));
    }
    ~Output() {
        if (client && running) client->Stop();
    }

    // Stopping freezes padding. Report only consumed frames, excluding the
    // guard interval and all queued frames that have not been rendered yet.
    void stop() {
        if (!running) return;
        if (client) outputCheck(client->Stop());
        padding();
        running = false;
    }
    Time elapsed() const {
        return consumed > leadingFrames ? static_cast<Time>((consumed - leadingFrames) * 1000 / rate) : 0;
    }

    // Start after the first buffer has been populated. A short silent prefix
    // wakes cold endpoints without advancing the voice or discarding sample 0.
    bool fill(Decoder& source) {
        const UINT32 queued = padding();
        const UINT32 room = capacity - queued;
        const UINT32 prefix = submitted < leadingFrames ?
            std::min(room, leadingFrames - static_cast<UINT32>(submitted)) : 0;
        const UINT32 frames = static_cast<UINT32>(std::min<size_t>(room - prefix, source.buffered()));
        const UINT32 count = frames + prefix;
        if (!count) return queued != 0 || !source.drained();
        BYTE* buffer = scratch.data();
        if (render) outputCheck(render->GetBuffer(count, &buffer));
        if (prefix) memset(buffer, 0, prefix * stride);
        if (frames) source.copy(buffer + prefix * stride, frames);
        if (mode != Mode::normal) inspect(buffer,count);
        if (render) outputCheck(render->ReleaseBuffer(count,
            mode == Mode::silentEndpoint ? AUDCLNT_BUFFERFLAGS_SILENT : 0));
        submitted += count;
        if (!running) {
            if (client) outputCheck(client->Start());
            startedAt = lastChange = GetTickCount64();
            running = true;
        }
        return true;
    }
    bool waitForCommand(HANDLE command) const {
        if (mode == Mode::testClock) return WaitForSingleObject(command, 10) == WAIT_OBJECT_0;
        HANDLE handles[]{command, refill.handle};
        const auto result = WaitForMultipleObjects(2,handles,FALSE,3000);
        if (result == WAIT_OBJECT_0) return true;
        if (result == WAIT_OBJECT_0 + 1) return false;
        throw OutputError{};
    }
};
} // namespace voice
