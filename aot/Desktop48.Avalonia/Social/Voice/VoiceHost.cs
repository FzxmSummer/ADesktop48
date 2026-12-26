using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Avalonia.Threading;

namespace Desktop48.Social;

// The UI owns the current note, generation, position and cancellation. The
// backend only gets a validated local file and sends time/status events.
internal interface IVoiceOutput
{
    Task Completion { get; }
    bool Ready { get; }
    bool Send(string op,int sequence=0,int id=0,long ms=0,string? file=null);
    void Close();
}

// Windows Media Foundation and WASAPI live in the isolated worker.
internal sealed class VoiceHost : IVoiceOutput
{
    private readonly Channel<string> commands = Channel.CreateBounded<string>(
        new BoundedChannelOptions(24) { SingleReader = true, SingleWriter = true });
    private readonly CancellationTokenSource life = new();
    public Task Completion { get; }
    public bool Ready { get; private set; }
    internal VoiceHost(bool probe) => Completion = Task.Run(() => RunAsync(probe));
    public bool Send(string op,int sequence=0,int id=0,long ms=0,string? file=null)
    {
        if (op == "clear") return commands.Writer.TryWrite(op);
        var line = FormattableString.Invariant($"{op}\t{sequence}\t{id}\t{ms}");
        return commands.Writer.TryWrite(file == null ? line : line + "\t" + file);
    }
    public void Close()
    {
        commands.Writer.TryComplete();
        if (!life.IsCancellationRequested) _ = life.CancelAsync();
    }

    private async Task RunAsync(bool probe)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = Path.Combine(AppContext.BaseDirectory,"Desktop48.Voice.exe"),
                Arguments = probe ? "--check-voice" : "--voice",
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
            }
        };
        bool started = false;
        Task? writing = null;
        var ct = life.Token;
        try
        {
            if (ct.IsCancellationRequested || !(started=process.Start())) return;
            var reader = process.StandardOutput;
            using var starting = CancellationTokenSource.CreateLinkedTokenSource(ct);
            starting.CancelAfter(TimeSpan.FromSeconds(22));
            if (await reader.ReadLineAsync().WaitAsync(starting.Token).ConfigureAwait(false) != "ready") return;
            Ready = true;
            starting.CancelAfter(Timeout.Infinite);
            writing = SendAsync(process.StandardInput,ct);
            while (!ct.IsCancellationRequested && await reader.ReadLineAsync().WaitAsync(ct).ConfigureAwait(false) is { } line)
            {
                if (line.Length > 160) break;
                Dispatcher.UIThread.Post(() => VoicePlayback.Receive(this,line));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally
        {
            commands.Writer.TryComplete();
            await life.CancelAsync().ConfigureAwait(false);
            if (started)
            {
                // EOF is also the fail-safe if the parent terminates unexpectedly.
                try
                {
                    if (writing != null)
                    {
                        try { await writing.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); }
                        catch (TimeoutException) { process.Kill(); }
                    }
                    try { process.StandardInput.Close(); } catch (IOException) { }
                    if (!process.WaitForExit(1800)) process.Kill();
                    if (probe && process.HasExited) VoiceChecks.HostExitCode = process.ExitCode;
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            Dispatcher.UIThread.Post(() =>
            {
                VoicePlayback.Exited(this);
                life.Dispose();
            });
        }
    }

    private async Task SendAsync(StreamWriter writer, CancellationToken ct)
    {
        try
        {
            await foreach (string message in commands.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                ct.ThrowIfCancellationRequested();
                await writer.WriteLineAsync(message.AsMemory(),ct).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            await life.CancelAsync().ConfigureAwait(false);
        }
    }
}
