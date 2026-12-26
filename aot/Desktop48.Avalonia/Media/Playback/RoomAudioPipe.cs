using System.Diagnostics;
using System.Text;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

// Some room FLV broadcasts announce a track with no codec before the actual HE-AACv2
// track. VLC can wait for that track indefinitely. Probe as a live stream and send
// only decoded stereo samples to the player, without any disk or loopback server.
internal sealed class RoomAudioPipe : MediaInput
{
    private readonly Process decoder;
    private readonly Stream pcm;
    private int closed;
    private RoomAudioPipe(Process process)
    {
        decoder=process;
        pcm=process.StandardOutput.BaseStream;
        CanSeek=false;
    }

    internal static async Task<RoomAudioPipe> StartAsync(Uri address,CancellationToken ct)
    {
        var url=address.AbsoluteUri;
        if (address.Scheme is not ("rtmp" or "rtmps") || url.Length>8192 ||
            url.IndexOfAny(['\r','\n','\0'])>=0) throw new InvalidDataException();
        using var converter=await FfmpegTools.OpenConverterAsync(ct).ConfigureAwait(false);
        var options=new ProcessStartInfo(converter.Name)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,
            StandardInputEncoding=new UTF8Encoding(false),
            Arguments="-hide_banner -nostats -loglevel quiet -protocol_whitelist pipe,rtmp,rtmps,tcp,tls " +
                "-analyzeduration 250000 -probesize 8192 -f concat -safe 0 -i pipe:0 " +
                "-map 0:a:0 -vn -sn -dn -ac 2 -ar 44100 -c:a pcm_s16le -f s16le -flush_packets 1 pipe:1"
        };
        options.Environment.Remove("FFREPORT");
        ct.ThrowIfCancellationRequested();
        var process=Process.Start(options) ?? throw new IOException();
        var input=new RoomAudioPipe(process);
        try
        {
            // Keep signed URLs out of the command line. One quoted ffconcat entry only.
            using var writer=process.StandardInput;
            writer.NewLine="\n";
            writer.WriteLine("file '"+url.Replace("'","'\\''")+"'");
            writer.WriteLine("option rtmp_live live");
            writer.WriteLine("option analyzeduration 350000");
            writer.WriteLine("option probesize 8192");
            return input;
        }
        catch { input.Abort(); input.Dispose(); throw; }
    }

    public override bool Open(out ulong size) { size=ulong.MaxValue; return true; }
    public override bool Seek(ulong offset)=>false;
    public override void Close() { }

    public override unsafe int Read(IntPtr buffer,uint length)
    {
        try { return pcm.Read(new Span<byte>(buffer.ToPointer(),(int)Math.Min(length,65536u))); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { return 0; }
    }

    internal void Abort()
    {
        if (Interlocked.Exchange(ref closed,1)!=0) return;
        try
        {
            if (!decoder.HasExited) decoder.Kill();
            decoder.WaitForExit(1200);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        finally { pcm.Dispose(); decoder.Dispose(); }
    }
}
