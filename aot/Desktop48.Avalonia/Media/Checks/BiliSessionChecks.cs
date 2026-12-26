using System.Net;

namespace Desktop48.Media;

// Every message is handled in memory. The host has already selected a
// disposable profile before this runs, just as it does for the Pocket tests.
internal static class BiliSessionChecks
{
    private sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Reply(string body,string? cookie = null)
    {
        var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) };
        if (cookie != null) reply.Headers.TryAddWithoutValidation("Set-Cookie",cookie);
        return reply;
    }

    private const string LiveApi = "https://api.live.bilibili.com";
    private const string Room = "/room/v1/Room/get_info";
    private const string Play = "/xlive/web-room/v2/index/getRoomPlayInfo";
    private static string Sent(BiliAccount account,string url=LiveApi+Play)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get,url);
        account.AttachPlaybackSession(request);
        return request.Headers.TryGetValues("Cookie",out var values) ? values.Single() : "";
    }

    internal static void Run(Action<bool,string> check)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        var path = Path.Combine(AppState.DataFolder,"bili.session");
        if (File.Exists(path)) throw new InvalidOperationException("An empty Bilibili test profile is required.");
        const string original = "SESSDATA=offline%2Ctest==";
        const string rotated = "SESSDATA=rotated%2Ctest==";
        const string attributes = "; Domain=.bilibili.com; Path=/; Secure; HttpOnly";
        const string success = """{"code":0,"data":{"rooms":[]}}""";
        const string invalid = """{"code":-101}""";
        try
        {
            string login = BiliSession.Received(new Uri("https://passport.bilibili.com/x/passport-login/web/qrcode/poll"),
                [original+attributes,"unrelated=tracking"+attributes,"bili_jct=samehost; Path=/; Secure"],"");
            using var authorized = new HttpClient(new Handler(_=>Reply(success,rotated+attributes)));
            var account = new BiliAccount(authorized);
            account.Accept(login,true);
            check(login == original && Sent(new BiliAccount()) == original &&
                Sent(account,LiveApi+Room+"?room_id=123") == original &&
                Sent(account,"https://api.live.bilibili.com.invalid"+Play) == "" &&
                Sent(account,"https://edge.bilivideo.com"+Play) == "" &&
                Sent(account,"http://api.live.bilibili.com"+Play) == "" &&
                Sent(account,LiveApi+":8443"+Play) == "" && Sent(account,LiveApi+Play+"/other") == "",
                "Bilibili playback sends the remembered session only to the two official HTTPS API routes");
            Task.Run(()=>account.Followed(true,default)).GetAwaiter().GetResult();
            check(Sent(new BiliAccount())==rotated && !Directory.EnumerateFiles(AppState.DataFolder,"bili.session.*.tmp").Any(),
                "Bilibili accepts a server-issued session update and restores it on a fresh instance");
            account.Accept(login,false);
            Task.Run(()=>account.Followed(true,default)).GetAwaiter().GetResult();
            check(Sent(account)==rotated && !new BiliAccount().SignedIn && !File.Exists(path),
                "A temporary Bilibili sign-in remains memory-only after a cookie update");

            HttpRequestMessage Request(string url)
            {
                var req = new HttpRequestMessage(HttpMethod.Get,url);
                account.AttachPlaybackSession(req);
                return req;
            }
            void Receive(HttpRequestMessage sent,int version,string? cookie,HttpStatusCode status = HttpStatusCode.OK)
            {
                using var response = Reply(success,cookie == null ? null : cookie+attributes);
                response.RequestMessage = sent;
                response.StatusCode = status;
                account.ObservePlaybackSession(sent,response,version);
            }
            using var temporary = Request(LiveApi+Play);
            Receive(temporary,account.SessionGeneration,original);
            check(Sent(account)==original && !File.Exists(path),
                "A playback cookie rotation honors the memory-only login preference");

            account.Accept(login,true);
            int generation = account.SessionGeneration;
            using var room = Request(LiveApi+Room);
            using var stream = Request(LiveApi+Play);
            using var cdn = Request("https://edge.bilivideo.com"+Play);
            Receive(cdn,generation,rotated);
            Receive(room,generation,rotated,HttpStatusCode.Forbidden);
            check(Sent(account)==original && Sent(new BiliAccount())==original,
                "CDN or rejected playback replies cannot change the remembered login");
            using (File.Open(path,FileMode.Open,FileAccess.Read,FileShare.Read))
                Receive(room,generation,rotated);
            Receive(stream,generation,"SESSDATA=late");
            check(Sent(account)==rotated && Sent(new BiliAccount())==original,
                "The newest live cookie remains active after a failed write and a stale parallel response");
            using var retry = Request(LiveApi+Play);
            Receive(retry,generation,null);
            check(Sent(new BiliAccount())==rotated,
                "The next playback response retries the pending write without requiring another rotation");
            account.Accept(login,true);
            Receive(stream,generation,rotated);
            check(Sent(account)==original && Sent(new BiliAccount())==original,
                "A late response cannot update a replacement login, even with identical cookie text");

            account.Accept(login,true);
            bool Failure(string follows,string nav,bool expired)
            {
                using var mock = new HttpClient(new Handler(req=>Reply(req.RequestUri!.Host=="api.bilibili.com" ? nav : follows)));
                var user = new BiliAccount(mock);
                try { Task.Run(()=>user.Followed(true,default)).GetAwaiter().GetResult(); return false; }
                catch (IOException ex)
                {
                    return (ex is BiliAccount.Expired)==expired && user.SignedIn!=expired &&
                        new BiliAccount().SignedIn!=expired;
                }
            }
            check(Failure("""{"code":-412}""",invalid,false) &&
                Failure(invalid,"""{"code":-352}""",false) &&
                Failure(invalid,"""{"code":0,"data":{"isLogin":true}}""",false),
                "Bilibili keeps protected credentials on throttling or an isolated follow service rejection");
            check(Failure(invalid,"""{"code":0,"data":{"isLogin":false}}""",true) && !File.Exists(path),
                "Bilibili clears a stale session only after confirming expiration on the account API");

            BiliAccount late = null!;
            using var previous = new HttpClient(new Handler(_=>{
                late.SignOut();
                return Reply(success,rotated+attributes);
            }));
            late = new BiliAccount(previous);
            late.Accept(login,true);
            int before = late.SessionGeneration;
            bool cancelled = false;
            try { Task.Run(()=>late.Followed(true,default)).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { cancelled = true; }
            check(cancelled && !late.SignedIn && late.SessionGeneration!=before && !File.Exists(path),
                "A delayed Bilibili reply cannot restore a signed-out identity");

            File.WriteAllBytes(path,[1,2,3]);
            check(!new BiliAccount().SignedIn,"A damaged Bilibili session does not prevent offline startup");
        }
        finally { File.Delete(path); }
    }
}
