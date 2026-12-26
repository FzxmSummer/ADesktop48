using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Desktop48.Media;

// These VOD playlists concatenate recordings whose MPEG-TS clocks start again
// at zero. VLC 3 accepts a global seek but can then discard every decoded frame.
// Keep the presentation timeline here and expose one clock at a time to VLC.
internal sealed class HlsTimeline
{
    private static readonly HttpClient Client = Pocket.NewClient(5,2);
    private readonly List<(long Start, byte[] Body)> periods = [];
    internal long Length { get; private set; }
    internal int Count => periods.Count;
    internal long Start(int index) => periods[index].Start;
    internal int Locate(long time) => Math.Max(0,periods.FindLastIndex(p => p.Start <= time));
    internal Manifest Open(int index) => new(periods[index].Body);

    private static bool Allowed(Uri uri) => uri.Scheme == "https" && uri.Host == "idol-vod.48.cn"
        && uri.IsDefaultPort && uri.UserInfo.Length == 0 && uri.Fragment.Length == 0;

    internal static async Task<HlsTimeline?> ReadAsync(StreamSource source,CancellationToken ct)
    {
        var uri = source.Address;
        if (source.Live || !Allowed(uri) || !uri.AbsolutePath.EndsWith(".m3u8",StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.UserAgent.ParseAdd(StreamSource.Agent);
            request.Headers.Referrer = source.Referer;
            using var response = await Client.SendAsync(request,ct).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode || response.RequestMessage?.RequestUri is not { } final || !Allowed(final))
                return null;
            return Parse(final,await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or IOException or OperationCanceledException or FormatException)
        { return null; }
    }

    // Deliberately narrow. Master, encrypted, ranged, live and unknown playlists
    // retain the original demuxer and its full tag semantics.
    internal static HlsTimeline? Parse(Uri origin,string text)
    {
        if (!text.StartsWith("#EXTM3U",StringComparison.Ordinal) || !text.TrimEnd().EndsWith("#EXT-X-ENDLIST",StringComparison.Ordinal))
            return null;
        var timeline = new HlsTimeline();
        string? target = null, pending = null;
        string cache = "";
        var body = new StringBuilder();
        decimal total = 0;
        void Flush()
        {
            if (body.Length == 0) return;
            string header = $"#EXTM3U\n#EXT-X-VERSION:3\n{cache}{target}\n#EXT-X-MEDIA-SEQUENCE:0\n#EXT-X-DISCONTINUITY\n";
            timeline.periods.Add((timeline.Length,Encoding.UTF8.GetBytes(header+body+"#EXT-X-ENDLIST\n")));
            timeline.Length = (long)Math.Round(total*1000);
            body.Clear();
        }
        foreach (string raw in text.Split('\n',StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (timeline.Count > 512) return null;
            if (pending != null)
            {
                if (raw.StartsWith('#') || !Uri.TryCreate(origin,raw,out var part) || !Allowed(part) ||
                    !part.AbsolutePath.EndsWith(".ts",StringComparison.OrdinalIgnoreCase)) return null;
                body.Append(pending).Append('\n').Append(part.AbsoluteUri).Append('\n');
                pending = null;
            }
            else if (raw.StartsWith("#EXTINF:",StringComparison.Ordinal))
            {
                int comma = raw.IndexOf(',');
                if (target == null || comma <= 8 || !decimal.TryParse(raw.AsSpan(8,comma-8),NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture,out var seconds) || seconds is < .001m or > 600) return null;
                total += seconds;
                pending = raw;
            }
            else if (raw.StartsWith("#EXT-X-TARGETDURATION:",StringComparison.Ordinal)) target = raw;
            else if (raw is "#EXT-X-ALLOW-CACHE:YES" or "#EXT-X-ALLOW-CACHE:NO") cache = raw+"\n";
            else if (raw == "#EXT-X-DISCONTINUITY") Flush();
            else if (raw is not ("#EXTM3U" or "#EXT-X-VERSION:3" or "#EXT-X-MEDIA-SEQUENCE:0" or "#EXT-X-ENDLIST")) return null;
        }
        Flush();
        return pending == null && timeline.Count > 1 ? timeline : null;
    }

    // Serve only a fixed in-memory manifest on loopback. Video goes directly
    // from the original CDN to the decoder, with no file or segment proxy.
    internal sealed class Manifest : IDisposable
    {
        private readonly TcpListener listener = new(IPAddress.Loopback,0);
        private readonly CancellationTokenSource stop = new();
        internal Uri Address { get; }

        internal Manifest(byte[] body)
        {
            try { listener.Start(4); }
            catch { listener.Stop(); stop.Dispose(); throw; }
            Address = new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/{Guid.NewGuid():N}.m3u8");
            _ = Serve(body,stop.Token);
        }

        private async Task Serve(byte[] body,CancellationToken ct)
        {
            var header = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/vnd.apple.mpegurl\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n");
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    using var peer = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                    using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    limit.CancelAfter(2000);
                    var stream = peer.GetStream();
                    var bytes = new byte[8192];
                    int n = 0;
                    while (n < bytes.Length)
                    {
                        int read = await stream.ReadAsync(bytes.AsMemory(n),limit.Token).ConfigureAwait(false);
                        if (read == 0) break;
                        n += read;
                        if (bytes.AsSpan(0,n).IndexOf("\r\n\r\n"u8) < 0) continue;
                        var line = Encoding.ASCII.GetString(bytes,0,n).Split('\r',2)[0];
                        if (!line.StartsWith($"GET {Address.AbsolutePath} HTTP/1.",StringComparison.Ordinal) &&
                            !line.StartsWith($"HEAD {Address.AbsolutePath} HTTP/1.",StringComparison.Ordinal)) break;
                        await stream.WriteAsync(header,limit.Token).ConfigureAwait(false);
                        if (line.StartsWith("GET ",StringComparison.Ordinal))
                            await stream.WriteAsync(body,limit.Token).ConfigureAwait(false);
                        break;
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException or ObjectDisposedException)
                { if (ct.IsCancellationRequested) return; }
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            listener.Stop();
            stop.Dispose();
        }
    }
}
