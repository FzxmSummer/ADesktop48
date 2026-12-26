using System.Diagnostics;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Social;

internal static class VoiceChecks
{
    private static readonly Dictionary<string,string> Sources = [];
    private static long head, tail;
    private const int Rate = 48000;
    private const int Burst = Rate * 80 / 1000;
    internal static int HostExitCode = -1;
    internal static string? Fixture(string url) => StartupProbe.Active ? Sources.GetValueOrDefault(url) : null;
    internal static void RecordSamples(long first, long last) => (head,tail) = (first,last);

    // The test host inspects the same decoded frames as the playback backend.
    private static string MakeWave(int seconds, bool probe)
    {
        using var data = new MemoryStream();
        using var writer = new BinaryWriter(data);
        int samples = Rate * seconds;
        writer.Write("RIFF"u8); writer.Write(samples * 2 + 36); writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(Rate); writer.Write(Rate * 2);
        writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples * 2);
        var noise = new Random(48);
        for (int i=0; i<samples; i++)
        {
            // Keep the leading marker at sample zero. The reference burst ends
            // 100 ms before EOF to separate end-of-stream from the reference.
            int end = samples - Rate / 10;
            int value = !probe ? 0 : i < Burst ? 3200 : i >= end - Burst && i < end ? 7500 : 0;
            writer.Write((short)(noise.Next(2) == 0 ? value : -value));
        }
        var file = Path.Combine(AppState.DataFolder,probe ? "语音 marker.wav" : "silent voice.wav");
        File.WriteAllBytes(file,data.GetBuffer().AsSpan(0,(int)data.Length));
        return file;
    }

    private static void CheckAttachments(Action<bool, string> check)
    {
        static ChatMessage? Parse(string json, bool direct = false) => ChatMessage.Parse(JsonElement.Parse(json), direct);
        var voice = Parse("""
            {"msgType":"AUDIO","bodys":{"url":"/MediaSource/Voice/a.m4a","audioUrl":"/other.aac","dur":6200}}
            """);
        check(voice is { Voice.Duration: 6200, PlayUrl: "https://mp4.48.cn/MediaSource/Voice/a.m4a" } &&
            voice.Voice.Url == voice.PlayUrl, "Room audio uses the original URL and NIM's millisecond duration");
        check(Parse("""
            {"msgType":"AUDIO_GIFT_REPLY","bodys":{"giftReplyInfo":{"voiceUrl":"/real.aac","url":"/other.aac"}}}
            """) is { Voice.Url: "https://mp4.48.cn/real.aac" } && Parse("""
            {"msgType":"AUDIO","bodys":{"url":"file:///fake.wav","audioUrl":"/real.aac"}}
            """) is { Voice.Url: "https://mp4.48.cn/real.aac" },
            "Voice reply takes priority and invalid URLs fall back to another trusted field");
        check(Parse("""
            {"messageType":"FLIPCARD_ANSWER","content":{"answerType":2,"text":"{\"url\":\"[音频](https://mp4-new1.48.cn/stream?id=48&sig=x%2By)\"}"}}
            """, true) is { HasVideo: false, HasBody: false, Voice.Url: "https://mp4-new1.48.cn/stream?id=48&sig=x%2By" },
            "A signed audio answer keeps its query and never opens a video window");
        check(Parse("""
            {"messageType":"VIDEO","content":{"text":"说明","videoInfo":{"url":"/other.mp4","videoUrl":"https://mp4-new1.48.cn/playback?id=test"},"coverUrl":"/cover.jpg"}}
            """, true) is { HasVideo: true, PlayUrl: "https://mp4-new1.48.cn/playback?id=test",
                Body: "说明", Picture: "https://source.48.cn/cover.jpg" },
            "Nested inbox video retains its signed address, caption and cover");
        check(Parse("""
            {"msgType":"VIDEO","bodys":{"url":"https://kd48-nosdn.yunxinsvr.com/fixtureNoExtension"}}
            """) is { HasVideo: true, PlayUrl: "https://kd48-nosdn.yunxinsvr.com/fixtureNoExtension" } &&
            Parse("""{"msgType":"VIDEO","bodys":{"videoUrl":"https://invalid.example/remote.mp4"}}""") is { HasPlayer: false },
            "NIM video URLs require a trusted host, without requiring a filename extension");
    }

    internal static void CheckBars(Action<bool, string> check, Action<Control, int, int, string> snapshot)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        CheckAttachments(check);
        var panel = new StackPanel { Spacing = 16, Margin = new Thickness(20) };
        var root = new Border { Background = Skin.Canvas, Child = panel };
        var notes = new Dictionary<VoiceBar, VoiceNote>();
        foreach (bool own in new[] { false, true })
        {
            string id = own ? "9000" : "1001";
            var note = new VoiceNote("fixture:voice", 6000);
            note.Update(own ? VoiceState.Paused : VoiceState.Playing, own ? 4100 : 1100);
            var message = new ChatMessage(id, 0, "测试", id, "", "", "", "", note.Url, "") { Voice = note };
            var row = new RoomLine(message, null, "9000", "1001", false);
            var bar = new VoiceBar(row, note);
            notes.Add(bar, note);
            panel.Children.Add(new Border
            {
                Background = row.Bubble, CornerRadius = row.Radius, Padding = new Thickness(13, 8),
                HorizontalAlignment = row.Side, Child = bar
            });
        }
        snapshot(root, 460, 152, "VoiceBars");
        foreach (var bubble in panel.Children.OfType<Border>())
        {
            var bar = (VoiceBar)bubble.Child!;
            Rect Slot(string name)
            {
                var part = bar.GetVisualDescendants().OfType<Control>().Single(x => x.Name == name);
                return new Rect(part.TranslatePoint(default, bar) ?? default, part.Bounds.Size);
            }
            var play = Slot("VoiceToggle");
            var status = Slot("VoiceStatus");
            var track = Slot("VoiceProgress");
            var download = Slot("VoiceDownload");
            check(track.Width >= 80 && track.Left >= play.Right + 6 && track.Right <= download.Left - 6 &&
                status.Bottom <= track.Top && Math.Abs(status.Left - track.Left) < 1 &&
                Math.Abs(play.Center.Y - download.Center.Y) <= 1 && track.Bottom <= bar.Bounds.Height,
                $"{bubble.HorizontalAlignment} voice track and time stay between play and download");
            var note = notes[bar];
            var progress = bar.GetVisualDescendants().OfType<ProgressBar>().Single();
            var toggle = bar.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "VoiceToggle");
            var icon = ((Border)toggle.Content!).Child;
            note.Update(VoiceState.Playing, 3000);
            bool notified = progress.Value == .5;
            bubble.Child = null;
            note.Update(VoiceState.Idle);
            bool detached = progress.Value == .5;
            bubble.Child = bar;
            check(notified && detached && progress.Value == 0 && icon != null && ((Border)toggle.Content!).Child == icon,
                "Recycled voice controls release subscriptions, resync on attachment and retain their icon");
        }
    }

    private sealed class VoiceFixture(byte[] bytes) : HttpMessageHandler
    {
        internal int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (req.Headers.Contains("Cookie") || req.Headers.Contains("Authorization") ||
                !req.Headers.Accept.Any(a => a.MediaType == "audio/*"))
                throw new InvalidOperationException("Unexpected headers");
            Requests++;
            var data = req.RequestUri!.AbsolutePath switch
            {
                "/html" => "<html>expired</html>"u8.ToArray(),
                "/playlist" => "#EXTM3U\n#EXTINF:30,"u8.ToArray(),
                _ => bytes
            };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                { Content = new ByteArrayContent(data) });
        }
    }

    // Only --check-ffmpeg requests the bundled converter. The ordinary
    // audio run uses an offline WAV fixture and never contacts the network.
    internal static async Task CheckFilesAsync(bool convert = false)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        const string server = "https://kd48-nosdn.yunxinsvr.com/";
        const string url = server + "voice?signature=test";
        // 500 ms of silence encoded as mono Opus, 48 kHz.
        byte[] sample = !convert ? File.ReadAllBytes(Sources["fixture:silent"]) :
            Convert.FromBase64String("T2dnUwACAAAAAAAAAAAuZ5AcAAAAAOOvOAABE09wdXNIZWFkAQE4AYC7AAAAAABPZ2dTAAAAAAAAAAAAAC5nkBwBAAAAhbF2dQEuT3B1c1RhZ3MGAAAAZmZtcGVnAQAAABQAAABlbmNvZGVyPUxhdmMgbGlib3B1c09nZ1MABPheAAAAAAAALmeQHAIAAAC3NNprGgMDAwMDAwMDAwMDAwMDAwMDAwMDAwMDAwMD+P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/++P/+");
        var handler = new VoiceFixture(sample);
        using var client = new HttpClient(handler);
        var cache = new VoiceFiles();
        string original,ready;
        try
        {
            original = await cache.OpenAsync(url,false,default,client);
            if (!File.ReadAllBytes(original).AsSpan().SequenceEqual(sample) ||
                Path.GetExtension(original) != (!convert ? ".wav" : ".ogg"))
                throw new InvalidDataException("Incorrect audio file");
            ready = await cache.OpenAsync(url,convert,default,client);
            if (handler.Requests != 1 || ready != await cache.OpenAsync(url,false,default,client) ||
                Path.GetExtension(ready) != ".wav") throw new InvalidDataException("Voice cache miss");
            if (convert)
            {
                byte[] wave = File.ReadAllBytes(ready);
                if (File.Exists(original) || !wave.AsSpan().StartsWith("RIFF"u8) ||
                    !wave.AsSpan(8,4).SequenceEqual("WAVE"u8) || wave.Length is < 48044 or > 49000)
                    throw new InvalidDataException("Opus conversion failed");
            }
            foreach (var invalid in new[] { server + "html",server + "playlist","https://invalid.example/file" })
            {
                try { await cache.OpenAsync(invalid,false,default,client); }
                catch (InvalidDataException) { continue; }
                throw new InvalidDataException("Invalid attachment accepted");
            }
            try { await cache.OpenAsync(server+"cancel",false,new CancellationToken(true),client); }
            catch (OperationCanceledException) { }
            if (handler.Requests != 3 || Directory.EnumerateFiles(Path.GetDirectoryName(ready)!).Count() != 1)
                throw new InvalidDataException("Unexpected additional request or file");
        }
        finally { await cache.ClearAfterAsync(Task.CompletedTask); }
        if (Directory.Exists(Path.GetDirectoryName(ready))) throw new IOException("Voice cache not released");
    }

    internal static bool Run(string directory, StreamWriter log)
    {
        if (!StartupProbe.Active || directory != AppState.DataFolder)
            throw new InvalidOperationException("An isolated audio fixture is required.");
        Sources["fixture:silent"] = MakeWave(2,false);
        Sources["fixture:burst"] = MakeWave(1,true);
        Sources["fixture:error"] = Path.Combine(directory,"broken.wav");
        File.WriteAllBytes(Sources["fixture:error"], [0,1,2,3]);
        var first = new VoiceNote("fixture:silent",0);
        var second = new VoiceNote("fixture:silent",0);
        var marker = new VoiceNote("fixture:burst",0);
        var trace = new List<string>();
        bool dispatcher = true;
        foreach (var item in new[] { first, second, marker })
        {
            item.Changed += () =>
            {
                dispatcher &= Dispatcher.UIThread.CheckAccess();
                trace.Add($"Voice {item.Id} {item.State} {item.Elapsed}/{item.Duration}");
            };
        }
        bool Check(bool ok,string text)
        {
            foreach (var line in trace) log.WriteLine(line);
            trace.Clear();
            log.WriteLine((ok ? "PASS " : "FAIL ") + text);
            return ok;
        }
        static bool Until(Func<bool> done, int timeout=5000)
        {
            if (done()) return true;
            using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeout));
            var timer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(12) };
            timer.Tick += (_,_) => { if (done()) limit.Cancel(); };
            timer.Start();
            try { Dispatcher.UIThread.MainLoop(limit.Token); }
            finally { timer.Stop(); }
            return done();
        }
        try
        {
            Task.Run(() => CheckFilesAsync()).GetAwaiter().GetResult();
            Check(true,"Voice files use a single credential-free fetch, reject HTML and playlists, and clean up on release");
            if (!Check(!VoicePlayback.HasHost && VoicePlayback.Idle,"No player is started when loading the voice list")) return false;
            var clock = Stopwatch.StartNew();
            VoicePlayback.Toggle(marker);
            double click = clock.Elapsed.TotalMilliseconds;
            var pending = marker.State == VoiceState.Loading;
            bool started = Until(() => marker.State is VoiceState.Playing or VoiceState.Failed or VoiceState.Unavailable,24000);
            log.WriteLine(FormattableString.Invariant($"First native playback: click {click:F2} ms, first playing event {clock.ElapsedMilliseconds} ms"));
            if (!Check(pending && started && marker.State == VoiceState.Playing && marker.Duration == 1000,
                "Media Foundation decoded a local voice in the isolated native host")) return false;
            if (!Check(Until(() => VoicePlayback.Idle) && marker.State == VoiceState.Idle && marker.Elapsed == 0,
                "The ended event restores the bar to zero")) return false;
            log.WriteLine($"First 80 ms and reference at 820 ms: {head}/{Burst}, {tail}/{Burst} samples");
            if (!Check(head==Burst && tail==Burst,"The first 80 ms and the reference reach the native output buffer exactly once")) return false;
            VoicePlayback.Toggle(first);
            if (!Check(Until(() => first.State == VoiceState.Playing && first.Elapsed >= 75) && first.CanSeek,
                "Playback reports the real media position without dispatcher polling")) return false;
            VoicePlayback.Toggle(first);
            if (!Check(Until(() => first.State==VoiceState.Paused && first.Elapsed>0),
                "Pause retains the current position")) return false;
            VoicePlayback.Seek(first,.25);
            if (!Check(first.State==VoiceState.Paused && first.Elapsed==500,"Seeking in a paused bubble preserves pause")) return false;
            VoicePlayback.Toggle(first);
            if (!Check(Until(()=>first.State==VoiceState.Playing && first.Elapsed>500),
                "Explicit resume continues from the requested time")) return false;
            VoicePlayback.Toggle(second);
            var saved = first.Elapsed;
            if (!Check(Until(()=>second.State==VoiceState.Playing) && VoicePlayback.Current == second &&
                first.State==VoiceState.Paused && first.Elapsed==saved && saved>500,
                "Claiming the single voice slot pauses the old item and retains its position")) return false;
            VoicePlayback.Toggle(first);
            if (!Check(Until(()=>first.State==VoiceState.Playing) && first.Elapsed>=saved-20 &&
                second.State==VoiceState.Paused, "Switching back continues the previous voice")) return false;
            VoicePlayback.Seek(second,.625);
            if (!Check(second.Elapsed==1250 && second.State==VoiceState.Paused && VoicePlayback.Current==first,
                "Seeking on the previous bubble does not interrupt the active voice")) return false;
            VoicePlayback.Toggle(second);
            if (!Check(Until(()=>second.State==VoiceState.Playing) && second.Elapsed>=1250 && second.Elapsed<1700,
                "The previous cached voice resumes at its new seek position")) return false;
            VoicePlayback.Deactivate();
            if (!Check(Until(()=>VoicePlayback.Released.IsCompleted) && HostExitCode==0 && !VoicePlayback.HasHost &&
                first.State==VoiceState.Paused && first.Elapsed>0 && VoicePlayback.Idle,
                "Page deactivation closes the helper and leaves a paused position without autoplay")) return false;
            VoicePlayback.Toggle(second);
            VoicePlayback.Toggle(first);
            VoicePlayback.Stop();
            VoicePlayback.Toggle(marker);
            if (!Check(Until(()=>marker.State is VoiceState.Playing or VoiceState.Failed,24000) &&
                marker.State==VoiceState.Playing && VoicePlayback.Current==marker,
                "Late play and cancellation events cannot displace a new note")) return false;
            VoicePlayback.Stop();
            var broken = new VoiceNote("fixture:error",0);
            VoicePlayback.Toggle(broken);
            if (!Check(Until(()=>broken.State==VoiceState.Failed) && VoicePlayback.Idle,
                "Malformed audio produces a retryable error and releases the playing slot")) return false;
            VoicePlayback.Toggle(new VoiceNote("fixture:missing",0));
            if (!Check(VoicePlayback.Idle && dispatcher, "Unknown sources are rejected and only the dispatcher updates controls")) return false;
            VoicePlayback.Toggle(first);
            if (!Check(Until(()=>first.State==VoiceState.Playing && first.Elapsed>=180), "A failed item does not poison the next voice")) return false;
            VoicePlayback.Toggle(first);
            clock.Restart();
            HostExitCode = -1;
            bool released = Until(()=>!VoicePlayback.HasHost && VoicePlayback.Released.IsCompleted,11000);
            log.WriteLine($"Idle voice helper release: {clock.ElapsedMilliseconds} ms, exit {HostExitCode}");
            if (!Check(released && HostExitCode==0 && VoicePlayback.Idle && first is { State:VoiceState.Paused, Elapsed:>0 },
                "The idle player exits cleanly and preserves a paused position")) return false;
            var resume = first.Elapsed;
            VoicePlayback.Toggle(first);
            if (!Check(Until(()=>first.State==VoiceState.Playing,24000) && first.Elapsed>=resume-10,
                "Resuming after idle release uses saved milliseconds in a new native worker")) return false;
            VoicePlayback.Shutdown();
            if (!Until(()=>VoicePlayback.Released.IsCompleted)) return false;
            VoicePlayback.CheckPortable = true;
            var portable = new VoiceNote("fixture:silent",0);
            VoicePlayback.Toggle(portable);
            if (!Check(Until(()=>portable.State == VoiceState.Playing && portable.Elapsed > 0),
                "The shared LibVLC backend plays a silent fixture without a Windows voice process")) return false;
            VoicePlayback.Toggle(portable);
            if (!Check(portable.State==VoiceState.Paused,"Portable backend pauses through the same controls")) return false;
            VoicePlayback.Toggle(portable);
            return Check(Until(()=>portable.State==VoiceState.Idle && VoicePlayback.Idle),
                "Portable backend resumes and releases the shared voice slot at end of stream");
        }
        finally
        {
            VoicePlayback.Shutdown();
            VoicePlayback.CheckPortable = false;
            Until(()=>VoicePlayback.Released.IsCompleted);
            log.WriteLine($"Voice helper final exit {HostExitCode}");
            Sources.Clear();
        }
    }
}
