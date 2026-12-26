using Avalonia.Threading;
using LibVLCSharp.Shared;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private DashWindow? _dash;
    private HlsTimeline? _hls;
    private HlsTimeline.Manifest? _manifest;
    private Uri? _examined;
    private int _period;
    private long PeriodStart => _hls?.Start(_period) ?? 0;
    private long GlobalTime(long local) => local < 0 ? local : local + PeriodStart;

    private async Task PrepareReplay(CancellationToken token)
    {
        if (_examined != Source.Address || _jump is { Reopened:true } && _hls == null)
        {
            var timeline = await HlsTimeline.ReadAsync(Source,token);
            token.ThrowIfCancellationRequested();
            _examined = Source.Address;
            _hls = timeline;
        }
        if (_hls == null) return;
        _period = _hls.Locate(_jump?.Target ?? 0);
        try { _manifest = _hls.Open(_period); }
        catch (System.Net.Sockets.SocketException) { _hls = null; }
    }

    private async Task InitializePlayer()
    {
        if (_closed || _busy) return;
        _busy = true;
        using var opening = _opening = new CancellationTokenSource();
        try
        {
            // Cancel this window's wait only. Downloads and audio share the same engine.
            var engine = await MediaHub.GetEngineAsync().WaitAsync(opening.Token);
            if (_closed) return;
            var handle = await Video.Ready.WaitAsync(TimeSpan.FromSeconds(6), opening.Token);
            if (_closed) return;
            await PrepareReplay(opening.Token);
            var dash=await DashWindow.TryOpen(Source,opening.Token);
            if (_closed || opening.IsCancellationRequested) { dash?.Dispose(); return; }
            _dash=dash;
            if (Source.CanReopen?.Invoke() == false)
            {
                Finished(Appearance.English ? "The account changed. Reopen this room." : "账号已切换，请重新打开该直播间。",true);
                return;
            }
            _player = new MediaPlayer(engine);
            _player.EnableHardwareDecoding = true;
            _player.Hwnd = handle;
            _player.EnableKeyInput = false;
            var input = RoomFile is { } file ? Source with { Address=new Uri(file) } :
                _manifest != null ? Source with { Address=_manifest.Address, Referer=null } :
                _dash != null ? Source with { Address=_dash.Local, Referer=null } : Source;
            _media = input.Open(engine, _adaptive);
            if (_videoOnlyProbe) _media.AddOption(":no-audio");
            if (StartupProbe.Active && _radioAudioOnly) _media.AddOption(":no-video");
            // VLC's adaptive demuxer can start at the beginning of a 10s
            // segment, then load that same segment again on a precise seek.
            if (!SegmentedReplay && _jump is { Reopened:true, Target:>0 } jump)
                _media.AddOption(FormattableString.Invariant($":start-time={jump.Target/1000d:0.###}"));
            _player.Media = _media;
            if (StartPlayback(_player)) return;
            if (Source.Live && Source.RenewAddress != null)
            {
                var rejected = _player;
                Dispatcher.UIThread.Post(() => { if (!_closed && _player == rejected && !_busy) RetryLive(); });
                return;
            }
            if (!OpeningRoomClip || _roomClip != null)
            {
                Finished(Ui.L("播放失败，请检查网络或播放地址。"), true);
                return;
            }
        }
        catch (Exception ex)
        {
            if (_closed) return;
            Finished(Appearance.English
                ? $"Could not start the player. Check the libvlc folder ({ex.GetType().Name})."
                : $"无法初始化播放器，请检查 libvlc 目录（{ex.GetType().Name}）。", true);
            return;
        }
        finally { _opening = null; _busy = false; }
        // Play() may reject the URL synchronously, before the first timer tick.
        await BufferRoomClipAsync();
    }

    private bool StartPlayback(MediaPlayer p)
    {
        if (_jump is { } destination)
        {
            _timelineLength = destination.Length;
            if (!_seeking)
            {
                Seek.Value = (double)destination.Target / destination.Length;
                ShowClock(destination.Target,destination.Length);
            }
        }
        else
        {
            _timelineLength = _hls?.Length ?? 0;
            _lastPosition = 0;
            Seek.Value = 0;
            ShowClock(0,_timelineLength);
        }
        Loading(_jump != null ? ReconnectingText(_jump.Target) : Source.Live ? Ui.L("正在连接直播间…") : Ui.L("正在加载视频…"));
        _liveOrigin = -1;
        _started = Environment.TickCount64;
        if (_jump != null) _jump.Started = _started;
        _commentCursor = -1;
        _feed.Clear();
        CloseLayer();
        StartStop.IsEnabled = true;
        AttachAudio(p);
        if (!p.Play()) return false;
        if (_rateIndex > 0) p.SetRate(Rates[_rateIndex]);
        VisualButton(StartStop, Glyph.Pause, Ui.L("暂停   空格"), filled:true);
        _ticker.Interval = TimeSpan.FromMilliseconds(105);
        _ticker.Start();
        return true;
    }
}
