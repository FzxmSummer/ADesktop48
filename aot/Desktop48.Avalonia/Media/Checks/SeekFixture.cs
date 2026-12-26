using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;

namespace Desktop48.Media;

// Offline player diagnostics only. A real HTTP transport makes LibVLC discard
// its read-ahead buffer and issue byte ranges when the user jumps far enough.
internal sealed class SeekFixture : IDisposable
{
    internal const long DurationMs = 36_000;
    private const int Width = 256, Height = 144, Fps = 12;
    private const int Frames = (int)(DurationMs / 1000 * Fps);
    private const int FrameBytes = Width * Height * 3 / 2;
    private const int ChunkBytes = FrameBytes + 8;
    private const int Length = 224 + Frames * ChunkBytes + 8 + Frames * 16;
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource stop = new();
    private readonly FileStream video;
    private int ranges, stalls, stallNext;

    internal Uri Address { get; }
    internal static readonly Uri TestReferer = new("https://live.bilibili.com/12345");
    internal volatile bool ReceivedHeaders;
    internal volatile bool FailedRoute;
    internal int Ranges => Volatile.Read(ref ranges);
    internal int Stalls => Volatile.Read(ref stalls);
    internal bool StallNextRange
    {
        get => Volatile.Read(ref stallNext) != 0;
        set => Volatile.Write(ref stallNext, value ? 1 : 0);
    }

    internal SeekFixture(string dir)
    {
        if (!StartupProbe.Active || StartupProbe.Preview)
            throw new InvalidOperationException("Requires an isolated offline profile.");
        string name = $"seek-{Guid.NewGuid():N}.avi";
        video = new FileStream(Path.Combine(dir, name), FileMode.CreateNew, FileAccess.ReadWrite,
            FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.RandomAccess | FileOptions.DeleteOnClose);
        try
        {
            WriteClip();
            listener.Start();
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{name}");
            _ = Accept(stop.Token);
        }
        catch { Dispose(); throw; }
    }

    // Standard RIFF AVI, one silent I420 stream. All frames are independently
    // decodable. The final idx1 table stores offsets relative to the movi tag.
    private void WriteClip()
    {
        using var writer = new BinaryWriter(video, Encoding.ASCII, leaveOpen: true);
        void Four(string code) => writer.Write(Encoding.ASCII.GetBytes(code));
        void Ints(params ReadOnlySpan<int> fields)
        {
            foreach (var field in fields) writer.Write(field);
        }
        Four("RIFF"); Ints(Length - 8); Four("AVI ");
        Four("LIST"); Ints(192); Four("hdrl");
        Four("avih"); Ints(56, 1_000_000 / Fps, Fps * ChunkBytes, 0, 0x10, Frames, 0,
            1, FrameBytes, Width, Height, 0, 0, 0, 0);
        Four("LIST"); Ints(116); Four("strl");
        Four("strh"); Ints(56); Four("vids"); Four("I420");
        Ints(0, 0, 0, 1, Fps, 0, Frames, FrameBytes, -1, 0, 0, Width | Height << 16);
        Four("strf"); Ints(40, 40, Width, Height, 1 | 12 << 16); Four("I420");
        Ints(FrameBytes, 0, 0, 0, 0);
        Four("LIST"); Ints(4 + Frames * ChunkBytes); Four("movi");
        var frame = new byte[FrameBytes];
        frame.AsSpan(Width * Height).Fill(128);
        for (int i = 0; i < Frames; i++)
        {
            // Moving grayscale bars make a frozen picture easy to identify.
            for (int x = 0; x < Width; x++) frame[x] = (byte)(20 + (x + i * 5) % 210);
            for (int y = 1; y < Height; y++) frame.AsSpan(0, Width).CopyTo(frame.AsSpan(y * Width));
            Four("00db"); Ints(FrameBytes);
            writer.Write(frame);
        }
        Four("idx1"); Ints(Frames * 16);
        for (int i = 0; i < Frames; i++)
        {
            Four("00db"); Ints(0x10, 4 + i * ChunkBytes, FrameBytes);
        }
        writer.Flush();
        if (video.Length != Length) throw new InvalidDataException("Unexpected AVI size.");
    }

    private async Task Accept(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
                _ = Serve(await listener.AcceptTcpClientAsync(token).ConfigureAwait(false), token);
        }
        catch (Exception) when (token.IsCancellationRequested) { }
    }

    private async Task Serve(TcpClient client, CancellationToken token)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            using var reader = new StreamReader(stream, Encoding.ASCII);
            var request = (await reader.ReadLineAsync(token))?.Split(' ');
            if (request is not ["GET" or "HEAD", var path, _]) return;
            bool head = request[0] == "HEAD";
            string? range = null;
            bool agent = false, referer = false;
            while (await reader.ReadLineAsync(token) is { Length: > 0 } line)
            {
                if (line.StartsWith("Range:", StringComparison.OrdinalIgnoreCase)) range = line[6..].Trim();
                if (line.StartsWith("Referer:", StringComparison.OrdinalIgnoreCase)) referer = line[8..].Trim() == TestReferer.AbsoluteUri;
                if (line.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase)) agent = line[11..].Contains("Mozilla/");
            }
            if (path != Address.AbsolutePath)
            {
                FailedRoute = true;
                await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray(),token);
                return;
            }
            if (agent && referer) ReceivedHeaders = true;

            long start = 0, end = Length - 1;
            if (range != null)
            {
                if (!RangeHeaderValue.TryParse(range, out var value) || value.Ranges.Count != 1 ||
                    !value.Unit.Equals("bytes", StringComparison.OrdinalIgnoreCase)) return;
                var part = value.Ranges.First();
                start = part.From ?? Math.Max(0, Length - part.To!.Value);
                if (part.From != null && part.To != null) end = Math.Min(end, part.To.Value);
                if (start > end)
                {
                    await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{Length}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"), token);
                    return;
                }
            }
            if (!head && start > 0)
            {
                Interlocked.Increment(ref ranges);
                if (Interlocked.Exchange(ref stallNext, 0) != 0)
                {
                    Interlocked.Increment(ref stalls);
                    // Only this response stalls. A reconnect can immediately
                    // issue its own request on another connection.
                    await Task.Delay(15_000, token);
                }
            }
            string status = range == null ? "200 OK" : "206 Partial Content";
            string partial = range == null ? "" : $"Content-Range: bytes {start}-{end}/{Length}\r\n";
            var headers = $"HTTP/1.1 {status}\r\nContent-Type: video/x-msvideo\r\nAccept-Ranges: bytes\r\n" +
                $"{partial}Content-Length: {end - start + 1}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(headers), token);
            if (head) return;

            // Limit each connection to roughly twice playback speed. The file
            // handle is shared, but concurrent readers never share a cursor.
            var buffer = new byte[49152];
            while (start <= end)
            {
                int size = (int)Math.Min(end - start + 1, buffer.Length);
                int read = await RandomAccess.ReadAsync(video.SafeFileHandle, buffer.AsMemory(0, size), start, token);
                if (read == 0) return;
                await stream.WriteAsync(buffer.AsMemory(0, read), token);
                start += read;
                if (start <= end) await Task.Delay(36, token);
            }
        }
        catch (Exception e) when (e is IOException or SocketException or ObjectDisposedException or OperationCanceledException) { }
    }

    public void Dispose()
    {
        stop.Cancel();
        listener.Stop();
        video.Dispose();
        stop.Dispose();
    }
}
