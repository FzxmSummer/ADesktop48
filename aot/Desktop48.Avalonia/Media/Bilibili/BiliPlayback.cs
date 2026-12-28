using System.Text.Json;

namespace Desktop48.Media;

// Shared by the Bilibili page and the empty Pocket48 live feed. Only JSON
// is fetched here. Media requests never receive the account's cookie header.
internal static class BiliLiveApi
{
    private static readonly HttpClient Api = Pocket.NewClient(10, 2);
    private static readonly SemaphoreSlim Slots = new(3);
    private static long limitedUntil;
    private static string L(string zh, string en) => Appearance.English ? en : zh;
    internal sealed class Problem(string message) : IOException(message);
    internal static string ConnectionError => L("直播间信息加载失败，请检查网络后重试。","Could not load this room. Check your connection and retry.");

    private static Problem Limited()
    {
        Interlocked.Exchange(ref limitedUntil, Environment.TickCount64 + 60_000);
        return new Problem(Ui.L("B 站暂时限制了访问，请稍后再试。"));
    }

    private static async Task<JsonElement> GetAsync(string path,long roomId,BiliAccount? account,CancellationToken ct)
    {
        var version = account?.SessionGeneration;
        await Slots.WaitAsync(ct);
        try
        {
            if (Environment.TickCount64 < Interlocked.Read(ref limitedUntil))
                throw new Problem(Ui.L("B 站暂时限制了访问，请稍后再试。"));
            using var request = new HttpRequestMessage(HttpMethod.Get,"https://api.live.bilibili.com/" + path);
            request.Headers.Referrer = new Uri($"https://live.bilibili.com/{roomId}");
            request.Headers.UserAgent.ParseAdd(StreamSource.Agent);
            request.Headers.Accept.ParseAdd("application/json, text/plain, */*");
            if (version != account?.SessionGeneration) throw new OperationCanceledException();
            account?.AttachPlaybackSession(request);
            using var response = await Api.SendAsync(request,ct);
            if (version != account?.SessionGeneration) throw new OperationCanceledException();
            if ((int)response.StatusCode is 412 or 429) throw Limited();
            if (!response.IsSuccessStatusCode) throw new Problem(ConnectionError);
            using var document = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
            var root = document.RootElement;
            switch (root.Str("code"))
            {
                case "0" when root.At("data").ValueKind == JsonValueKind.Object:
                    ct.ThrowIfCancellationRequested();
                    if (version is int current) account!.ObservePlaybackSession(request,response,current);
                    return root.At("data").Clone();
                case "-352" or "-412": throw Limited();
                case "-101": throw new Problem(L("该直播间需要有效的 B 站登录，请检查账号。","Sign in to Bilibili to watch this room."));
                case "-404" or "1": throw new Problem(L("未找到该直播间，请核对房间号。","Room not found. Check the room number."));
                default: throw new Problem(Ui.L("B 站接口暂不可用，请稍后重试。"));
            }
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException || e is IOException and not Problem)
        {
            ct.ThrowIfCancellationRequested();
            throw new Problem(ConnectionError);
        }
        finally { Slots.Release(); }
    }

    internal static BiliView.Room ParseRoom(JsonElement data)
    {
        if (!BiliView.RoomNumber(data.Str("room_id","roomid"),out var real) ||
            !long.TryParse(data.Str("live_status"),out long state) || state is < 0 or > 2)
            throw new Problem(Ui.L("B 站未返回有效数据。"));
        return BiliView.Describe(data,real,state);
    }

    internal static async Task<BiliView.Room> RoomAsync(long id,BiliAccount? account,CancellationToken ct) =>
        ParseRoom(await GetAsync($"room/v1/Room/get_info?room_id={id}",id,account,ct));

    internal static async Task<Uri[]> RoutesAsync(long roomId,BiliAccount? account,CancellationToken ct)
    {
        // Request the best tier the server authorizes. The returned current_qn
        // and signed query are authoritative, even when the tier differs.
        var data = await GetAsync($"xlive/web-room/v2/index/getRoomPlayInfo?room_id={roomId}&protocol=0,1&format=0,1&codec=0&qn=10000&platform=web",
            roomId,account,ct);
        if (data.Str("live_status") == "0") throw new Problem(L("该直播间刚刚下播。","This room just went offline."));
        if (data.Str("live_status") == "2") throw new Problem(L("该直播间正在轮播，请选择网页观看。","This is a rerun. Use Web to watch it."));
        var addresses = Routes(data);
        if (addresses.Length == 0) throw new Problem(L("未获得可用播放线路，请重试或选择网页观看。",
            "No compatible streams were returned. Retry or open the room on the web."));
        return addresses;
    }

    private static Uri? Address(string host,string path,string extra)
    {
        if (!Uri.TryCreate(host,UriKind.Absolute,out var origin) || origin.Scheme != "https" || !origin.IsDefaultPort ||
            origin.UserInfo.Length != 0 || origin.PathAndQuery != "/" || origin.Fragment.Length != 0 ||
            !(origin.IdnHost == "bilivideo.com" || origin.IdnHost.EndsWith(".bilivideo.com",StringComparison.OrdinalIgnoreCase)) ||
            !path.StartsWith('/') || path.StartsWith("//",StringComparison.Ordinal) || path.Contains('\\') ||
            path.Contains('#') || extra.Contains('#') || path.Any(char.IsControl) || extra.Any(char.IsControl)) return null;
        // base_url may already contain a query or its delimiter. Do not decode,
        // reorder or re-encode signed CDN parameters.
        string url = origin.GetLeftPart(UriPartial.Authority) + path;
        if (extra.Length > 0)
        {
            if (!url.EndsWith('?') && !url.EndsWith('&')) url += url.Contains('?') ? "&" : "?";
            url += extra[0] is '?' or '&' ? extra[1..] : extra;
        }
        return Uri.TryCreate(url,UriKind.Absolute,out var address) && address.IdnHost == origin.IdnHost ? address : null;
    }

    internal static Uri[] Routes(JsonElement data)
    {
        if (data.Str("live_status") is "0" or "2") return [];
        var hls = new List<Uri>();
        var flv = new List<Uri>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var stream in data.At("playurl_info").At("playurl").At("stream").Items())
        foreach (var format in stream.At("format").Items())
        {
            var items = (stream.Str("protocol_name"),format.Str("format_name")) switch
            {
                ("http_hls","ts") => hls,
                ("http_stream","flv") => flv,
                _ => null
            };
            if (items == null) continue;
            foreach (var codec in format.At("codec").Items())
            {
                if (codec.Str("codec_name") is not ("avc" or "")) continue;
                foreach (var server in codec.At("url_info").Items())
                {
                    var uri = Address(server.Str("host"),codec.Str("base_url"),server.Str("extra"));
                    if (uri != null && seen.Add(uri.AbsoluteUri)) items.Add(uri);
                }
            }
        }
        // Alternate transports immediately so a broken FLV or HLS route
        // does not consume the whole retry budget on a single protocol.
        var ordered = new List<Uri>(seen.Count);
        for (int i=0;i<Math.Max(hls.Count,flv.Count);i++)
        {
            if (i<hls.Count) ordered.Add(hls[i]);
            if (i<flv.Count) ordered.Add(flv[i]);
        }
        return ordered.ToArray();
    }
}

// Per-player route lifetime. The callback retains no page, view or raw cookie.
// A new account must never inherit another account's playback candidates.
internal sealed class BiliPlayback
{
    private readonly BiliAccount account;
    private readonly int generation;
    private Uri[] routes;
    private int index;
    private long fetched = Environment.TickCount64;
    internal BiliView.Room Room { get; }

    internal BiliPlayback(BiliAccount account,int generation,BiliView.Room room,Uri[] routes)
    {
        this.account = account;
        this.generation = generation;
        Room = room;
        this.routes = routes;
    }

    internal static async Task<BiliPlayback> ResolveAsync(BiliView.Room previous,BiliAccount account,CancellationToken ct)
    {
        var generation = account.SessionGeneration;
        var info = await BiliLiveApi.RoomAsync(previous.Id,account,ct);
        ct.ThrowIfCancellationRequested();
        if (account.SessionGeneration != generation) throw new OperationCanceledException();
        var room = info with
        {
            Streamer = info.Streamer.Length > 0 ? info.Streamer : previous.Streamer,
            Avatar = info.Avatar.Length > 0 ? info.Avatar : previous.Avatar,
            Cover = info.Cover.Length > 0 ? info.Cover : previous.Cover
        };
        var routes = room.Live ? await BiliLiveApi.RoutesAsync(room.Id,account,ct) : [];
        ct.ThrowIfCancellationRequested();
        if (account.SessionGeneration != generation) throw new OperationCanceledException();
        return new BiliPlayback(account,generation,room,routes);
    }

    internal static async Task<StreamSource?> TryStageAsync(Broadcast stage,BiliAccount account,CancellationToken ct)
    {
        if (!stage.IsShow || !stage.IsLive || stage.Scheduled) return null;
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        int version=account.SessionGeneration;
        try
        {
            long id=await BiliView.FindStage(stage,timeout.Token,waitForStart:false);
            if (id==0 || version!=account.SessionGeneration) return null;
            var urls=await BiliLiveApi.RoutesAsync(id,account,timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            if (version!=account.SessionGeneration || urls.Length==0) return null;
            var room=new BiliView.Room(id,stage.FullTitle,Images.Normalize(stage.Cover),"",true);
            var playback=new BiliPlayback(account,version,room,urls);
            return new StreamSource(stage.FullTitle,urls[0],true,new Uri(room.Link),room.Cover)
            {
                BroadcastKey=stage.RecordingKey,BiliRoom=id,RenewAddress=playback.RenewAsync,
                CanReopen=()=>version==account.SessionGeneration
            };
        }
        catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    internal void Play()
    {
        if (!Room.Live || routes.Length == 0 || account.SessionGeneration != generation) return;
        MediaHub.Play(Room.Title,routes[0].AbsoluteUri,Room.Cover,Room.Link,live:true,renew:RenewAsync,
            canReopen:() => account.SessionGeneration == generation,biliRoom:Room.Id);
    }

    internal async Task<Uri?> RenewAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (generation != account.SessionGeneration) return null;
        long age = Environment.TickCount64 - fetched;
        if (age < 120_000 && index + 1 < routes.Length) return routes[++index];
        if (age < 3000) return null;
        var next = await BiliLiveApi.RoutesAsync(Room.Id,account,ct);
        ct.ThrowIfCancellationRequested();
        if (generation != account.SessionGeneration) return null;
        index = next.Length > 1 && next[0] == routes[index] ? 1 : 0;
        routes = next;
        fetched = Environment.TickCount64;
        return routes[index];
    }
}
