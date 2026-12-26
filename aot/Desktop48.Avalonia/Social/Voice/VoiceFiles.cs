using System.Buffers;
using System.Diagnostics;
using Desktop48.Media;

namespace Desktop48.Social;

// The cache belongs to a single app session. Only the active request can write.
// File names are random, never derived from a chat, account or signed URL.
internal sealed class VoiceFiles
{
    private const int MaxOriginal = 16 * 1024 * 1024;
    private const int MaxDecoded = 60 * 1024 * 1024;
    private static readonly Lazy<HttpClient> Client = new(() => Pocket.NewClient(20,16));
    private readonly SemaphoreSlim gate = new(1,1);
    private readonly string folder = Path.Combine(Path.GetTempPath(), "Desktop48-vn-" + Guid.NewGuid().ToString("N"));
    private readonly List<Clip> clips = [];
    private sealed record Clip(string Source,string File,long Bytes);
    private bool closed;

    internal async Task<string> OpenAsync(string url,bool convert,CancellationToken ct,
        HttpClient? fixture = null)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ct.ThrowIfCancellationRequested();
            if (closed) throw new ObjectDisposedException(nameof(VoiceFiles));
            if (!Uri.TryCreate(url,UriKind.Absolute,out var uri) || !AttachmentHttp.Trusted(uri) ||
                uri.Scheme != "https" || (StartupProbe.Active != (fixture != null)))
                throw new InvalidDataException();
            var old = clips.Find(x => x.Source == url);
            if (old != null)
            {
                clips.Remove(old);
                if (File.Exists(old.File))
                {
                    clips.Insert(0,old);
                    if (!convert) return old.File;
                }
                else old = null;
            }
            Directory.CreateDirectory(folder);
            if (old == null)
            {
                var file = await FetchAsync(fixture ?? Client.Value,uri,ct).ConfigureAwait(false);
                old = new Clip(url,file,new FileInfo(file).Length);
                clips.Insert(0,old);
                Trim();
            }
            if (!convert) return old.File;
            using var tool = await FfmpegTools.OpenConverterAsync(ct).ConfigureAwait(false);
            var decoded = await ConvertAsync(tool.Name,old.File,ct).ConfigureAwait(false);
            clips[0] = new Clip(url,decoded,new FileInfo(decoded).Length);
            Delete(old.File);
            Trim();
            return decoded;
        }
        finally { gate.Release(); }
    }

    private void Trim()
    {
        long total = clips.Sum(x => x.Bytes);
        long budget = 64L * 1024 * 1024;
        while (clips.Count > 1 && (clips.Count > 8 || total > budget))
        {
            var last = clips[^1];
            clips.RemoveAt(clips.Count-1);
            total -= last.Bytes;
            Delete(last.File);
        }
    }

    private static string Format(ReadOnlySpan<byte> b)
    {
        if (b.StartsWith("RIFF"u8) && b.Slice(8,4).SequenceEqual("WAVE"u8)) return "wav";
        if (b.Slice(4,4).SequenceEqual("ftyp"u8) || b.Slice(4,4).SequenceEqual("moov"u8) ||
            b.Slice(4,4).SequenceEqual("mdat"u8)) return "m4a";
        if (b[0] == 0xff && (b[1]&0xf6) == 0xf0) return "aac";
        if (b.StartsWith("ID3"u8) || b[0] == 0xff && (b[1]&0xe0) == 0xe0) return "mp3";
        if (b.StartsWith("fLaC"u8)) return "flac";
        if (b.StartsWith("#!AMR"u8)) return "amr";
        if (b.StartsWith("OggS"u8)) return "ogg";
        throw new InvalidDataException("Unknown voice format");
    }

    private async Task<string> FetchAsync(HttpClient client,Uri source,CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(22));
        var token = timeout.Token;
        using var response = await AttachmentHttp.GetAsync(client,source,token,audio:true).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? length = response.Content.Headers.ContentLength;
        if (length is < 12 or > MaxOriginal) throw new InvalidDataException();
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        byte[] block = ArrayPool<byte>.Shared.Rent(32768);
        string? partial = null;
        try
        {
            await input.ReadExactlyAsync(block.AsMemory(0,12),token).ConfigureAwait(false);
            var target = Path.Combine(folder,Guid.NewGuid().ToString("N") + "." + Format(block.AsSpan(0,12)));
            await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                32768, FileOptions.Asynchronous | FileOptions.SequentialScan);
            partial = target;
            int count = 12;
            do
            {
                if (output.Position + count > MaxOriginal) throw new InvalidDataException();
                await output.WriteAsync(block.AsMemory(0,count),token).ConfigureAwait(false);
            }
            while ((count = await input.ReadAsync(block.AsMemory(),token).ConfigureAwait(false)) > 0);
            if (length.HasValue && output.Position != length.Value) throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
            return target;
        }
        catch
        {
            if (partial != null) Delete(partial);
            throw;
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
    }

    // Some Windows installations lack a decoder for AMR, Opus or other
    // attachments. The fallback is given a local file and a fixed demuxer.
    private async Task<string> ConvertAsync(string tool,string file,CancellationToken ct)
    {
        string target = Path.Combine(folder,Guid.NewGuid().ToString("N") + ".wav");
        var format = Path.GetExtension(file)[1..];
        if (format == "m4a") format = "mov";
        var start = new ProcessStartInfo(tool)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        start.Environment.Remove("FFREPORT");
        foreach (var arg in new[] { "-nostdin","-hide_banner","-loglevel","quiet","-n","-max_alloc","33554432",
            "-protocol_whitelist","file","-threads","1","-f",format,"-i",file,"-map","0:a:0","-map_metadata","-1",
            "-vn","-sn","-dn","-ac","1","-ar","48000","-c:a","pcm_s16le","-fs",MaxDecoded.ToString(),
            "-f","wav",target })
            start.ArgumentList.Add(arg);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var job = new Process { StartInfo=start };
        bool running = false;
        try
        {
            timeout.Token.ThrowIfCancellationRequested();
            if (!(running = job.Start())) throw new InvalidOperationException();
            await job.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            running = false;
            if (job.ExitCode != 0 || new FileInfo(target).Length is < 45 or >= MaxDecoded)
                throw new InvalidDataException();
            return target;
        }
        catch
        {
            if (running)
            {
                try { job.Kill(); job.WaitForExit(1500); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            Delete(target);
            throw;
        }
    }

    private static void Delete(string file)
    {
        try { File.Delete(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal async Task ClearAfterAsync(Task released)
    {
        await released.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            closed = true;
            clips.Clear();
            if (!Directory.Exists(folder) || File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var file in Directory.EnumerateFiles(folder))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out _)) Delete(file);
            Directory.Delete(folder,false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        finally { gate.Release(); }
    }
}
