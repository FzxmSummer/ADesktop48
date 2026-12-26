namespace Desktop48.Media;

internal enum PlaybackProgress { Starting, Playing, Waiting, Stalled }

// Sample renderer output, not the input state alone. VLC can remain in Playing
// on a blocked network read, or report Buffering while frames still arrive.
internal sealed class PlaybackHealth
{
    private long _observed = -1, _progress, _read, _clock, _output, _bytes, _stable;
    internal bool Stable(long now) => _observed >= 0 && now - _stable >= 15000 && now - _progress < 1500;
    internal void Reset() => _observed = -1;

    internal PlaybackProgress Observe(long now, long clock, long output, long bytes, bool live)
    {
        // Do not declare a stall merely because the PC slept or the dispatcher
        // was suspended. At least two actual player samples are required.
        if (_observed < 0 || now - _observed > 3500 || output < _output)
        {
            _observed = _progress = _read = _stable = now;
            (_clock,_output,_bytes) = (clock,output,bytes);
            return PlaybackProgress.Starting;
        }
        _observed = now;
        if (bytes > _bytes) _read = now;
        _bytes = bytes;
        // Once a renderer reports presentation counters, the demux clock or
        // an audio track alone must not hide a frozen video. Some streams
        // expose no counters. Use the media clock only in that case.
        bool moved = output > _output || (output == 0 && clock > _clock);
        if (moved)
        {
            _progress = now;
            _clock = clock;
            _output = output;
        }
        long stalled = now - _progress;
        if (stalled < 1400) return PlaybackProgress.Playing;
        _stable = now;
        return stalled >= 10000 || stalled >= (live ? 6500 : 5000) && now - _read >= 4500
            ? PlaybackProgress.Stalled : PlaybackProgress.Waiting;
    }
}
