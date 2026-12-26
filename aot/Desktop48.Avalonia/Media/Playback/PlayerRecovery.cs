using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private readonly PlaybackHealth _health = new();
    private bool _replayRecovered;
    private int _liveRetries;

    private bool RetryLive()
    {
        if (_closed || !Source.Live || Source.RenewAddress == null) return false;
        if (_liveRetries >= 2)
        {
            Finished(Appearance.English ? "Unable to connect to this stream. Refresh the room or retry."
                : "未能连接直播流，请刷新房间或重试。",true);
            return true;
        }
        ++_liveRetries;
        _ = RestartPlayer(renew:true);
        return true;
    }

    // Preserve the last confirmed playhead on a mid-stream failure. This is
    // independent of the shorter interval while a seek is still outstanding.
    private bool RecoverPlayback(long time)
    {
        if (Source.Live) return RetryLive();
        if (Source.RoomVideo || _timelineLength <= 0 || Source.Address.IsFile) return false;
        long position = Math.Clamp(_lastPosition > 0 ? _lastPosition : time,0,_timelineLength);
        if (_timelineLength-position < 800) return false;
        var retry = new ReplayJump(position,_timelineLength,_paused);
        if (_replayRecovered) retry = retry.Reopen();
        _jump = retry;
        Seek.Value = (double)position/_timelineLength;
        ShowClock(position,_timelineLength);
        RecoverJump(retry);
        return true;
    }

    private bool MonitorPlayback(VLCState state,long now,long time,out bool waiting)
    {
        waiting = false;
        if (!_ready || _seeking || _paused || Source.Address.IsFile || Source.RoomVideo ||
            WindowState == Avalonia.Controls.WindowState.Minimized || _media == null)
        {
            _health.Reset();
            return false;
        }
        var stats = _media.Statistics;
        var progress = _health.Observe(now,time,_audio ? stats.PlayedAudioBuffers : stats.DisplayedPictures,
            stats.DemuxReadBytes,Source.Live);
        if (_health.Stable(now)) { _liveRetries = 0; _replayRecovered = false; }
        waiting = progress == PlaybackProgress.Waiting ||
            state == VLCState.Buffering && progress == PlaybackProgress.Starting;
        if (progress != PlaybackProgress.Stalled) return false;
        if (RecoverPlayback(time)) return true;
        if (!Source.Live && _timelineLength > 0 && _lastPosition >= _timelineLength-800)
            Finished(Ui.L("播放完毕"),false);
        else Finished(Appearance.English ? "The stream stopped responding. Please retry." : "视频长时间无响应，请重试。",true);
        return true;
    }
}
