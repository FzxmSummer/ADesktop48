using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Desktop48.Media;

// Synthetic, in-memory state only. The offline probe never opens a browser,
// initializes a media decoder, submits credentials or updates user favorites.
public partial class BiliView
{
    private bool sampleSignedIn;
    private bool sampleInvalidQr;
    private string sampleAction = "";

    // No login token, no authentication endpoint. Exercise the same origin validation
    // and QR encoding as the real generator response before the image is displayed.
    private (byte[] Png, string Key) SampleQr() => BiliAccount.ParseQr(JsonElement.Parse(sampleInvalidQr
        ? """{"url":"https://account.bilibili.com.invalid/preview","qrcode_key":"offline"}"""
        : """{"url":"https://account.bilibili.com/desktop48-offline-preview","qrcode_key":"offline"}"""));

    private static Room SampleRoom(long id)
    {
        string name = Groups.GetValueOrDefault(id, "Bilibili");
        bool rerun = id == 391199;
        bool live = id is 63727 or 383045;
        string title = id switch
        {
            63727 => "SNH48 · 星光剧场特别公演", 383045 => "BEJ48 · 夏日剧场",
            391199 => "GNZ48 · 公演精选轮播", 6015846 => "CKG48 · 剧场公演",
            27848865 => "CGT48 · 周末特别场", _ => RoomLabel(id)
        };
        return new(id, title, "", Ui.L(live ? "直播中" : rerun ? "轮播中" : "未开播"),
            live, name, Online: id == 63727 ? 12340 : live ? 3822 : 0, Rerun: rerun);
    }

    private static Room[] SampleFollows() => Enumerable.Range(1, 27).Select(i =>
        new Room(900000+i, $"星光剧场 · 第 {i} 场", "", Ui.L("直播中"), true,
            $"剧场 {i}", Area: Appearance.English ? "Stage" : "舞台", Online: i*2435)).ToArray();

    // --check-bili-rooms reads only public room metadata and route manifests.
    // It never instantiates an account, opens a media URL or records a signed URL.
    internal static int CheckPublicRooms()
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),$"Desktop48-bili-{Environment.ProcessId}")).FullName;
        StartupProbe.Testing(dir);
        using var log = new StreamWriter(Path.Combine(dir,"bili.txt")) { AutoFlush = true };
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            foreach (var id in Groups.Keys)
            {
                var room = BiliLiveApi.RoomAsync(id,null,limit.Token).GetAwaiter().GetResult();
                if (!room.Live)
                {
                    log.WriteLine($"PASS {id} canonical={room.Id} state={(room.Rerun ? "rerun" : "offline")} no routes requested");
                    continue;
                }
                var routes = BiliLiveApi.RoutesAsync(room.Id,null,limit.Token).GetAwaiter().GetResult();
                var protocols = string.Join(",",routes.Select(uri=>Path.GetExtension(uri.AbsolutePath)));
                log.WriteLine($"PASS {id} canonical={room.Id} state=live routes={routes.Length} hosts={routes.Select(u=>u.Host).Distinct().Count()} formats={protocols}");
            }
            log.WriteLine("PASS public metadata only, no account or media requests");
            return 0;
        }
        catch (Exception ex)
        {
            log.WriteLine("FAIL "+ex.GetType().Name+(ex is BiliLiveApi.Problem ? " "+ex.Message : ""));
            return 2;
        }
    }

    internal static void CheckOffline(BiliView view, Action<bool,string> check, Action layout, Action<string> save)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        BiliSessionChecks.Run(check);
        var show=Broadcast.Parse(JsonElement.Parse("""
            {"liveId":"5","status":2,"title":"《星光剧场》","teamList":[{"groupId":10,"teamName":"TEAM SII"}]}
            """),true,false);
        var live=SampleRoom(63727);
        check(show.ShowGroup==10 && PickStage(show,[(63727,live with { Id=123 })])==123 &&
            PickStage(show,[(63727,live with { Title="《夏日剧场》" })])==0 &&
            PickStage(show,[(383045,live)])==0, "Stage matches canonical live room and rejects another stage or group");
        check(PickStage(show,[(63727,live with { Live=false })])==0 &&
            PickStage(show,[(63727,live with { Rerun=true })])==0 &&
            PickStage(show with { IsLive=false },[(63727,live)])==0 &&
            PickStage(show with { Title="剧场公演" },[(63727,live)])==0,
            "No Bilibili chat from offline rooms, reruns, archived shows or generic terms");
        check(PickStage(show with { ShowGroup=0, Group="" },[(63727,live),(383045,live with { Id=383045 })])==0 &&
            PickStage(show with { Title="拾忆：TEAM G·第四十一场" },[(63727,live with { Title="《拾忆》" })])==63727,
            "Stage matching rejects ties and accepts distinctive short names");
        var shortName=show with { ShowGroup=0,Group="TEAM K",Title="《域》" };
        var stage=live with { Id=6015846,Title="CKG48《域》" };
        check(PickStage(shortName,[(6015846,stage)])==6015846 &&
            PickStage(shortName,[(6015846,stage with { Title="CKG48《新领域》" })])==0 &&
            PickStage(shortName,[(63727,live with { Title="《域》" })])==0,
            "One-character names require an exact stage and the right team");
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            layout();
        }
        RoomTile[] Tiles() => view.Cards.Children.OfType<RoomTile>().ToArray();
        static Button Child(RoomTile tile, string name) => tile.Children.OfType<Button>().Single(b => b.Name == name);
        check(TryRoomId("https://live.bilibili.com/blanc/63727?from=test", out var n) && n == 63727 &&
            TryRoomId("383045", out n) && n == 383045 && !TryRoomId("0",out _) &&
            !TryRoomId("https://invalid.example@live.bilibili.com/123",out _) &&
            !TryRoomId("https://live.bilibili.com.invalid/123",out _) &&
            !TryRoomId("https://live.bilibili.com:8443/123",out _), "Bilibili validates pasted room IDs and URLs");
        var parsed = BiliAccount.ParsePage(JsonElement.Parse("""
            {"list":[{"roomid":9,"live_status":1,"uname":"甲","face":"//i.example.invalid/p","area_name_v2":"舞台","text_small":"2.4万"},
            {"roomid":10,"live_status":2},{"roomid":9,"live_status":1}]}
            """));
        check(parsed is [{Id:9,Title:"甲",Avatar:"https://i.example.invalid/p",Online:24000,Area:"舞台"}],
            "Bilibili follows include host, avatar fallback, area and localized audience");
        static string? Stream(string host, string protocol, string format, int live = 1) =>
            BiliLiveApi.Routes(JsonElement.Parse($$$$$"""
            {"live_status":{{{{{live}}}}},"playurl_info":{"playurl":{"stream":[
            {"protocol_name":"{{{{{protocol}}}}}","format":[{"format_name":"{{{{{format}}}}}","codec":[
            {"codec_name":"avc","base_url":"/demo","url_info":[{"host":"{{{{{host}}}}}"}]}]}]}]}}}
            """)).FirstOrDefault()?.AbsoluteUri;
        check(Stream("https://edge.bilivideo.com","http_stream","flv") == "https://edge.bilivideo.com/demo" &&
            Stream("https://edge.bilivideo.com","http_hls","ts") != null &&
            Stream("https://edge.bilivideo.com.invalid","http_stream","flv") == null &&
            Stream("https://edge.bilivideo.com","http_stream","flv",2) == null &&
            Stream("http://edge.bilivideo.com","http_stream","flv") == null, "Only public HTTPS Bilibili live FLV/TS candidates are accepted");
        var canonical = BiliLiveApi.ParseRoom(JsonElement.Parse("""{"room_id":"987654","short_id":17,"live_status":1,"title":"Fixture"}"""));
        check(canonical.Live && canonical.Link=="https://live.bilibili.com/987654", "Room lookup uses the canonical Bilibili ID for playback and referer");
        bool invalid = false;
        try { BiliLiveApi.ParseRoom(JsonElement.Parse("""{"room_id":987654}""")); }
        catch (BiliLiveApi.Problem) { invalid = true; }
        check(invalid,"An absent live_status is not reported as an offline room");
        var routes = BiliLiveApi.Routes(JsonElement.Parse("""
            {"live_status":1,"playurl_info":{"playurl":{"stream":[
                {"protocol_name":"http_stream","format":[{"format_name":"flv","codec":[
                    {"codec_name":"avc","base_url":"/file.flv?","url_info":[{"host":"https://a.bilivideo.com","extra":"k=1%2F2"}]}]}]},
                {"protocol_name":"http_hls","format":[{"format_name":"ts","codec":[
                    {"codec_name":"avc","base_url":"/list.m3u8?x=1","url_info":[
                        {"host":"https://b.bilivideo.com","extra":"&k=1%2F2"},
                        {"host":"https://b.bilivideo.com","extra":"&k=1%2F2"},
                        {"host":"https://c.bilivideo.com","extra":"k=3"},
                        {"host":"https://b.bilivideo.com.invalid","extra":"k=3"}]}]}]}
            ]}}}
            """));
        check(routes.Select(u=>u.AbsoluteUri).SequenceEqual(new[]{"https://b.bilivideo.com/list.m3u8?x=1&k=1%2F2",
            "https://a.bilivideo.com/file.flv?k=1%2F2","https://c.bilivideo.com/list.m3u8?x=1&k=3"}),
            "Bilibili preserves signed fields, alternates HLS/FLV and rejects duplicate or untrusted hosts");
        var playback = new BiliPlayback(view.account,view.account.SessionGeneration,canonical,routes);
        check(routes.Length==3 && playback.RenewAsync(default).GetAwaiter().GetResult()==routes[1] &&
            playback.RenewAsync(default).GetAwaiter().GetResult()==routes[2],
            "A failed Bilibili route switches protocol and CDN without another API request");
        var replaced = new BiliPlayback(view.account,view.account.SessionGeneration-1,canonical,routes);
        check(replaced.RenewAsync(default).GetAwaiter().GetResult()==null,"An obsolete Bilibili session cannot reuse previous playback routes");
        layout();
        var tiles = Tiles();
        check(tiles.Length == 5 && tiles.All(t => t.Bounds.Width > 165 && t.Bounds.Height > 135) &&
            view.Input.Bounds.Width > 170 && view.Session.Bounds.Width > 60, "Five Bilibili group rooms and usable minimum-width toolbar");
        check(double.IsNaN(view.RoomEntry.Width) &&
            Math.Abs(1960 - ActionsWidth(1960, 5) - 3 * 1972d / 5) < 1 &&
            Math.Abs(1960 - ActionsWidth(1960, 7) - 4 * 1972d / 7) < 1,
            "Bilibili entry stretches at minimum width and aligns with the card grid on wide screens");
        int unit = AppState.Settings.Compact ? 224 : 258;
        check(RoomColumns(5 * unit - 13, 5) == 4 && RoomColumns(5 * unit - 12, 5) == 5 &&
            RoomColumns(8 * unit - 13, PageSize) == 7 && RoomColumns(8 * unit - 12, PageSize) == 8,
            "Bilibili switches to five and eight columns only when the cards and their gutters fit");
        check(new[] { 2464, 2507, 2508, 2509, 2520 }.All(width =>
            RoomColumns(width, 5) == 5 && RoomColumns(width, PageSize) == 8 &&
            RoomColumns(width, 1) == 8 &&
            Math.Abs(width - ActionsWidth(width, 5) - 3 * (width + 12d) / 5) < 1 &&
            Math.Abs(width - ActionsWidth(width, 8) - 5 * (width + 12d) / 8) < 1),
            "At 2K five group rooms fill one row, 24 follows fill three rows and a single favorite stays compact");
        var first = tiles.First(t => t.Data.Live);
        var before = first.Bounds;
        first.Hover(true);
        save("bili-hover");
        first.Hover(false);
        Click(Child(first, "BiliWatch"));
        check(view.sampleAction == "play/" + first.Data.Id && before == first.Bounds, "Bilibili full-card play target stays fixed on hover");
        var loop = tiles.Single(t => t.Data.Rerun);
        Click(Child(loop,"BiliWatch"));
        check(view.sampleAction == "web/" + loop.Data.Id, "Reruns open the official room");
        var offline = tiles.First(t => !t.Data.Live && !t.Data.Rerun);
        Click(Child(offline,"BiliWatch"));
        check(view.sampleAction == "check/" + offline.Data.Id,"An offline card allows rechecking the current status without launching stale media");
        Click(Child(first,"BiliWeb"));
        check(view.sampleAction == "web/" + first.Data.Id, "Bilibili Web opens the selected canonical room");
        Click(Child(first,"BiliFavorite"));
        Click(view.OnlySaved);
        check(Tiles() is [var one] && one.Data.Id == first.Data.Id, "Local Bilibili favorites are independent from follows");
        Click(Child(Tiles()[0],"BiliFavorite"));
        check(view.Empty.IsVisible && Tiles().Length == 0, "Removing the last Bilibili favorite shows the empty state");
        view.Input.Text = "live.bilibili.com/383045";
        Click(view.Add);
        check(Tiles().Length == 1 && view.Saved.SequenceEqual(new long[] {383045}), "Pasted Bilibili room links add favorites");
        Click(Child(Tiles()[0],"BiliFavorite"));
        Click(view.All);
        var old = Tiles()[0];
        Click(view.Refresh);
        check(Tiles()[0] == old && view.Refresh.IsEnabled, "Unchanged Bilibili refresh reuses cards");
        check(BiliAccount.AllowedQr("https://account.bilibili.com/preview") &&
            !BiliAccount.AllowedQr("http://account.bilibili.com/preview") &&
            !BiliAccount.AllowedQr("https://account.bilibili.com:8443/preview") &&
            !BiliAccount.AllowedQr("https://invalid.example@account.bilibili.com/preview") &&
            !BiliAccount.AllowedQr("https://account.bilibili.com.invalid/preview"),
            "Bilibili QR accepts the current account host and rejects lookalikes, unsafe schemes, credentials and ports");
        view.sampleInvalidQr = true;
        Click(view.Following);
        check(view.RetryLogin.IsEffectivelyVisible && !view.QrWaiting.IsVisible && view.QrImage.Source == null &&
            !string.IsNullOrEmpty(view.LoginStatus.Text) && !view.SignedIn, "Invalid Bilibili QR leaves a visible retry action");
        view.sampleInvalidQr = false;
        Click(view.RetryLogin);
        save("bili-login");
        check(view.Login.IsVisible && view.qr is { PixelSize.Width: > 100 } && view.QrImage.Source == view.qr &&
            view.QrImage.Bounds.Width > 170 && view.QrImage.Bounds.Height > 170 &&
            !view.RetryLogin.IsVisible && !view.QrWaiting.IsVisible && !view.SignedIn,
            "Bilibili account-host QR renders at scan size after retry and still requires confirmation");
        check(view.Remember.IsChecked==true,"Bilibili sign-in defaults to encrypted storage for this Windows account");
        view.Remember.IsChecked = false;
        Click(view.CancelLogin);
        check(view.qr == null && view.Listings.IsVisible && !view.Login.IsVisible, "Closing Bilibili sign-in releases QR resources");
        Click(view.Following);
        check(view.Remember.IsChecked==false,"Bilibili session-only opt-out survives closing and reopening the login panel");
        Click(view.CancelLogin);
        view.sampleSignedIn = true;
        Click(view.Following);
        save("bili-following");
        check(Tiles().Length == PageSize && view.Pager.IsVisible && view.Later.IsEnabled, "Bilibili follows page is bounded");
        Click(view.Later);
        check(Tiles().Length == 3 && view.Earlier.IsEnabled && !view.Later.IsEnabled, "Bilibili last page is reachable");
        Click(view.Session);
        check(!view.SignedIn && view.followed.Length == 0 && Tiles().Length == 5 && !view.Pager.IsVisible,
            "Bilibili sign-out removes followed results and returns to public rooms");
    }
}
