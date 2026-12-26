using System.Text.Json;
using Avalonia.Threading;
using Desktop48.Media;

namespace Desktop48.Social;

internal enum VoiceState { Idle, Loading, Playing, Paused, Failed, Unavailable }

// Owned by the message so that recycling the row or inserting older history preserves playback.
internal sealed class VoiceNote(string url, long duration)
{
    private static int nextId;
    internal int Id { get; } = Interlocked.Increment(ref nextId);
    internal string Url { get; } = url;
    internal VoiceState State { get; private set; }
    internal long Elapsed { get; private set; }
    internal long Duration { get; private set; } = duration;
    internal bool CanSeek { get; private set; }
    internal bool PendingSeek { get; set; }
    internal event Action? Changed;

    internal static long DurationOf(JsonElement media, JsonElement body)
    {
        static long Read(JsonElement source)
        {
            if (source.Num("durationMs") is > 0 and <= 86_400_000 and var ms) return ms;
            if (source.Num("dur") is > 0 and <= 86_400_000 and var nimDuration) return nimDuration;
            if (!long.TryParse(source.Str("duration", "voiceDuration", "audioDuration"), out var seconds)
                || seconds is <= 0 or > 86_400_000) return 0;
            // Pocket sends voice durations in seconds. Some IM attachments use milliseconds.
            return seconds > 3600 ? seconds : seconds * 1000;
        }
        long value = Read(media);
        return value > 0 ? value : Read(body);
    }

    internal void Update(VoiceState state, long elapsed = 0, long length = 0, bool seekable = false)
    {
        if (length <= 0) length = Duration;
        elapsed = Math.Max(0, elapsed);
        if (State == state && Elapsed == elapsed && Duration == length && CanSeek == seekable) return;
        State = state;
        Elapsed = elapsed;
        Duration = length;
        CanSeek = seekable;
        Changed?.Invoke();
    }
}

// Each message keeps its position. The room and inbox share one output slot.
internal static class VoicePlayback
{
    private static IVoiceOutput? host;
    private static VoiceFiles? files;
    private static CancellationTokenSource? preparing;
    private static bool converted;
    private static IDisposable? idle, timeout, expire;
    private static long deadline;
    private static int generation;
    internal static VoiceNote? Current { get; private set; }
    internal static bool Idle => Current == null;
    internal static bool HasHost => host != null;
    internal static Task Released { get; private set; } = Task.CompletedTask;
    internal static bool CheckPortable { get; set; }

    private static IVoiceOutput OpenOutput()
    {
        // Keep test markers on the simulated clock even on Windows N editions.
        if (OperatingSystem.IsWindows() && (StartupProbe.Active ? !CheckPortable :
            File.Exists(Path.Combine(AppContext.BaseDirectory,"Desktop48.Voice.exe")) &&
            File.Exists(Path.Combine(Environment.SystemDirectory,"mfreadwrite.dll")) &&
            File.Exists(Path.Combine(Environment.SystemDirectory,"mfplat.dll"))))
            return new VoiceHost(StartupProbe.Active);
        return new VlcVoiceOutput();
    }

    private static string? Source(VoiceNote note)
    {
        if (StartupProbe.Active)
            return CheckPortable && note.Url != "fixture:silent" ? null : VoiceChecks.Fixture(note.Url);
        if (note.Url.Length is 0 or > 8192 || ChatMessage.MediaUrl(note.Url) != note.Url) return null;
        return note.Url.StartsWith("http://",StringComparison.Ordinal) ? "https://" + note.Url[7..] : note.Url;
    }

    private static void PausePosition(VoiceNote note)
    {
        if (note.State == VoiceState.Loading && note.Elapsed == 0)
            note.Update(VoiceState.Idle);
        else note.Update(VoiceState.Paused, note.Elapsed, note.Duration, note.CanSeek);
    }

    internal static void Toggle(VoiceNote note)
    {
        if (Current == note)
        {
            if (note.State == VoiceState.Loading) { Stop(); return; }
            if (note.State == VoiceState.Playing)
            {
                PausePosition(note);
                Command("pause",note);
                ArmIdle();
                return;
            }
        }
        var src = Source(note);
        if (src == null) { note.Update(VoiceState.Failed); return; }
        CancelPending();
        if (Current is { } old && old != note)
        {
            PausePosition(old);
            host?.Send("clear");
        }
        idle?.Dispose();
        idle = null;
        expire?.Dispose();
        expire = null;
        Current = note;
        var resume = note.State == VoiceState.Paused ? note.Elapsed : 0;
        note.Update(VoiceState.Loading,resume);
        if (host == null)
        {
            host = OpenOutput();
            Released = host.Completion;
            PlayerWindow.Disposals.Add(Released);
        }
        _ = PrepareAsync(note,src,resume,false);
    }

    private static void CancelPending()
    {
        ++generation;
        var old = preparing;
        preparing = null;
        if (old != null) _ = old.CancelAsync();
    }

    private static async Task PrepareAsync(VoiceNote note,string source,long position,bool convert)
    {
        converted = convert;
        using var cancel = preparing = new CancellationTokenSource();
        var token = cancel.Token;
        int seq = ++generation;
        ArmTimeout();
        try
        {
            string local;
            if (StartupProbe.Active) local = source;
            else
            {
                var store = files ??= new VoiceFiles();
                local = await Task.Run(() => store.OpenAsync(source,convert,token),token);
            }
            if (seq != generation || Current != note || token.IsCancellationRequested) return;
            Command(note.PendingSeek || convert ? "playFrom" : "play",note,position,local);
            note.PendingSeek = false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (seq == generation && Current == note) Fail();
        }
        finally { if (preparing == cancel) preparing = null; }
    }

    internal static void Seek(VoiceNote note, double fraction)
    {
        if (!note.CanSeek || !double.IsFinite(fraction) || note.Duration <= 0) return;
        long ms = (long)(note.Duration * Math.Clamp(fraction,0,1));
        if (Current == note && host != null)
        {
            note.Update(note.State,ms,note.Duration,true);
            Command("seek",note,ms);
        }
        else if (note.State == VoiceState.Paused)
        {
            note.PendingSeek = true;
            note.Update(VoiceState.Paused,ms,note.Duration,true);
        }
    }

    private static void Command(string op, VoiceNote note, long ms = 0, string? source = null)
    {
        if (host?.Send(op,++generation,note.Id,ms,source) != true) Fail();
    }

    internal static void Receive(IVoiceOutput from, string result)
    {
        if (from != host || Current is not { } note) return;
        var pieces = result.Split('\t');
        if (pieces.Length != 5 || !int.TryParse(pieces[1],out int seq) || seq != generation ||
            !int.TryParse(pieces[2],out int id) || id != note.Id ||
            !long.TryParse(pieces[3],out long elapsed) || !long.TryParse(pieces[4],out long duration)) return;
        Report(from,pieces[0],seq,id,elapsed,duration);
    }

    internal static void Report(IVoiceOutput from,string state,int seq,int id,long elapsed,long duration)
    {
        if (from != host || Current is not { } note || seq != generation || id != note.Id) return;
        if (state == "probe" && StartupProbe.Active)
        {
            VoiceChecks.RecordSamples(elapsed,duration);
            return;
        }
        duration = duration is > 0 and <= 86_400_000 ? duration : note.Duration;
        elapsed = Math.Clamp(elapsed,0,duration > 0 ? duration : 86_400_000);
        switch (state)
        {
            case "loading":
                note.Update(VoiceState.Loading,note.Elapsed,duration);
                break;
            case "playing":
                ArmTimeout();
                note.Update(VoiceState.Playing,elapsed,duration,duration > 0);
                break;
            case "paused":
                timeout?.Dispose();
                timeout = null;
                note.Update(VoiceState.Paused,elapsed,duration,duration > 0);
                break;
            case "ended":
                Current = null;
                note.Update(VoiceState.Idle,0,duration);
                ArmIdle();
                break;
            case "unsupported" when !converted && !StartupProbe.Active && Source(note) is { } url:
                note.Update(VoiceState.Loading,note.Elapsed);
                _ = PrepareAsync(note,url,note.Elapsed,true);
                break;
            case "unsupported":
            case "error":
                Current = null;
                note.Update(VoiceState.Failed);
                ArmIdle();
                break;
        }
    }

    private static void ArmTimeout()
    {
        // A progress event only moves the deadline. Don't allocate a timer
        // for each position report from the decoder.
        deadline = Environment.TickCount64 + 35000;
        timeout ??= DispatcherTimer.RunOnce(CheckTimeout,TimeSpan.FromSeconds(35));
    }

    private static void CheckTimeout()
    {
        timeout = null;
        if (Current == null || Current.State == VoiceState.Paused) return;
        long remaining = deadline - Environment.TickCount64;
        if (remaining <= 0) Fail();
        else timeout = DispatcherTimer.RunOnce(CheckTimeout,TimeSpan.FromMilliseconds(remaining));
    }

    private static void ArmIdle()
    {
        timeout?.Dispose();
        timeout = null;
        idle?.Dispose();
        idle = DispatcherTimer.RunOnce(ReleaseIdle,TimeSpan.FromSeconds(6));
    }

    private static void Fail(bool unavailable = false)
    {
        var note = Current;
        Current = null;
        Shutdown();
        note?.Update(unavailable ? VoiceState.Unavailable : VoiceState.Failed);
    }

    internal static void Exited(IVoiceOutput instance)
    {
        PlayerWindow.Disposals.Remove(instance.Completion);
        if (instance != host) return;
        host = null;
        // Some Windows editions have the DLLs but no functioning Media
        // Foundation runtime. Retry once with the already bundled engine.
        if (!StartupProbe.Active && instance is VoiceHost { Ready:false } &&
            Current is { State:VoiceState.Loading } note && Source(note) is { } url)
        {
            CancelPending();
            host = new VlcVoiceOutput();
            Released = host.Completion;
            PlayerWindow.Disposals.Add(Released);
            _ = PrepareAsync(note,url,note.Elapsed,false);
            return;
        }
        if (Current != null) Fail(!instance.Ready);
    }

    // A real room switch discards audio sources. A parked page only pauses;
    // it can resume on the next explicit click, never on its own.
    internal static void Stop()
    {
        CancelPending();
        Current?.Update(VoiceState.Idle);
        Current = null;
        if (host == null) return;
        if (!host.Send("clear")) Shutdown();
        else if (idle == null) ArmIdle();
    }

    internal static void Deactivate()
    {
        if (Current is { } note) PausePosition(note);
        Current = null;
        Shutdown();
    }

    private static void ReleaseIdle()
    {
        if (Current is { } note) PausePosition(note);
        Current = null;
        CloseOutput();
        if (files != null) expire = DispatcherTimer.RunOnce(Shutdown,TimeSpan.FromMinutes(2));
    }

    internal static void Shutdown()
    {
        CloseOutput();
        expire?.Dispose();
        expire = null;
        if (files is not { } cache) return;
        files = null;
        var release = Released;
        var cleanup = Task.Run(() => cache.ClearAfterAsync(release));
        PlayerWindow.Disposals.Add(cleanup);
        _ = ForgetCleanup(cleanup);
    }

    private static async Task ForgetCleanup(Task task)
    {
        try { await task; }
        finally { PlayerWindow.Disposals.Remove(task); }
    }

    private static void CloseOutput()
    {
        CancelPending();
        idle?.Dispose();
        timeout?.Dispose();
        idle = timeout = null;
        Current?.Update(VoiceState.Idle);
        Current = null;
        var closing = host;
        host = null;
        closing?.Close();
    }
}
