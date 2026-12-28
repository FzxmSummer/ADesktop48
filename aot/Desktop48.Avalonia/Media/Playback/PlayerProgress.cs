using Avalonia.Controls;
using LibVLCSharp.Shared;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private long _liveOrigin = -1;

    // Dynamic DASH timelines may be expressed as Unix milliseconds. Display
    // elapsed play time instead of interpreting an absolute timestamp as hours.
    private long LiveElapsed(long time)
    {
        if (time < 86_400_000) return Math.Max(0,time);
        if (_liveOrigin<0 || time<_liveOrigin) _liveOrigin=time;
        return time-_liveOrigin;
    }

    private void Tick(object? sender, EventArgs args)
    {
        if (_closed || _player is not { } p) { _ticker.Stop(); return; }
        if (_busy) return;
        var state = p.State;
        _paused = _jump?.Pause ?? (state == VLCState.Paused);
        long now = Environment.TickCount64;
        var elapsed = now - _started;
        // An adaptive stream may keep the Buffering flag after the first
        // picture. Process pending audio notifications on either state.
        if (state == VLCState.Playing || _ready && !_paused && state == VLCState.Buffering)
            CheckAudioOutput(p,now);
        if (OpeningRoomClip &&
            (state is VLCState.Ended or VLCState.Error or VLCState.Stopped || elapsed >= 12000))
        {
            if (_roomClip == null) _ = BufferRoomClipAsync();
            else Finished(ClipError(),true);
            return;
        }
        if (SwitchPeriod()) return;
        if (state == VLCState.Ended && _hls != null && (_seeking || AdvancePeriod())) return;
        if (_jump != null && state is VLCState.Error or VLCState.Ended or VLCState.Stopped)
        {
            PollJump(p,state,now);
            return;
        }
        if (Source.Live && Source.RenewAddress != null &&
            (state is VLCState.Ended or VLCState.Stopped or VLCState.Error ||
             !_ready && !_paused && elapsed >= (_dash != null ? 20000 : 9500)) && RetryLive()) return;
        if (_ready && !_seeking && !_paused && !Source.Live &&
            (state is VLCState.Error or VLCState.Stopped ||
             state == VLCState.Ended && _lastPosition > 0 && _lastPosition < _timelineLength - 3500) &&
            RecoverPlayback(_lastPosition)) return;
        if (NeedsAdaptiveFallback(state, elapsed))
        {
            _ = ChangeQuality(true);
            return;
        }
        if (state is VLCState.Error or VLCState.Stopped) { Finished(Ui.L("播放失败，请检查网络或刷新播放地址。"), true); return; }
        if (state == VLCState.Ended) { Finished(Source.Live ? Ui.L("直播连接已结束") : Ui.L("播放完毕"), false); return; }
        if (!_ready && state != VLCState.Paused)
        {
            if (state == VLCState.Playing || p.VoutCount > 0)
            {
                uint w = 0, h = 0;
                p.Size(0, ref w, ref h);
                // A radio stream can advertise a video track but deliver only sound.
                // Let its chat canvas start with real audio output. ObservePicture below
                // still promotes the player to video if the first frame arrives later.
                bool audibleRadio=Source.MemberLive?.Radio==true && elapsed>=1600 &&
                    _media?.Statistics.PlayedAudioBuffers>2 && _media.Statistics.DisplayedPictures==0;
                bool audio = p.VoutCount==0 && (p.VideoTrackCount<=0 || audibleRadio) &&
                    p.AudioTrackCount>0 && (p.Time>0 || elapsed>1600);
                if (audio || p.VoutCount > 0 &&
                    (_media?.Statistics.DisplayedPictures > 0 || w > 0 && p.Time > 0 && elapsed > 1400))
                {
                    if (audio) ReadyForPlayback(true, 0);
                    else ObservePicture(p, true);
                }
                else Notice.Text = Ui.L("正在等待首帧…");
            }
            else if (state == VLCState.Buffering) Notice.Text = Ui.L("正在缓冲…");
            if (!_ready && _jump == null && elapsed > 20000)
            {
                Notice.Text = Ui.L("加载时间较长，可继续等待或重试");
                Retry.IsVisible = true;
                Retry.Content = Ui.L("重试");
            }
        }
        else if (_ready && !_paused && (_audio || Source.Live || _ratioChecks > 0 ||
            Environment.TickCount64 >= _nextPictureCheck) && p.VoutCount > 0)
            ObservePicture(p, _audio);
        if (PollJump(p,state,now)) return;
        long time = GlobalTime(p.Time);
        if (MonitorPlayback(state,now,time,out bool waiting)) return;
        if (_ready && _showComments && !_seeking) UpdateComments(time);
        Status.Text = state == VLCState.Paused ? Ui.L("已暂停") : waiting ? Ui.L("正在缓冲…") : "";
        if (_layer != null && !_feed.Empty && !_layer.OnTop) QueueDraw();
        if (!_seeking)
        {
            if (_hls == null && !Source.Live && p.Length is > 0 and var length) _timelineLength = length;
            if (_ready && !waiting && !Source.Live && time >= 0 && state is VLCState.Playing or VLCState.Paused or VLCState.Buffering)
                _lastPosition = time;
            Seek.IsEnabled = _ready && _timelineLength > 0 && (_hls != null || p.IsSeekable || Seek.IsEnabled);
            long shown = Source.Live ? LiveElapsed(time) : _lastPosition;
            if (_timelineLength > 0) Seek.Value = Math.Clamp((double)shown / _timelineLength, 0, 1);
            ShowClock(shown, _timelineLength);
        }
        if (state == VLCState.Paused)
        {
            RevealControls();
            _orbit.Stop();
            _ticker.Stop();
            _edge.Stop();
            VisualButton(StartStop, Glyph.Play, Ui.L("继续播放   空格"), filled:true);
        }
    }

    private void ReadyForPlayback(bool audio, double ratio, bool canResize = true)
    {
        _ratio = ratio;
        _ready = true;
        _audio = audio;
        Mini.IsEnabled=true;
        Snapshot.IsEnabled=!audio && !_savingFrame;
        Snapshot.IsVisible=!audio;
        if (_landingHidden) return;
        FitQuality(Stage.Bounds.Width);
        _orbit.Stop();
        Spinner.IsVisible = Retry.IsVisible = false;
        Splash.IsVisible = audio;
        Art.IsVisible = audio && !string.IsNullOrEmpty(Source.Cover);
        Notice.Text = audio ? Source.Title : "";
        if (Source.Live) BadgeText.Text = audio ? Ui.L("电台") : Ui.L("直播中");
        _ticker.Interval = TimeSpan.FromMilliseconds(Source.Live ? 480 : _jump != null ? 80 : 340);
        if (!audio && !IsActive && !StartupProbe.Active && _jump == null) ShowTransport(false);
        else RevealControls();
        SyncPointerTimer();
        if (canResize) MatchFirstPicture();
        // Start after playback is ready, without holding up video startup or reloading on every tick.
        if (_showComments && Source.Comments != null) LoadReplayComments();
        StartBiliChat();
        Fit();
    }
}
