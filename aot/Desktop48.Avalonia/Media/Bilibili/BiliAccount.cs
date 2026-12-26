using System.Net;
using System.Text.Json;
using QRCoder;

namespace Desktop48.Media;

// Keep identity checks, following and room authorization separate from media traffic.
internal sealed class BiliAccount
{
    private const string Passport = "https://passport.bilibili.com/x/passport-login/web/qrcode/";
    private const string Follows = "https://api.live.bilibili.com/xlive/web-ucenter/user/following";
    private static readonly HttpClient Client = Pocket.NewClient(12, 2);
    private const string Navigation = "https://api.bilibili.com/x/web-interface/nav";
    private readonly BiliSession session = new();
    private readonly HttpClient? fixture;
    internal bool SignedIn => session.Header.Length > 0;
    internal int SessionGeneration => generation;
    internal BiliAccount() { }
    internal BiliAccount(HttpClient offlineClient)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        fixture = offlineClient;
    }
    private sealed class LoginRequired : Exception { }
    private int generation;
    private DateTime fetched, limitedUntil;
    internal sealed class Expired() : IOException(Appearance.English
        ? "Your Bilibili session expired. Scan a new code to sign in." : "B 站登录已过期，请重新扫码登录。") { }
    private sealed class Limited() : IOException(Ui.L("B 站暂时限制了访问，请稍后再试。")) { }
    private BiliView.Room[]? cached;
    private static bool PlaybackApi(HttpRequestMessage request) =>
        request.Method == HttpMethod.Get &&
        request.RequestUri is { IsAbsoluteUri:true, Scheme:"https", IsDefaultPort:true,
            Host:"api.live.bilibili.com", UserInfo:"", Fragment:"" } uri &&
        uri.AbsolutePath is "/room/v1/Room/get_info" or "/xlive/web-room/v2/index/getRoomPlayInfo";

    internal void AttachPlaybackSession(HttpRequestMessage request)
    {
        if (!SignedIn || !PlaybackApi(request) || request.Headers.Contains("Cookie")) return;
        request.Headers.Add("Cookie",session.Header);
    }

    // Called only for a successful API envelope. Parallel room lookups can
    // finish out of order, even without the user changing accounts.
    internal void ObservePlaybackSession(HttpRequestMessage request,HttpResponseMessage response,int version)
    {
        if (version != generation || !SignedIn || !PlaybackApi(request) || !response.IsSuccessStatusCode ||
            response.RequestMessage != request || !request.Headers.TryGetValues("Cookie",out var sent) ||
            !sent.SequenceEqual([session.Header])) return;
        var previous = session.Header;
        var next = response.Headers.TryGetValues("Set-Cookie",out var headers)
            ? BiliSession.Received(request.RequestUri!,headers,previous) : "";
        session.Update(previous,next);
    }

    internal void SignOut()
    {
        session.Clear();
        Reset();
    }

    private void Reset()
    {
        generation++;
        cached = null;
        fetched = limitedUntil = default;
    }

    internal void Accept(string value,bool remember)
    {
        session.Set(value,remember);
        Reset();
    }

    private static async Task<(JsonElement Data, string Cookies)> Read(Uri uri, CancellationToken ct, string? session = null, HttpClient? fixture = null)
    {
        if (StartupProbe.Active != (fixture != null)) throw new InvalidOperationException();
        using var request = new HttpRequestMessage(HttpMethod.Get,uri);
        request.Headers.Accept.ParseAdd("application/json, text/plain, */*");
        request.Headers.Referrer = new Uri("https://live.bilibili.com/");
        request.Headers.UserAgent.ParseAdd(StreamSource.Agent);
        if (session != null)
        {
            if (uri.GetLeftPart(UriPartial.Path) is not (Follows or Navigation)) throw new InvalidOperationException(Ui.L("关注列表地址不正确。"));
            request.Headers.Add("Cookie", session);
        }
        using var response = await (fixture ?? Client).SendAsync(request,ct);
        if ((int)response.StatusCode is 412 or 429) throw new Limited();
        if (!response.IsSuccessStatusCode) throw new IOException(Appearance.English
            ? $"Bilibili returned HTTP {(int)response.StatusCode}. Try again later."
            : $"B 站返回 HTTP {(int)response.StatusCode}，请稍后重试。");
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(ct));
        var root = doc.RootElement;
        switch (root.Str("code"))
        {
            case "0": break;
            case "-101" when session != null: throw new LoginRequired();
            case "-352" or "-412": throw new Limited();
            default: throw new IOException(Ui.L("B 站接口暂不可用，请稍后重试。"));
        }
        var data = root.At("data");
        if (data.ValueKind != JsonValueKind.Object) throw new IOException(Ui.L("B 站未返回有效数据。"));
        string authenticated = "";
        if ((session != null || uri.AbsolutePath.EndsWith("/poll", StringComparison.Ordinal) && data.Str("code") == "0") &&
            response.Headers.TryGetValues("Set-Cookie",out var headers))
            authenticated = BiliSession.Received(uri,headers,session ?? "");
        return (data.Clone(), authenticated);
    }

    internal static string SelectCookies(IEnumerable<Cookie> jar) => BiliSession.Select(jar);

    internal static async Task<(byte[] Png, string Key)> Begin(CancellationToken ct)
    {
        var (data,_) = await Read(new Uri(Passport+"generate"),ct);
        ct.ThrowIfCancellationRequested();
        return ParseQr(data);
    }

    internal static (byte[] Png, string Key) ParseQr(JsonElement data)
    {
        string key = data.Str("qrcode_key"), url = data.Str("url");
        if (key.Length is 0 or > 256 || key.Any(char.IsWhiteSpace) || key.Any(char.IsControl) || !AllowedQr(url))
            throw new IOException(Ui.L("B 站未签发有效的登录二维码。"));
        return (RenderQr(url), key);
    }

    // Passport issues the code, but its mobile scan page is served by account.bilibili.com.
    // Keep the original URL intact when encoding it, and accept only exact official origins.
    internal static bool AllowedQr(string url) => url.Length <= 2048 && !url.Any(char.IsControl) &&
        Uri.TryCreate(url,UriKind.Absolute,out var uri) && uri.Scheme == "https" &&
        uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
        uri.Host is "account.bilibili.com" or "passport.bilibili.com" or "www.bilibili.com";

    internal static byte[] RenderQr(string url)
    {
        using var qr = QRCodeGenerator.GenerateQrCode(url,QRCodeGenerator.ECCLevel.M);
        using var bitmap = new PngByteQRCode(qr);
        return bitmap.GetGraphic(5);
    }

    internal static async Task<string> Poll(string key, Action<string> status, CancellationToken ct)
    {
        for (int i=0; i<60; i++)
        {
            await Task.Delay(2000,ct);
            var (data,auth) = await Read(new Uri(Passport+"poll?qrcode_key="+Uri.EscapeDataString(key)),ct);
            ct.ThrowIfCancellationRequested();
            switch (data.Str("code"))
            {
                case "0" when auth != "": return auth;
                case "86090": status(Ui.L("已扫码，请在哔哩哔哩 App 确认登录")); break;
                case "86101": break;
                case "86038": throw new IOException(Ui.L("二维码已过期，请重新获取。"));
                default: throw new IOException(Ui.L("未获得 B 站授权，请重新扫码。"));
            }
        }
        throw new IOException(Ui.L("扫码超时，请重新获取二维码。"));
    }

    internal static BiliView.Room[] ParsePage(JsonElement data)
    {
        var items = data.At("rooms").ValueKind == JsonValueKind.Array ? data.At("rooms") : data.At("list");
        if (items.ValueKind != JsonValueKind.Array) throw new IOException(Ui.L("关注列表格式不正确。"));
        List<BiliView.Room> list = [];
        foreach (var item in items.Items())
        {
            if (item.Num("live_status") != 1 || !BiliView.RoomNumber(item.Str("room_id","roomid"), out var id)) continue;
            list.Add(BiliView.Describe(item,id,1));
        }
        return list.DistinctBy(x => x.Id).ToArray();
    }

    internal async Task<BiliView.Room[]> Followed(bool force,CancellationToken ct)
    {
        if (!SignedIn) throw new InvalidOperationException(Ui.L("请先扫码登录 B 站。"));
        if (cached != null && (DateTime.UtcNow-fetched).TotalSeconds < (force ? 15 : 60)) return cached;
        if (DateTime.UtcNow < limitedUntil) throw new Limited();
        int current = generation;
        try { return await LoadFollowed(ct); }
        catch (Limited) when (current == generation) { limitedUntil = DateTime.UtcNow.AddSeconds(60); throw; }
    }

    private async Task<JsonElement> ReadPage(Uri uri,CancellationToken ct)
    {
        int current = generation;
        var header = session.Header;
        void CheckCurrent()
        {
            ct.ThrowIfCancellationRequested();
            if (current != generation || session.Header != header) throw new OperationCanceledException();
        }

        try
        {
            var (data,next) = await Read(uri,ct,header,fixture);
            CheckCurrent();
            session.Update(header,next);
            return data;
        }
        catch (LoginRequired)
        {
            CheckCurrent();
            // The live service may reject one request while the main Bilibili
            // account is still valid. Only a confirmed sign-out clears storage.
            try
            {
                var (nav,next) = await Read(new Uri(Navigation),ct,header,fixture);
                CheckCurrent();
                if (nav.At("isLogin").ValueKind != JsonValueKind.False)
                {
                    if (nav.At("isLogin").ValueKind == JsonValueKind.True) session.Update(header,next);
                    throw new IOException(Ui.L("关注列表加载失败，请稍后刷新。"));
                }
            }
            catch (LoginRequired) { CheckCurrent(); }
            session.Clear(confirmedExpired:true);
            Reset();
            throw new Expired();
        }
    }

    private async Task<BiliView.Room[]> LoadFollowed(CancellationToken ct)
    {
        var current = generation;
        Dictionary<long,BiliView.Room> result = [];
        for (int i=1; i<=20; i++)
        {
            ct.ThrowIfCancellationRequested();
            var data = await ReadPage(new Uri($"{Follows}?page={i}&page_size=10&ignoreRecord=1&hit_ab=true"),ct);
            ct.ThrowIfCancellationRequested();
            if (current != generation) throw new OperationCanceledException();
            foreach (var item in ParsePage(data)) result.TryAdd(item.Id,item);
            var elements = data.At("rooms").ValueKind == JsonValueKind.Array ? data.At("rooms") : data.At("list");
            if (elements.GetArrayLength() == 0) break;
            if (long.TryParse(data.Str("totalPage","total_page"),out var pages) && pages > 0 ? i >= pages : elements.GetArrayLength() < 10) break;
            if (long.TryParse(data.Str("live_count","liveCount"),out var count) && (count > 0 || result.Count == 0) && result.Count >= count) break;
        }
        fetched = DateTime.UtcNow;
        return cached = result.Values.ToArray();
    }
}
