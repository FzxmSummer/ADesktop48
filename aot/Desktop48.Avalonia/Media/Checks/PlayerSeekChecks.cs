using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private static void CheckPlaybackHealth(StreamWriter log)
    {
        static void Require(bool condition)
        {
            if (!condition) throw new InvalidOperationException("Unexpected renderer progress.");
        }
        var health = new PlaybackHealth();
        PlaybackProgress At(long ms,long output,long bytes=700) => health.Observe(ms,ms,output,bytes,false);
        Require(At(0,20)==PlaybackProgress.Starting && At(1600,20)==PlaybackProgress.Waiting &&
            At(3200,20)==PlaybackProgress.Waiting && At(5100,20)==PlaybackProgress.Stalled);
        log.WriteLine("PASS A moving clock cannot hide a frozen picture after a successful seek");
        health.Reset();
        for (int i=0;i<10;i++) Require(At(i*1000,21,1000+i)!=PlaybackProgress.Stalled);
        Require(At(10000,21,1010)==PlaybackProgress.Stalled);
        log.WriteLine("PASS Incoming bytes alone do not keep buffering alive indefinitely");
        health.Reset();
        for (int i=0;i<18;i++) Require(At(i*1000,i+1)!=PlaybackProgress.Stalled);
        Require(health.Stable(17000) && At(56000,18)==PlaybackProgress.Starting &&
            At(57000,0)==PlaybackProgress.Starting && At(58000,0)==PlaybackProgress.Playing);
        log.WriteLine("PASS Stable frames reset the retry budget, suspend and statistics reset are harmless");
    }

    private static void CheckJumpSamples(StreamWriter log)
    {
        const long target = 2_419_000, duration = 3_172_000;
        void Assert(bool passed,string name)
        {
            if (!passed) throw new InvalidOperationException(name);
            log.WriteLine("PASS "+name);
        }
        var jump = new ReplayJump(target,duration,false) { Origin=3100,Started=1000 };
        Assert(!jump.OutputAdvanced(1200,target,500,510,true) &&
            !jump.OutputAdvanced(1850,target,500,510,true) && !jump.Near(3600,1850,true,1),
            "A seek echo and playback advancing on the previous timeline do not confirm 40:19");
        jump.FirstNear = -1;
        Assert(jump.Near(target+3500,3600,false,1) &&
            !jump.OutputAdvanced(3600,target+3500,550,580,true) &&
            jump.Near(target+4500,4600,false,1) &&
            jump.OutputAdvanced(4600,target+4500,575,605,true),
            "Delayed frames and clock progress beyond the old 3.2 second boundary can confirm a long seek");
        Assert(!jump.OutputAdvanced(5000,target+4900,0,0,true) &&
            !jump.OutputAdvanced(5240,target+5140,0,8,true) &&
            !jump.OutputAdvanced(5500,target+5400,0,17,false) &&
            jump.OutputAdvanced(5760,target+5660,0,24,true),
            "Counter reset is not output. Missing presentation statistics require a valid video track and advancing decode and time");
        jump = new ReplayJump(60000,duration,false) { Origin=70000,Started=1000 };
        Assert(!jump.Near(70000,1100,true,1) && !jump.TimedOut(1100,200,4,false) &&
            jump.TimedOut(8100,200,4,false),"A backward skip ignores its old clock and detects a frozen download");
        jump = new ReplayJump(target,duration,false) { Started=1000 };
        Assert(!jump.TimedOut(2000,500,0,false) && !jump.TimedOut(8500,700,0,false) &&
            jump.TimedOut(15000,900,0,false),"A slow but active download has bounded extra time");
    }

    // The optional port is a loopback-only silent HLS fixture. No production
    // source, user configuration, account or window is opened by this probe.
    internal static int CheckSeeking(ushort port = 0, string probe = "--check-seek")
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"Desktop48-seek-{Environment.ProcessId}")).FullName;
        StartupProbe.Testing(dir);
        using var log = new StreamWriter(Path.Combine(dir,"seek.txt")) { AutoFlush = true };
        try
        {
            Program.Configure().SetupWithoutStarting();
            using var fixture = port == 0 ? new SeekFixture(dir) : null;
            bool longReplay = port > 0 && probe != "--check-seek-hls";
            string path = probe == "--check-seek-mp4-long" ? "replay.mp4" : longReplay ? "vod.m3u8" : "master.m3u8";
            bool fault = longReplay && !probe.EndsWith("-long",StringComparison.Ordinal);
            var source = new StreamSource("Replay test", fixture?.Address ?? new Uri($"http://127.0.0.1:{port}/{path}"),
                false, Comments:new Uri("https://example.invalid/comments"), PreferHighQuality:port > 0 && !longReplay)
            {
                RenewAddress = fault ? _ => Task.FromResult<Uri?>(new Uri($"http://127.0.0.1:{port}/fresh/vod.m3u8")) : null
            };
            var w = new PlayerWindow(source)
            {
                ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
                WindowStartupLocation = WindowStartupLocation.Manual, Width = 960, Height = 640
            };
            try { w.ExerciseSeek(fixture,log,longReplay,probe,dir); }
            finally
            {
                if (!w._closed) w.Close();
                if (probe == "--check-seek-hls-stall")
                    NativeVideoChecks.Pump(Task.WhenAll(Disposals.ToArray()),22000,"blocked decoder shutdown");
                WaitFor(() => w._release.IsCompleted && Disposals.Count == 0,"decoder shutdown");
            }
            log.WriteLine("PASS Seek window, native media and timers released");
            if (fixture != null) CheckLiveRoutes(fixture,log);
            return 0;
        }
        catch (Exception ex) { log.WriteLine(ex); return 2; }
        finally { MediaHub.Shutdown(); }
    }

    private static void CheckLiveRoutes(SeekFixture fixture,StreamWriter log)
    {
        int renewed = 0;
        var source = new StreamSource("Offline channel",new Uri(fixture.Address,"unavailable.flv"),true,SeekFixture.TestReferer)
        {
            RenewAddress = ct => { ct.ThrowIfCancellationRequested(); ++renewed; return Task.FromResult<Uri?>(fixture.Address); }
        };
        var view = new PlayerWindow(source)
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Width = 960, Height = 640
        };
        try
        {
            NativeClipChecks.ShowOffscreen(view);
            NativeVideoChecks.Pump(view.InitializePlayer(),8000,"starting test live room");
            WaitFor(() =>
            {
                view.Tick(null,EventArgs.Empty);
                return view._ready && view._media?.Statistics.DisplayedPictures > 2;
            },"HTTP live fallback");
            if (!fixture.FailedRoute || renewed != 1 || view.Source.Address != fixture.Address || view.Seek.IsVisible)
                throw new InvalidOperationException("Failed route did not switch exactly once to a healthy live input");
            log.WriteLine("PASS HTTP 404 on the first live route reconnects once and renders video on the second route");
            if (!fixture.ReceivedHeaders) throw new InvalidOperationException("Missing User-Agent or Referer on the backup live input");
            log.WriteLine("PASS Live decoder forwarded browser User-Agent and room Referer to the loopback server");
        }
        finally
        {
            if (!view._closed) view.Close();
            WaitFor(() => view._release.IsCompleted && Disposals.Count == 0,"live fallback shutdown");
        }
    }

    private void ExercisePointer(double ratio, bool move, StreamWriter log)
    {
        static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
        RevealControls();
        NativeClipChecks.Flush(this);
        var left = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        var right = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased);
        using var pointer = new Pointer(93,PointerType.Mouse,true);
        Point At(double x) => new(Seek.Bounds.Width*x,Seek.Bounds.Height/2);
        var local = At(move ? .38 : ratio);
        var hit = Seek.InputHitTest(local) as Control ?? Seek;
        hit.RaiseEvent(new PointerPressedEventArgs(hit,pointer,this,Seek.TranslatePoint(local,this)!.Value,0,left,KeyModifiers.None));
        Check(_seeking,"Cannot start dragging");
        var dest = Seek.TranslatePoint(At(ratio),this)!.Value;
        var captured = pointer.Captured as Control ?? hit;
        if (move)
            captured.RaiseEvent(new PointerEventArgs(PointerMovedEvent,captured,pointer,this,dest,32,
                new PointerPointProperties(RawInputModifiers.LeftMouseButton,PointerUpdateKind.Other),KeyModifiers.None));
        captured.RaiseEvent(new PointerReleasedEventArgs(captured,pointer,this,dest,64,right,KeyModifiers.None,MouseButton.Left));
        log.WriteLine($"  Pointer {(move ? "drag" : "click")} at {ratio:F3}, control={hit.GetType().Name}, preview={Seek.Value:F3}");
        Check(!_seeking && Math.Abs(Seek.Value-ratio)<.035,"Progress bar failed to commit the selected point");
        var sent = _jump;
        EndSeek();
        Check(sent != null && _jump == sent && _commentCursor == -1 && _feed.Empty,"Release must issue one request and clear the old overlay");
    }

    private void ExerciseSeek(SeekFixture? fixture, StreamWriter log, bool longReplay,string probe,string dir)
    {
        static void Check(bool condition, string reason)
        {
            if (!condition) throw new InvalidOperationException(reason);
        }
        NativeClipChecks.ShowOffscreen(this);
        var init = InitializePlayer();
        WaitFor(()=>init.IsCompleted,"opening replay");
        init.GetAwaiter().GetResult();
        WaitFor(() =>
        {
            Tick(null,EventArgs.Empty);
            return _ready && Seek.IsEnabled && _player is { Time:>100 } && _media?.Statistics.DisplayedPictures > 0;
        },"seekable HTTP replay");
        var length = _timelineLength;
        Check(length >= 30000, "Invalid fixture length");
        log.WriteLine($"PASS HTTP replay ready length={length} ms quality={Source.HasQualityModes}, frame={_media!.Statistics.DisplayedPictures}");
        void Drag(double ratio, bool move = false) => ExercisePointer(ratio,move,log);
        void Confirm(string phase, bool paused = false, bool expectReconnect = false)
        {
            var goal = _jump ?? throw new InvalidOperationException("Missing target");
            var watch = Stopwatch.StartNew();
            bool reconnect = false;
            long nextLog = 0;
            while (_jump != null)
            {
                Tick(null,EventArgs.Empty);
                if (_jump?.Reopened == true) reconnect = true;
                if (_landingHidden && (!Splash.IsVisible || Video.Width > 2 || !Seek.IsEnabled ||
                    !Seek.IsHitTestVisible || Clock.Text != $"{Format(goal.Target)} / {Format(length)}"))
                    throw new InvalidOperationException("Reopening revealed the old frame or lost timeline progress");
                if (_jump != null && Math.Abs(Seek.Value * length - goal.Target) > 1)
                    throw new InvalidOperationException("The old demux clock overwrote the pending target");
                if (watch.ElapsedMilliseconds >= nextLog)
                {
                    nextLog += 650;
                    log.WriteLine($"  {watch.ElapsedMilliseconds} ms: {_player?.State} native={_player?.Time} position={_player?.Position:F6} slider={Seek.Value:F6} frames={_media?.Statistics.DisplayedPictures} decoded={_media?.Statistics.DecodedVideo} demux={_media?.Statistics.DemuxReadBytes} ranges={fixture?.Ranges} reopened={reconnect}");
                }
                if (watch.ElapsedMilliseconds > 55000) throw new TimeoutException(phase);
                NativeVideoChecks.Pump(Task.Delay(50),1000,phase);
                Dispatcher.UIThread.RunJobs();
            }
            var player = _player ?? throw new InvalidOperationException(phase + " failed: " + Notice.Text);
            long landed = player.Time;
            Check(reconnect == expectReconnect && _ready && !_landingHidden && Seek.IsHitTestVisible &&
                Math.Abs(landed-goal.Target) < 4100 &&
                (player.State==VLCState.Paused)==paused && _commentCursor == _comments?.Cursor(landed),
                $"{phase} unexpected landing {landed} ms; wanted {goal.Target}, paused={_paused}, reopen={reconnect}, cursor={_commentCursor}");
            if (!paused)
            {
                long frames = _media!.Statistics.DisplayedPictures;
                WaitFor(()=>player.Time>landed && _media!.Statistics.DisplayedPictures>frames,"continuing playback after " + phase);
            }
            log.WriteLine($"PASS {phase}, target={goal.Target} ms landed={landed} ms, verified after {watch.ElapsedMilliseconds} ms");
        }

        if (longReplay)
        {
            const long chosen = 2_419_000;
            Check(Math.Abs(length - 3_172_000) < 1100, "Expected a 52:52 replay");
            void Jump(long ms)
            {
                BeginSeek();
                Seek.Value = (double)ms / length;
                EndSeek();
                Check(_jump?.Target == ms && Math.Abs(Seek.Value*length-ms)<1, "Long seek did not commit exact target");
            }
            var initial = Video.Ready.Result;
            Jump(chosen);
            if (probe is "--check-seek-hls-late" or "--check-seek-hls-retarget")
            {
                bool late = probe == "--check-seek-hls-late";
                var decoder = _player!;
                if (late) Confirm("Initial seek lands at 40:19 before the delayed 40:30 segment");
                long frames = _media!.Statistics.DisplayedPictures;
                long lastFrames = frames;
                long last = _lastPosition;
                var watch = Stopwatch.StartNew();
                while (!_landingHidden || _jump?.Reopened != true)
                {
                    Check(!Retry.IsVisible && Seek.IsEnabled && Seek.IsHitTestVisible &&
                        Seek.Value * length >= chosen - 1, "Playback reset before automatic recovery");
                    if (late)
                    {
                        last = _lastPosition;
                        lastFrames = _media!.Statistics.DisplayedPictures;
                        Check(_player == decoder && _jump == null, "Unexpected early restart");
                    }
                    if (watch.ElapsedMilliseconds > 35000) throw new TimeoutException("Waiting for recovery: " + probe);
                    Tick(null,EventArgs.Empty);
                    if (_landingHidden && _jump?.Reopened == true) break;
                    NativeVideoChecks.Pump(Task.Delay(30),1000,probe);
                    Dispatcher.UIThread.RunJobs();
                }
                long target = _jump.Target;
                Check(Splash.IsVisible && Seek.IsEnabled && Seek.IsHitTestVisible &&
                    Math.Abs(Seek.Value * length - target) < 1 && Clock.Text == $"{Format(target)} / {Format(length)}",
                    "Automatic recovery lost the seek bar");
                if (late)
                {
                    Check(lastFrames > frames && last > chosen && Math.Abs(last-target) < 1000,
                        $"Recovery ignored the last confirmed position {last}, reopened at {target}");
                    log.WriteLine($"PASS Playback advanced beyond 40:19 before recovery at {target} ms, frames={frames} to {lastFrames}");
                }
                else
                {
                    Check(target == chosen, "Original target lost while reconnecting");
                    Jump(84_000);
                }
                Confirm(late ? "Recovery after a post-seek freeze" : "Retarget during recovery to 01:24",expectReconnect:true);
                Check(Source.Address.AbsolutePath == "/fresh/vod.m3u8" && Video.Ready.Result != initial &&
                    _player != decoder && _retryJump == null && !Retry.IsVisible, "Recovery did not replace the stalled input");
                var replacement = _player!;
                long resumed = replacement.Time;
                frames = _media!.Statistics.DisplayedPictures;
                watch.Restart();
                do
                {
                    Tick(null,EventArgs.Empty);
                    Check(_player == replacement && _jump == null && !Retry.IsVisible &&
                        (late ? replacement.Time > chosen : replacement.Time is > 79_000 and < 120_000),
                        "A late callback replaced the recovered playback");
                    if (watch.ElapsedMilliseconds > 22000) throw new TimeoutException("Playback or decoder retirement: " + probe);
                    NativeVideoChecks.Pump(Task.Delay(50),1000,probe);
                    Dispatcher.UIThread.RunJobs();
                }
                while (decoder.NativeReference != 0 || replacement.Time < resumed + 1000 ||
                    late && replacement.Time < 2_431_000 || _media!.Statistics.DisplayedPictures <= frames);
                log.WriteLine($"PASS {probe} at {replacement.Time} ms, old decoder retired and frames still advancing");
                Close();
                return;
            }
            if (probe == "--check-seek-hls-missing")
            {
                void AssertRetry()
                {
                    WaitFor(() => { Tick(null,EventArgs.Empty); return Retry.IsVisible && _retryJump != null; },"missing segment");
                    NativeClipChecks.Flush(this);
                    Check(_retryJump?.Target == chosen && Seek.IsEnabled && Math.Abs(Seek.Value*length-chosen)<1 &&
                        Clock.Text == "40:19 / 52:52" && !string.IsNullOrEmpty(Notice.Text) && !_ticker.IsEnabled,
                        "An unavailable segment cleared or disabled the timeline");
                }
                AssertRetry();
                using (var picture = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(960,640)))
                {
                    picture.Render(Layout);
                    picture.Save(Path.Combine(dir,"Retry.png"),Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                }
                PlayClick(this,new RoutedEventArgs());
                AssertRetry();
                log.WriteLine("PASS Missing segment and manual retry preserve 40:19 / 52:52 and an enabled seek bar");
                Drag(.16,true);
                Confirm("A direct drag away from an unavailable segment resumes playback",expectReconnect:true);
                Close();
                return;
            }
            Confirm("52:52 replay to 40:19",expectReconnect:Source.RenewAddress!=null);
            if (Source.RenewAddress!=null)
            {
                Check(Source.Address.AbsolutePath=="/fresh/vod.m3u8","Recovery reused an expired address");
                if (probe == "--check-seek-hls-stall") Check(Video.Ready.Result != initial,"Blocked output reused");
                log.WriteLine($"PASS {probe} recovered with renewed address, surface replaced={Video.Ready.Result != initial}");
                Close();
                return;
            }
            Jump(84_000);
            Confirm("Long backwards jump to 01:24");
            PlayClick(this,new RoutedEventArgs());
            WaitFor(()=>_player?.State==VLCState.Paused,"pausing long replay");
            Tick(null,EventArgs.Empty);
            Jump(chosen);
            Confirm("Paused at 40:19",paused:true);
            PlayClick(this,new RoutedEventArgs());
            Confirm("Playback after 40:19 pause");
            Jump(180_000);
            Jump(1_501_000);
            Jump(3_080_000);
            Confirm("Multiple changes settle at 51:20");
            Close();
            return;
        }

        var baseline = _player!.Time;
        void Right() => PlayerShortcut(this,new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=Key.Right });
        Right();
        var first = _jump!.Target;
        Right();
        Check(first >= baseline+10000 && _jump!.Target==first+10000,"Rapid keys failed to accumulate");
        Confirm("Two quick +10s commands");
        Drag(.87);
        Drag(.16,true);
        Confirm("Rapid drag reverses direction and only the last target wins");
        PlayClick(this,new RoutedEventArgs());
        WaitFor(()=>_player?.State==VLCState.Paused,"pausing");
        Tick(null,EventArgs.Empty);
        Drag(.61);
        Confirm("Paused seek retains pause",paused:true);
        Check(!_ticker.IsEnabled && _pausedDestination != null,"Idle paused replay should retain its target without polling");
        PlayClick(this,new RoutedEventArgs());
        Confirm("Resume verifies the paused destination and actual frame progress");
        Tick(null,EventArgs.Empty);
        if (fixture != null)
        {
            var decoder = _player;
            int ranges = fixture.Ranges;
            fixture.StallNextRange = true;
            Drag(.12);
            Confirm("One stalled HTTP range resumes at the selected position",expectReconnect:true);
            Check(fixture.Stalls==1 && fixture.Ranges>ranges && decoder?.NativeReference==0 && _player!=decoder,
                "Did not retire the stalled decoder");
        }
        else
        {
            Drag(.27);
            var change = ChangeQuality(true);
            WaitFor(()=>change.IsCompleted,"changing HLS quality");
            change.GetAwaiter().GetResult();
            Confirm("HLS quality change keeps pending destination",expectReconnect:true);
        }
        PlayerShortcut(this,new KeyEventArgs { RoutedEvent=KeyDownEvent, Key=Key.End });
        WaitFor(() => { Tick(null,EventArgs.Empty); return _player == null; }, "end shortcut");
        Check(Seek.Value==1 && Retry.IsVisible && _jump==null && _retryJump==null &&
            _pausedDestination==null && !_ticker.IsEnabled && !TimelineLayer.IsVisible,"Ended replay left a pending jump");
        PlayClick(this,new RoutedEventArgs());
        WaitFor(() =>
        {
            Tick(null,EventArgs.Empty);
            return _ready && Seek.IsEnabled && _player is { Time:>100 };
        }, "replaying from the beginning");
        Check(Seek.Value < .25 && _jump==null, "Replay retained the previous position");
        log.WriteLine("PASS End exits playback cleanly and Replay opens at the beginning");
        Drag(.45);
        Close();
        Check(_closed && _jump==null && !_ticker.IsEnabled && _player==null,"Closed window retained a pending seek");
    }
}
