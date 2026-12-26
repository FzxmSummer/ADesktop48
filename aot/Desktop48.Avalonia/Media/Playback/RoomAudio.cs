using LibVLCSharp.Shared;

namespace Desktop48.Media;

// Exactly one in-room decoder. Serialize stop/open on workers: native RTMP shutdown
// can block and a quick room switch must never overlap two voices.
internal static class RoomAudio
{
    private static readonly SemaphoreSlim Slot = new(1);
    private static readonly CancellationTokenSource Exit = new();
    private static readonly HashSet<Task> Workers=[];

    internal static Task PlayAsync(Uri address,Func<int> volume,Action audible,CancellationToken ct)
    {
        var work=Task.Run(async () =>
        {
            using var life=CancellationTokenSource.CreateLinkedTokenSource(ct,Exit.Token);
            var stop=life.Token;
            await Slot.WaitAsync(stop).ConfigureAwait(false);
            try
            {
                using var lease=await MediaHub.AcquireRecorderAsync().ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
                using var pipe=address.Scheme is "rtmp" or "rtmps"
                    ? await RoomAudioPipe.StartAsync(address,stop).ConfigureAwait(false) : null;
                try
                {
                    using var media=pipe==null ? new StreamSource("",address,true).Open(lease.Engine) :
                        new LibVLCSharp.Shared.Media(lease.Engine,pipe,":demux=rawaud",":rawaud-channels=2",
                            ":rawaud-samplerate=44100",":rawaud-fourcc=s16l",":live-caching=350");
                    await OutputAsync(lease.Engine,media,pipe,volume,audible,stop).ConfigureAwait(false);
                }
                finally { pipe?.Abort(); }
            }
            finally { Slot.Release(); }
        },ct);
        lock (Workers) Workers.Add(work);
        _=work.ContinueWith(t=>{ lock (Workers) Workers.Remove(t); },CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        return work;
    }

    private static async Task OutputAsync(LibVLC engine,LibVLCSharp.Shared.Media media,RoomAudioPipe? pipe,
        Func<int> volume,Action audible,CancellationToken stop)
    {
        media.AddOption(":no-video");
        media.AddOption(":no-spu");
        using var player=new MediaPlayer(engine);
        int applied=volume();
        player.Volume=applied;
        if (!player.Play(media)) return;
        try
        {
            long progress=Environment.TickCount64;
            long buffers=0;
            while (!stop.IsCancellationRequested)
            {
                await Task.Delay(85,stop).ConfigureAwait(false);
                int requested=volume();
                if (requested!=applied)
                {
                    player.Volume=requested;
                    applied=requested;
                }
                if (player.State is VLCState.Ended or VLCState.Error or VLCState.Stopped) return;
                var count=media.Statistics.PlayedAudioBuffers;
                if (count>buffers)
                {
                    if (buffers==0)
                    {
                        player.Volume=applied;
                        audible();
                    }
                    progress=Environment.TickCount64;
                    buffers=count;
                }
                else if (Environment.TickCount64-progress>15_000) return;
            }
        }
        finally
        {
            // Unblock any native read callback before stopping the player.
            pipe?.Abort();
            player.Stop();
        }
    }

    internal static async Task ShutdownAsync()
    {
        Exit.Cancel();
        Task pending;
        lock (Workers) pending=Task.WhenAll(Workers);
        try { await pending.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }
}
