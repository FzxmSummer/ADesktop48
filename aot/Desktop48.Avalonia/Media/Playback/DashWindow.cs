using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Desktop48.Media;

// VLC 3 can serialize the requests for separate audio/video tracks. For simple
// numbered DASH templates, fetch the pair concurrently and bound lookahead.
// All bytes come from the source over HTTPS. Nothing is staged on disk.
internal sealed class DashWindow : IDisposable
{
    private static readonly HttpClient Client = Pocket.NewClient(12, 2);
    private readonly TcpListener listener = new(IPAddress.Loopback,0);
    private readonly string prefix = "/" + Guid.NewGuid().ToString("N") + "/";
    private readonly CancellationTokenSource lifetime = new();
    private readonly Dictionary<string,Task<byte[]?>> segments = [];
    private readonly Queue<string> order = new();
    private readonly StreamSource source;
    private readonly byte[] manifest;
    private readonly string[] tracks;
    private readonly int ahead;
    private readonly double seconds;
    private readonly long start;
    private readonly long endSegmentExclusive;
    private int clients;
    private long received;
    internal long Received => Interlocked.Read(ref received);
    internal Uri Local { get; }

    internal static async Task<DashWindow?> TryOpen(StreamSource source,CancellationToken ct)
    {
        var uri = source.Address;
        if (uri.Scheme!="https" || uri.UserInfo.Length!=0 || !uri.IsDefaultPort ||
            !uri.AbsolutePath.EndsWith(".mpd",StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            var data = await Fetch(source,uri,ct).ConfigureAwait(false);
            if (data is not {Length: > 0 and <= 262144}) return null;
            using var reader = XmlReader.Create(new MemoryStream(data),new XmlReaderSettings
            {
                DtdProcessing=DtdProcessing.Prohibit, XmlResolver=null, MaxCharactersInDocument=262144
            });
            var root = XElement.Load(reader);
            var ns = root.Name.Namespace;
            if (root.Name.LocalName!="MPD" || root.Elements(ns+"Period").Count()!=1 ||
                source.Live != ((string?)root.Attribute("type")=="dynamic") ||
                root.Descendants().Any(el=>el.Name.LocalName is "BaseURL" or "SegmentList" or "Location" or
                    "SegmentBase" or "ContentProtection" or "SegmentTimeline")) return null;
            var sets = root.Descendants(ns+"AdaptationSet").ToArray();
            if (sets.Length!=2 || root.Descendants(ns+"SegmentTemplate").Count()!=2 ||
                !sets.Any(s=>(string?)s.Attribute("mimeType")=="video/mp4") ||
                !sets.Any(s=>(string?)s.Attribute("mimeType")=="audio/mp4")) return null;
            var ids = new List<string>();
            long first = -1;
            double duration = 0;
            foreach (var set in sets)
            {
                var template=set.Element(ns+"SegmentTemplate");
                var track=set.Elements(ns+"Representation").SingleOrDefault();
                if (template==null || track==null || (string?)template.Attribute("media")!="$RepresentationID$/$Number$.m4s" ||
                    (string?)template.Attribute("initialization")!="$RepresentationID$/init.mp4" ||
                    (string?)track.Attribute("id") is not {Length: >0 and <=48} id ||
                    id.Any(c=>!char.IsAsciiLetterOrDigit(c) && c!='_' && c!='-') || ids.Contains(id)) return null;
                long number = (long?)template.Attribute("startNumber") ?? 1;
                double len = ((long?)template.Attribute("duration") ?? 0)/(double)((long?)template.Attribute("timescale") ?? 1);
                long rate = (long?)track.Attribute("bandwidth") ?? 0;
                if (!double.IsFinite(len) || len is <1 or >12 || rate<=0 || rate*len>8_000_000 ||
                    number is <0 or >int.MaxValue || ids.Count!=0 && (first!=number || Math.Abs(duration-len)>.001)) return null;
                first=number;
                duration=len;
                ids.Add(id);
            }
            ct.ThrowIfCancellationRequested();
            var length = root.Attribute("mediaPresentationDuration") is { } total ?
                XmlConvert.ToTimeSpan(total.Value).TotalSeconds : 0;
            return new DashWindow(source,data,ids.ToArray(),first,duration,length);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested) { return null; }
    }

    private DashWindow(StreamSource stream,byte[] data,string[] ids,long first,double duration,double length)
    {
        (source,manifest,tracks,start,seconds)=(stream,data,ids,first,duration);
        endSegmentExclusive=length>0 ? start+(long)Math.Ceiling(length/seconds) : long.MaxValue;
        ahead = duration<=3 ? 3 : 1;
        listener.Start(8);
        Local=new Uri($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}{prefix}stream.mpd");
        _=Accept(lifetime.Token);
        foreach (var id in tracks) _=Read(id+"/init.mp4");
        if (!source.Live) Warm(start);
    }

    private static async Task<byte[]?> Fetch(StreamSource source,Uri uri,CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,uri);
        request.Headers.UserAgent.ParseAdd(StreamSource.Agent);
        request.Headers.Referrer=source.Referer;
        using var response=await Client.SendAsync(request,ct).ConfigureAwait(false);
        return response.StatusCode==HttpStatusCode.OK ? await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false) : null;
    }

    private async Task<byte[]?> Load(string name,CancellationToken ct)
    {
        try
        {
            var bytes=await Fetch(source,new Uri(source.Address,name),ct).ConfigureAwait(false);
            if (bytes!=null) Interlocked.Add(ref received,bytes.Length);
            return bytes;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private Task<byte[]?> Read(string path)
    {
        lock (segments)
        {
            if (lifetime.IsCancellationRequested) return Task.FromResult<byte[]?>(null);
            if (segments.TryGetValue(path,out var task))
            {
                if (!task.IsCompletedSuccessfully || task.Result!=null) return task;
                return segments[path]=Load(path,lifetime.Token);
            }
            // At most two initialization fragments plus ten media fragments,
            // including in-flight requests. The HTTP client caps each at 2 MiB.
            if (segments.Count>=12)
            {
                for (int i=order.Count; i>0; --i)
                {
                    string victim=order.Dequeue();
                    if (segments[victim].IsCompleted) { segments.Remove(victim); break; }
                    order.Enqueue(victim);
                }
                if (segments.Count>=12) return Task.FromResult<byte[]?>(null);
            }
            if (path.EndsWith(".m4s",StringComparison.Ordinal)) order.Enqueue(path);
            return segments[path]=Load(path,lifetime.Token);
        }
    }

    internal void SeekTo(long time)
    {
        if (!source.Live) Warm(start+(long)(time/1000d/seconds));
    }

    private void Warm(long n)
    {
        for (long i=n;i<endSegmentExclusive && i<=n+ahead;i++)
            foreach (var id in tracks) _=Read(FormattableString.Invariant($"{id}/{i}.m4s"));
    }

    private async Task Accept(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var client=await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if (Interlocked.Increment(ref clients)>8)
                {
                    Interlocked.Decrement(ref clients);
                    client.Dispose();
                }
                else _=Respond(client,ct);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    private async Task Respond(TcpClient client,CancellationToken ct)
    {
        using (client)
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(16));
            using var stream=client.GetStream();
            var input=new byte[8192];
            int used=0;
            while (used<input.Length)
            {
                int n=await stream.ReadAsync(input.AsMemory(used),timeout.Token).ConfigureAwait(false);
                if (n==0) return;
                used+=n;
                if (input.AsSpan(0,used).IndexOf("\r\n\r\n"u8)>=0) break;
            }
            int requestLineLength=input.AsSpan(0,used).IndexOf("\r\n"u8);
            if (requestLineLength<0 || Encoding.ASCII.GetString(input,0,requestLineLength).Split(' ') is not ["GET" or "HEAD",var path,_] ||
                !path.StartsWith(prefix,StringComparison.Ordinal)) return;
            string name=path[prefix.Length..];
            byte[]? data;
            if (name=="stream.mpd") data=manifest;
            else
            {
                // No general-purpose proxy. Derive the remote name exclusively
                // from the two validated representation IDs and a decimal index.
                if (name.Split('/') is not [var track,var segment] || !tracks.Contains(track)) return;
                if (segment!="init.mp4")
                {
                    if (segment.Length is <=4 or >18 || !segment.EndsWith(".m4s",StringComparison.Ordinal) ||
                        !segment[..^4].All(char.IsAsciiDigit) || !long.TryParse(segment[..^4],out long number) ||
                        number<start || number>=endSegmentExclusive) return;
                    Warm(number);
                }
                data=await Read(name).WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            string status=data==null ? "503 Service Unavailable" : "200 OK";
            string mime=name=="stream.mpd" ? "application/dash+xml" : "video/mp4";
            var header=Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: {mime}\r\nContent-Length: {data?.Length??0}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(header,timeout.Token).ConfigureAwait(false);
            if (data!=null && input[0]=='G') await stream.WriteAsync(data,timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally { Interlocked.Decrement(ref clients); }
    }

    private int disposed;
    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0) return;
        lifetime.Cancel();
        listener.Stop();
        lock (segments) segments.Clear();
        lifetime.Dispose();
    }
}
