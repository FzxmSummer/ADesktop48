using Avalonia.Threading;
using Desktop48.Media;

namespace Desktop48.Social;

// The session outlives a room page. Retain only the route, never a view or an old signed URL.
internal static class MicListener
{
    internal sealed record Target(RoomChannel Channel,string Member,string Name);
    internal static Target? Current { get; private set; }
    private static CancellationTokenSource? playback;
    private static IDisposable? resumeTimeout;
    internal static bool Running => playback!=null;
    internal static bool Audible { get; private set; }
    internal static volatile int Volume;
    internal static event Action? Changed;
    internal static event Action<Target,bool>? Interrupted;

    internal static bool Matches(string? member,RoomChannel? channel) =>
        Current is { } t && t.Member==member && t.Channel.ServerId==channel?.ServerId && t.Channel.Id==channel.Id;

    internal static void Stop(bool forget=true)
    {
        resumeTimeout?.Dispose();
        resumeTimeout=null;
        var previous=playback;
        playback=null;
        Audible=false;
        if (forget) Current=null;
        else if (Current!=null)
        {
            // Audio stops now. Keep only the resume target for ten seconds.
            resumeTimeout=DispatcherTimer.RunOnce(()=>Stop(),TimeSpan.FromSeconds(10));
        }
        previous?.Cancel();
        Changed?.Invoke();
    }

    internal static void Toggle()
    {
        if (Running) Stop(false);
        else if (Current is { } target && !StartupProbe.Active)
            _=StartAsync(target,RoomMic.QueryAsync);
    }

    internal static void End()
    {
        if (Current is not { } target) return;
        Stop();
        Interrupted?.Invoke(target,true);
    }

    internal static async Task StartAsync(Target target,Func<RoomChannel,string,CancellationToken,Task<Uri?>> query)
    {
        Stop();
        VoicePlayback.Stop();
        using var session=playback=new CancellationTokenSource();
        var ct=session.Token;
        Current=target;
        Volume=PlayerSettings.Current.MicVolume;
        bool monitoring=false;
        int generation=0;
        try
        {
            for (;generation<2 && !ct.IsCancellationRequested;generation++)
            {
                Audible=false;
                Changed?.Invoke();
                if (generation>0) await Task.Delay(1200,ct);
                Uri? address;
                try { address=await query(target.Channel,target.Member,ct); }
                catch (Exception ex) when (generation==0 && ex is IOException or TimeoutException) { continue; }
                if (ct.IsCancellationRequested) return;
                if (address==null) { End(); return; }
                int attempt=generation;
                await RoomAudio.PlayAsync(address,()=>Volume,()=>Dispatcher.UIThread.Post(()=>
                {
                    if (ct.IsCancellationRequested || attempt!=generation) return;
                    Audible=true;
                    Changed?.Invoke();
                    if (!monitoring && !StartupProbe.Active) { monitoring=true; _=MonitorAsync(target,ct); }
                }),ct);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally
        {
            if (playback==session)
            {
                Stop(false);
                Interrupted?.Invoke(target,false);
            }
        }
    }

    private static async Task MonitorAsync(Target target,CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(15000,ct);
                var address=await RoomMic.QueryAsync(target.Channel,target.Member,ct);
                if (!ct.IsCancellationRequested && address==null) End();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* A network failure doesn't imply the host left. */ }
        }
    }
}
