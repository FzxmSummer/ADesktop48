namespace Desktop48.Media;

// VLC 3 can publish the requested time, return to the old demux clock,
// then finally deliver the new video. Only the last request owns the UI.
internal sealed class ReplayJump(long target, long length, bool pause)
{
    internal readonly long Target = Math.Clamp(target, 0, length);
    internal readonly long Length = length;
    internal bool Pause = pause, Switching, Reopened, Sent, ResumeRequested;
    internal long Started = Environment.TickCount64, FirstNear = -1, NearFrame, NearAt, FirstReady, Origin = -1;
    private long firstDecoded, lastClock, lastProgress, lastBytes, lastOutput;
    private int clockAdvances;
    internal ReplayJump Reopen() => new(Target, Length, Pause) { Reopened = true };

    internal bool Near(long time,long now,bool segmented,double rate)
    {
        // A large seek can first become observable several seconds past
        // its destination. Never relax a short skip onto its original clock.
        long after = Math.Abs(Origin-Target) >= 15000 && Origin >= 0 || Reopened && Target >= 15000 ? 6500 : 3200;
        if (FirstNear >= 0) after += (long)(Math.Clamp(now-NearAt,0,3500)*rate);
        return time >= 0 && time >= Target-(segmented ? 2500 : 900) && time <= Target+after;
    }

    internal bool OutputAdvanced(long now,long time,long output,long decoded,bool video)
    {
        if (FirstNear < 0 || output < NearFrame || time < lastClock-250)
        {
            FirstNear = lastClock = time;
            NearAt = now;
            NearFrame = output;
            firstDecoded = decoded;
            clockAdvances = 0;
            return false;
        }
        if (time-lastClock >= 40) { lastClock = time; clockAdvances++; }
        // A VLC Time echo, a decoder reset, and audio playing under a frozen
        // video are not proof of a successful seek.
        if (time-FirstNear < 80 || now-NearAt < 120) return false;
        return output > NearFrame || video && output == 0 && decoded > firstDecoded &&
            clockAdvances >= 2 && now-NearAt >= 450;
    }

    internal bool TimedOut(long now,long bytes,long pictures,bool approaching)
    {
        if (lastProgress == 0) lastProgress = Started;
        // Give a slow but active download a bounded grace period. Continuing
        // to play the wrong part of a stream must not extend it indefinitely.
        if (bytes > lastBytes || approaching && pictures > lastOutput) lastProgress = now;
        lastBytes = bytes;
        lastOutput = pictures;
        return now-Started >= (Reopened ? 15500 : 12000) ||
               now-lastProgress >= (Reopened ? 8500 : 5000);
    }
}

