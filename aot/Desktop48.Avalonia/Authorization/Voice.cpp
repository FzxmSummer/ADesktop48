#define NOMINMAX
#include <windows.h>
#include <wrl.h>
#include <deque>
#include <mutex>
#include <string>
#include <string_view>
#include <thread>
#include "VoiceOutput.h"

using namespace std::literals;
using namespace voice;

namespace {
constexpr size_t maxLine = 132 * 1024;
HANDLE input{}, output{};

struct PipeError {};
void send(std::string line) {
    line.push_back('\n');
    for (size_t at = 0; at < line.size();) {
        DWORD sent{};
        if (!WriteFile(output, line.data() + at, static_cast<DWORD>(line.size() - at), &sent, nullptr) || !sent)
            throw PipeError{};
        at += sent;
    }
}

class Commands {
    std::mutex lock;
    std::deque<std::wstring> lines;
    int closed = -1;

    bool enqueue(std::string_view line) {
        if (line.ends_with('\r')) line.remove_suffix(1);
        if (line.empty() || line.size() > maxLine || line.find('\0') != line.npos ||
            line.find('\r') != line.npos) return false;
        const int bytes = static_cast<int>(line.size());
        const int count = MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, line.data(), bytes, nullptr, 0);
        if (count <= 0 || count > 32900) return false;
        std::wstring text(count, L'\0');
        if (MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, line.data(), bytes, text.data(), count) != count) return false;
        std::lock_guard guard(lock);
        // Each play carries its own ID, position and file. Superseded commands
        // cannot change the new item or start a stale voice after a room change.
        if (text == L"clear" || text.starts_with(L"play\t") || text.starts_with(L"playFrom\t")) lines.clear();
        if (lines.size() >= 32) return false;
        lines.push_back(std::move(text));
        SetEvent(pending.handle);
        return true;
    }
    int read(std::stop_token stop) {
        std::string line;
        char chunk[8192];
        while (!stop.stop_requested()) {
            DWORD size{};
            if (!ReadFile(input, chunk, sizeof(chunk), &size, nullptr))
                return GetLastError() == ERROR_BROKEN_PIPE && line.empty() ? 0 : 4;
            if (!size) return line.empty() ? 0 : 4;
            for (DWORD i = 0; i < size; ++i) {
                if (chunk[i] == '\n') {
                    if (!enqueue(line)) return 4;
                    line.clear();
                } else {
                    if (line.size() > maxLine) return 4;
                    line.push_back(chunk[i]);
                }
            }
        }
        return 0;
    }
public:
    Event pending{true};
    void receive(std::stop_token stop) {
        int code = 4;
        try { code = read(stop); } catch (...) {}
        std::lock_guard guard(lock);
        closed = code;
        SetEvent(pending.handle);
    }
    int next(std::wstring& command) {
        std::lock_guard guard(lock);
        if (closed >= 0) return closed;
        if (!lines.empty()) {
            command = std::move(lines.front());
            lines.pop_front();
        }
        if (lines.empty()) ResetEvent(pending.handle);
        return -1;
    }
};

class Player {
    const Mode mode;
    HANDLE commands;
    std::unique_ptr<Decoder> source;
    std::unique_ptr<Output> sink;
    std::wstring file;
    Time sequence{}, id{}, position{}, duration{};
    ULONGLONG reported{};
    bool paused = false;

    void post(const char* state, Time elapsed, Time total) const {
        send(std::string(state) + '\t' + std::to_string(sequence) + '\t' + std::to_string(id) +
             '\t' + std::to_string(elapsed) + '\t' + std::to_string(total));
    }
    void reset() {
        sink.reset();
        source.reset();
        file.clear();
        paused = false;
        duration = position = id = 0;
    }
    void updatePosition() {
        if (source && sink) {
            position = source->base + sink->elapsed();
            if (duration > 0) position = std::min(position,duration);
        }
    }
    void begin(bool cold) {
        sink.reset();
        source.reset();
        paused = false;
        source = std::make_unique<Decoder>(file,position);
        duration = source->duration;
        position = source->base;
        if (!source->prepare(commands)) return;
        if (!source->buffered()) throw DecodeError{};
        sink = std::make_unique<Output>(mode, source->format, cold);
        if (WaitForSingleObject(commands,0) == WAIT_OBJECT_0) return;
        sink->fill(*source);
        reported = GetTickCount64();
        post("playing", position, duration);
    }
    static Time number(std::wstring_view s, Time limit) {
        if (s.empty() || s.size() > 10) throw PipeError{};
        Time n = 0;
        for (auto c : s) {
            if (c < L'0' || c > L'9') throw PipeError{};
            n = n * 10 + c - L'0';
        }
        if (n > limit) throw PipeError{};
        return n;
    }
    void command(std::wstring_view line) {
        if (line == L"clear") { reset(); return; }
        auto field = [&] {
            const auto i = line.find(L'\t');
            auto part = line.substr(0,i);
            line.remove_prefix(i == line.npos ? line.size() : i + 1);
            return part;
        };
        const auto op = field();
        const Time seq = number(field(), INT_MAX);
        const Time item = number(field(), INT_MAX);
        const Time ms = number(field(), maxMilliseconds);
        if (op == L"play" || op == L"playFrom") {
            const bool resume = paused && id == item && file == line && op == L"play";
            reset();
            sequence = seq;
            id = item;
            file = line;
            // The parent may issue seek + resume in one turn. Its new position
            // is authoritative even if an older pause acknowledgement crossed it.
            position = ms;
            begin(!resume);
            return;
        }
        if (op != L"pause" && op != L"seek") throw PipeError{};
        sequence = seq;
        if (!id || id != item) {
            // Ended can cross a seek in the parent pipe. Do not leave its
            // last pending operation waiting on an already released reader.
            if (!id) { id = item; post("ended",0,0); reset(); }
            return;
        }
        if (op == L"pause") {
            if (sink) sink->stop();
            updatePosition();
            paused = true;
            sink.reset();
            source.reset();
        } else {
            position = duration ? std::min(ms,duration) : ms;
            if (!paused) {
                if (duration && position >= duration) { post("ended",0,duration); reset(); }
                else begin(false);
                return;
            }
        }
        post("paused",position,duration);
    }

    void pump() {
        if (!source->prepare(commands)) return;
        if (sink->waitForCommand(commands)) return;
        const bool more = sink->fill(*source);
        updatePosition();
        if (!more) {
            if (mode != Mode::normal) post("probe",sink->head,sink->tail);
            post("ended",0,duration ? duration : position);
            reset();
            return;
        }
        const auto now = GetTickCount64();
        if (now - reported >= 90) {
            reported = now;
            post("playing",position,duration);
        }
    }
public:
    Player(Mode selected,HANDLE handle) : mode(selected), commands(handle) {}
    int run(Commands& queue) {
        for (;;) {
            std::wstring line;
            const int closed = queue.next(line);
            if (closed >= 0) return closed;
            try {
                if (!line.empty()) command(line);
                else if (sink) pump();
                else if (WaitForSingleObject(commands,INFINITE) != WAIT_OBJECT_0) return 4;
            }
            catch (const DecodeError&) {
                post(sink ? "error" : "unsupported",0,0);
                reset();
            }
            catch (const BadSource&) { post("error",0,0); reset(); }
            catch (const OutputError&) { post("error",0,0); reset(); }
        }
    }
};

int play(Mode mode) {
    Commands queue;
    Player player(mode, queue.pending.handle);
    send("ready");
    std::jthread reader([&](std::stop_token stop){ queue.receive(stop); });
    int result = 4;
    try { result = player.run(queue); } catch (...) {}
    reader.request_stop();
    while (WaitForSingleObject(reader.native_handle(),0) == WAIT_TIMEOUT) {
        CancelSynchronousIo(reader.native_handle());
        if (WaitForSingleObject(reader.native_handle(),15) != WAIT_TIMEOUT) break;
    }
    reader.join();
    return result;
}
}

int WINAPI wWinMain(HINSTANCE, HINSTANCE, LPWSTR arg, int) {
    Mode mode = Mode::normal;
    if (arg == L"--check-voice"sv) mode = Mode::testClock;
    else if (arg == L"--check-wasapi"sv) mode = Mode::silentEndpoint;
    else if (arg != L"--voice"sv) return 1;
    input = GetStdHandle(STD_INPUT_HANDLE);
    output = GetStdHandle(STD_OUTPUT_HANDLE);
    for (HANDLE pipe : { input, output }) {
        if (GetFileType(pipe) != FILE_TYPE_PIPE || !SetHandleInformation(pipe,HANDLE_FLAG_INHERIT,0)) return 1;
    }
    if (FAILED(CoInitializeEx(nullptr, COINIT_MULTITHREADED))) return 2;
    int result = 2;
    if (SUCCEEDED(MFStartup(MF_VERSION,MFSTARTUP_LITE))) {
        try { result = play(mode); } catch (...) { result = 4; }
        MFShutdown();
    }
    CoUninitialize();
    return result;
}
