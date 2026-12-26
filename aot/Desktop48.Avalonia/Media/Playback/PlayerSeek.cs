using Avalonia.Input;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private ReplayJump? _jump, _retryJump, _pausedDestination;
    private bool SegmentedReplay => !Source.Live && (Source.HasQualityModes ||
        Source.Address.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase) ||
        Source.Address.AbsolutePath.EndsWith(".mpd",StringComparison.OrdinalIgnoreCase));
    private long _timelineLength, _dragLength, _lastPosition;
    private double _dragStart;

    // A reconnect keeps the time bar interactive. The newest request is
    // consumed by the new decoder once it has a seekable input.
    private bool CanScrub => !_closed && !Source.Live && Seek.IsEnabled && _timelineLength > 0 &&
        (_landingHidden && _jump != null || !_busy && (_ready || _retryJump != null));

    private void BeginSeek()
    {
        if (_seeking || !CanScrub) return;
        _dragLength = _timelineLength;
        _dragStart = Seek.Value;
        _seeking = true;
        RefreshTimeline();
    }

    private void PreviewSeek()
    {
        if (_seeking && _dragLength > 0)
        {
            ShowClock((long)Math.Round(Seek.Value * _dragLength),_dragLength);
            RefreshTimeline();
        }
    }

    private void EndSeek()
    {
        if (!_seeking) return;
        _seeking = false;
        RefreshTimeline();
        if (!CanScrub || _dragLength <= 0 ||
            Math.Abs(Seek.Value - _dragStart) < 0.0000001) return;
        RequestJump((long)Math.Round(Seek.Value * _dragLength), _dragLength);
    }

    private bool JumpKey(Key key)
    {
        if (_seeking || !CanScrub) return false;
        if (key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)) return false;
        long from = _jump?.Target ?? _retryJump?.Target ?? _pausedDestination?.Target ??
            (_player?.Time is >= 0 and long t ? GlobalTime(t) : _lastPosition);
        long target = key switch
        {
            Key.Left or Key.Down => from - 10_000,
            Key.Right or Key.Up => from + 10_000,
            Key.End => _timelineLength,
            _ => 0
        };
        RequestJump(target,_timelineLength);
        return true;
    }

    private void RequestJump(long target, long length)
    {
        if (Source.Live || _closed || length <= 0) return;
        _health.Reset();
        _replayRecovered = false;
        if (_landingHidden && _jump is { } opening)
        {
            _dash?.SeekTo(Math.Clamp(target,0,length));
            _jump = new ReplayJump(target,length,opening.Pause) { Reopened = opening.Reopened, Switching = true, Origin = _lastPosition };
            Seek.Value = (double)_jump.Target / length;
            ShowClock(_jump.Target,length);
            Notice.Text = ReconnectingText(_jump.Target);
            RefreshTimeline();
            return;
        }
        if (_busy) return;
        if (_retryJump is { } failed)
        {
            _retryJump = null;
            _jump = new ReplayJump(target,length,failed.Pause) { Reopened = true };
            Seek.Value = (double)_jump.Target / length;
            ShowClock(_jump.Target,length);
            _ = RestartPlayer(renew:true);
            return;
        }
        if (_player == null) return;
        _pausedDestination = null;
        _jump = new ReplayJump(target,length,_jump?.Pause ?? _paused) { Origin = _lastPosition };
        _commentCursor = -1;
        _feed.Clear();
        _frames.Stop();
        _layer?.Hide();
        Canvas.IsVisible = false;
        Seek.Value = (double)_jump.Target / length;
        ShowClock(_jump.Target,length);
        if (SwitchPeriod()) return;
        ShowJumpStatus();
        RevealControls();
        RefreshTimeline();
        _ticker.Interval = TimeSpan.FromMilliseconds(80);
        _ticker.Start();
    }

    private bool SwitchPeriod()
    {
        if (_jump == null || _hls == null || _hls.Locate(_jump.Target) == _period) return false;
        _jump.Switching = true;
        _ = RestartPlayer();
        return true;
    }

    // A short recording can finish before the renderer has acknowledged a
    // seek. Only chain at the end of this period, never on a premature EOF.
    private bool AdvancePeriod()
    {
        if (_hls == null || _period+1 >= _hls.Count || _seeking) return false;
        long next = _hls.Start(_period+1);
        long from = _jump?.Target ?? _lastPosition;
        if (next - Math.Max(PeriodStart,from) > 3500) return false;
        _pausedDestination = null;
        _replayRecovered = false;
        _jump = new ReplayJump(next,_hls.Length,_jump?.Pause ?? _paused) { Origin=from };
        return SwitchPeriod();
    }

    private void ShowJumpStatus()
    {
        Status.Text = Appearance.English ? "Seeking…" : "正在跳转…";
    }

    private void ShowClock(long now, long length)
    {
        Clock.Text = Source.Live || length <= 0 ? Format(now) : $"{Format(now)} / {Format(length)}";
    }

    // A paused demuxer can acknowledge Time before decoding anything. Keep
    // timers asleep, then verify progress on resume without issuing a second seek.
    private void VerifyAfterResume()
    {
        if (_pausedDestination is not { } paused) return;
        _pausedDestination = null;
        _jump = new ReplayJump(paused.Target,paused.Length,false)
        {
            Reopened = paused.Reopened, Sent = true, ResumeRequested = true, Origin = paused.Origin
        };
        _ticker.Interval = TimeSpan.FromMilliseconds(80);
        RefreshTimeline();
    }

    // Returns true while the old clock must stay hidden. No timers or seek
    // tasks are retained for superseded targets, including repeated keypresses.
    private bool PollJump(MediaPlayer player, VLCState state, long now)
    {
        if (_jump is not { } jump) return false;
        if (_seeking) return true;
        long elapsed = now - jump.Started;
        long remaining = jump.Length - jump.Target;
        if (remaining == 0 && elapsed >= 75 ||
            state == VLCState.Ended && (remaining <= 800 || jump.FirstNear >= 0 && remaining <= 3500))
        {
            _jump = null;
            Finished(Ui.L("播放完毕"),false);
            return true;
        }
        if (state is VLCState.Error or VLCState.Stopped or VLCState.Ended)
        {
            RecoverJump(jump);
            return true;
        }
        if (_timelineMode != PendingMode()) RefreshTimeline();
        if (elapsed < 75) return true;
        long time = GlobalTime(player.Time);
        bool segmented = SegmentedReplay;
        bool near = jump.Near(time,now,segmented,Rates[_rateIndex]);
        var stats = _media?.Statistics ?? default;
        long output = _audio ? stats.PlayedAudioBuffers : stats.DisplayedPictures;
        bool overdue = jump.TimedOut(now,_dash?.Received ?? stats.DemuxReadBytes,output,near || Math.Abs(time-jump.Target)<12000);
        if (_ready) ShowJumpStatus();
        // Every branch, including an unacknowledged pause and repeated
        // counter resets, has the same absolute deadline.
        if (overdue) { RecoverJump(jump); return true; }
        if (!_ready) return true;
        if (!jump.Sent)
        {
            // start-time restores position during a reopen. Some adaptive
            // demuxers ignore it until the first segment is available.
            if (jump.FirstReady == 0) jump.FirstReady = now;
            if (jump.Reopened && !segmented && !near && now-jump.FirstReady < 1400) return true;
            // A fresh period can start directly at its boundary. Further in,
            // the general HLS tolerance must not accept the first frame.
            if (!(jump.Reopened || jump.Switching) || !near || _hls != null && jump.Target-PeriodStart > 500)
            {
                if (!player.IsSeekable) return true;
                _dash?.SeekTo(jump.Target);
                // Some demuxers ignore start-time. Retry once by fraction after
                // the new surface has produced a frame, never both at once.
                if (jump.Reopened && !segmented) player.Position = (float)((double)jump.Target/jump.Length);
                else player.Time = jump.Target - PeriodStart;
                jump.Sent = true;
                return true;
            }
            jump.Sent = true;
        }
        if (state == VLCState.Paused && !jump.Pause && !jump.ResumeRequested)
        {
            player.SetPause(false);
            jump.ResumeRequested = true;
            return true;
        }
        if (!near || state is not (VLCState.Playing or VLCState.Paused or VLCState.Buffering))
        {
            jump.FirstNear = -1;
            return true;
        }
        bool advanced = jump.OutputAdvanced(now,time,output,stats.DecodedVideo,
            !_audio && player.VoutCount > 0 && _pixelWidth > 0 && _pixelHeight > 0);
        if (jump.Pause)
        {
            if (state != VLCState.Paused) { player.SetPause(true); return true; }
            if (now-jump.NearAt < 360) return true;
            _pausedDestination = jump;
        }
        else if (!advanced || state == VLCState.Paused) return true;
        _jump = null;
        RefreshTimeline();
        _ticker.Interval = TimeSpan.FromMilliseconds(340);
        _commentCursor = -1;
        _paused = jump.Pause;
        if (_landingHidden)
        {
            _landingHidden = false;
            Seek.IsHitTestVisible = Seek.Focusable = true;
            ReadyForPlayback(_audio,_ratio,false);
        }
        _health.Reset();
        RestoreAudio(player);
        SyncPointerTimer();
        return false;
    }

    private void RecoverJump(ReplayJump jump)
    {
        if (!jump.Reopened)
        {
            if (Source.HasQualityModes && !_adaptive) { _adaptive = true; ShowQualityMode(); }
            _replayRecovered = true;
            _jump = jump.Reopen();
            _ = RestartPlayer(renew:true);
            return;
        }
        Finished(Appearance.English ? "This section is unavailable. Retry or select another time below."
            : "暂时无法加载这段回放。可以重试，或在下方进度条改选其他时间。",true);
    }
}
