using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private bool _videoOnlyProbe;

    // Anonymous, video-only network diagnostic. IDs are supplied at invocation,
    // never used to select a playback strategy. No URLs are written to the log.
    internal static int CheckPeriods(string id,string positions)
    {
        if (!ulong.TryParse(id,out _)) return 2;
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"Desktop48-period-{Environment.ProcessId}")).FullName;
        StartupProbe.Testing(dir);
        using var log = new StreamWriter(Path.Combine(dir,"period.txt")) { AutoFlush = true };
        try
        {
            var data = Pocket.PostAsync("/live/api/v1/live/getLiveOne",
                new JsonObject { ["liveId"]=id,["type"]=1,["userId"]="0" },token:"").GetAwaiter().GetResult();
            var uri = new Uri(data.Str("playStreamPath"));
            if (uri.Scheme!="https" || uri.Host!="idol-vod.48.cn" || !uri.IsDefaultPort) return 2;
            Program.Configure().SetupWithoutStarting();
            PlayerSettings.Current = new PlayerPreferences(Volume:0);
            var view = new PlayerWindow(new StreamSource("Replay check",uri,false))
            {
                _videoOnlyProbe = true, ShowActivated = false, ShowInTaskbar = false,
                WindowDecorations = WindowDecorations.None, WindowStartupLocation = WindowStartupLocation.Manual,
                Width = 960, Height = 640
            };
            try { view.ExercisePeriods(positions,log); }
            finally
            {
                if (!view._closed) view.Close();
                NativeVideoChecks.Pump(Task.WhenAll(Disposals.ToArray()),23000,"shutdown");
            }
            log.WriteLine("PASS released");
            return 0;
        }
        catch (Exception ex) { log.WriteLine("FAIL "+ex.GetType().Name+" "+ex.StackTrace); return 2; }
        finally { MediaHub.Shutdown(); }
    }

    private void ExercisePeriods(string positions,StreamWriter log)
    {
        NativeClipChecks.ShowOffscreen(this);
        NativeVideoChecks.Pump(InitializePlayer(),22000,"opening");
        var watch = Stopwatch.StartNew();
        string State() => $"elapsed={watch.ElapsedMilliseconds} period={_period} state={_player?.State} clock={_lastPosition} raw={_player?.Time} frames={_media?.Statistics.DisplayedPictures} target={_jump?.Target} retry={_jump?.Reopened}";
        void Until(Func<bool> ready)
        {
            long start = watch.ElapsedMilliseconds, next = start+3000;
            do
            {
                Dispatcher.UIThread.RunJobs();
                Tick(null,EventArgs.Empty);
                if (watch.ElapsedMilliseconds >= next) { log.WriteLine(State()); next += 3000; }
                if (_retryJump != null || !_busy && Retry.IsVisible || watch.ElapsedMilliseconds-start > 35000)
                { log.WriteLine("Failed at "+State()); throw new TimeoutException(); }
                if (ready()) return;
                NativeVideoChecks.Pump(Task.Delay(60),2000,"waiting");
            } while (true);
        }
        bool Output() => !_busy && _ready && !_landingHidden && _jump == null && _media?.Statistics.DisplayedPictures>1;
        Until(() => Output() && Seek.IsEnabled && _timelineLength>0);
        long length = _timelineLength;
        log.WriteLine($"PASS length={length} periods={_hls?.Count??1} "+State());
        foreach (var value in positions.Split(','))
        {
            long target = long.Parse(value.TrimStart('p','n','d','c','r'));
            bool pause = value.StartsWith('p');
            if (pause) { PlayClick(null,null!); Until(() => _player?.State == VLCState.Paused); }
            if (value.StartsWith('n'))
                Until(() => Output() && _lastPosition >= target);
            else
            {
                if (value.StartsWith('r') && _hls != null)
                {
                    RequestJump(_period == 0 ? _hls.Start(1) : 10000,length);
                    if (!_landingHidden) throw new InvalidOperationException("Period switch did not start");
                }
                if (value.StartsWith('d') || value.StartsWith('c'))
                {
                    ExercisePointer((double)target/length,value.StartsWith('d'),log);
                    target = _jump!.Target;
                }
                else RequestJump(target,length);
                Until(() => Output() && (!pause || _player?.State == VLCState.Paused));
                if (pause)
                {
                    if (Math.Abs(_lastPosition-target)>2500) throw new InvalidOperationException("Pause landed off target");
                    log.WriteLine("PASS paused "+State());
                    PlayClick(null,null!);
                    Until(Output);
                }
            }
            if (_timelineLength != length || Math.Abs(_lastPosition-target)>6500 ||
                _hls != null && _hls.Locate(target) != _period ||
                Math.Abs(Seek.Value*length-_lastPosition)>100) { log.WriteLine(State()); throw new InvalidOperationException(); }
            long frames = _media!.Statistics.DisplayedPictures, start = _lastPosition;
            Until(() => Output() && _lastPosition-start>=1100 && _media!.Statistics.DisplayedPictures-frames>=8);
            log.WriteLine($"PASS {value} +{_media!.Statistics.DisplayedPictures-frames} frames "+State());
        }
    }
}
