using System.Threading.Channels;
using Avalonia.Threading;
using Desktop48.Media;
using LibVLCSharp.Shared;
using VlcMedia = LibVLCSharp.Shared.Media;

namespace Desktop48.Social;

// Alternative for platforms without Media Foundation. All calls that can
// block on a native device or demuxer stay off the UI thread.
internal sealed class VlcVoiceOutput : IVoiceOutput
{
    private readonly record struct Command(string Op,int Seq,int Id,long Position,string? File);
    private readonly Channel<Command> commands = Channel.CreateBounded<Command>(
        new BoundedChannelOptions(24) { SingleReader=true,SingleWriter=true });
    public Task Completion { get; }
    public bool Ready { get; private set; }
    public VlcVoiceOutput() => Completion = Task.Run(RunAsync);
    public bool Send(string op,int sequence=0,int id=0,long ms=0,string? file=null) =>
        commands.Writer.TryWrite(new(op,sequence,id,ms,file));
    public void Close() => commands.Writer.TryComplete();

    private void Notify(Command command,string state,long position=0,long duration=0) =>
        Dispatcher.UIThread.Post(() => VoicePlayback.Report(this,state,command.Seq,command.Id,position,duration));

    private async Task RunAsync()
    {
        try
        {
            var engine = await MediaHub.GetEngineAsync().ConfigureAwait(false);
            using var player = new MediaPlayer(engine);
            Ready = true;
            Command current = default;
            bool paused = false;
            long requested = 0;
            while (true)
            {
                if (current.Id == 0 || paused)
                {
                    if (!await commands.Reader.WaitToReadAsync().ConfigureAwait(false)) break;
                }
                else if (commands.Reader.Completion.IsCompleted) break;
                while (commands.Reader.TryRead(out var next))
                {
                    if (next.Op == "clear") { player.Stop(); current = default; paused=false; continue; }
                    if (next.Op is "play" or "playFrom")
                    {
                        player.Stop();
                        if (next.File == null || !Path.IsPathFullyQualified(next.File) || !File.Exists(next.File))
                        {
                            Notify(next,"error");
                            current = default;
                            continue;
                        }
                        using var source = new VlcMedia(engine,new Uri(next.File));
                        source.AddOption(":no-video");
                        source.AddOption(":no-input-slave");
                        if (next.Position > 0)
                            source.AddOption(FormattableString.Invariant($":start-time={next.Position/1000d:0.###}"));
                        current = next;
                        paused = false;
                        requested = Environment.TickCount64;
                        if (!player.Play(source)) { Notify(next,"unsupported"); current=default; }
                    }
                    else if (current.Id == next.Id)
                    {
                        current = next;
                        if (next.Op == "pause") { player.SetPause(true); paused=true; }
                        if (next.Op == "seek") player.Time = next.Position;
                        if (paused) Notify(next,"paused",next.Op == "seek" ? next.Position : player.Time,player.Length);
                    }
                }
                if (current.Id == 0 || paused) continue;
                if (player.State is VLCState.Ended or VLCState.Error ||
                    player.State == VLCState.Stopped && Environment.TickCount64-requested > 700)
                {
                    Notify(current,player.State == VLCState.Ended ? "ended" : "unsupported",0,player.Length);
                    current = default;
                }
                else
                {
                    if (player.State == VLCState.Playing && player.Time >= 0)
                        Notify(current,"playing",player.Time,player.Length);
                    await Task.Delay(55).ConfigureAwait(false);
                }
            }
            player.Stop();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally
        {
            commands.Writer.TryComplete();
            Dispatcher.UIThread.Post(() => VoicePlayback.Exited(this));
        }
    }
}
