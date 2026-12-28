using System.Text.Json;
using Avalonia.VisualTree;

namespace Desktop48.Social;

internal static class UnreadChecks
{
    internal static void Run(Action<bool,string> check)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        CheckRouting(check);
        var first = RoomService.PreviewKeys(JsonElement.Parse("""
            {"lastMsgList":[{"serverId":9007199254740993,"channelId":"123","msgContent":"first","starName":"星"},
            {"serverId":9007199254740993,"channelId":"456","msgContent":"other","starName":"月"}]}
            """));
        var next = RoomService.PreviewKeys(JsonElement.Parse("""
            {"lastMsgList":[{"serverId":9007199254740993,"channelId":"123","msgContent":"second","starName":"星"},
            {"serverId":9007199254740993,"channelId":"456","msgContent":"other","starName":"月"}]}
            """));
        check(first.Count==2 && first["123"]!=next["123"] && first["456"]==next["456"],
            "Four-field server previews without times or unread counts independently detect changes on shared servers");
        var rows = RoomService.ParseHistory(JsonElement.Parse("""
            {"message":[{"msgTime":700,"msgIdServer":"9007199254740996","senderUserId":"888","bodys":"fixture-new"},
                {"msgTime":700,"msgIdServer":"9007199254740995","senderUserId":"121569667","bodys":"system"},
                {"msgTime":600,"msgIdServer":"9007199254740994","senderUserId":"888","bodys":"fixture-middle"},
                {"msgTime":500,"msgIdServer":"9007199254740993","senderUserId":"888","bodys":"fixture-old"}]}
            """),false,MessageScope.Member).Rows.ToArray();
        const string member = "888";
        const string account = "91234567";
        var main = new RoomChannel("221","123","main");
        var secondary = new RoomChannel("221","456","other");
        const string officialAccount = "92222222";
        var old = new RoomMark("63", main.ServerId, main.Id, true, 100, 1, 200, 2, 8);
        check(RoomReadState.Save(officialAccount, [old]), "Write a legacy official unread mark");
        var officialState = RoomReadState.Open(officialAccount);
        check(officialState.Get(main.Id) is { Count: 0, Seen: 200, Latest: 200 } &&
              officialState.Probe("63", main, true, rows, officialState.Get(main.Id)) &&
              officialState.Get(main.Id) is { Count: 0, Latest: 700 },
              "袋王 keeps its latest preview without restoring or polling a badge");
        var post = rows[^1] with { SenderId = "63", Time = 800 };
        check(officialState.Push("63", main, true, post) && officialState.Badge(main.Id) == 0 &&
              officialState.Get(main.Id)?.Latest == 800 &&
              officialState.Push("64", secondary, true, post with { SenderId = "64" }) &&
              officialState.Badge(secondary.Id) == 1, "Only 袋王 suppresses push badges");
        var officialPeer = new Peer("123", "63", "袋王", "", "", 800, 4);
        check(!officialPeer.HasUnread && SocialUnread.ConversationCount(officialPeer, 0) == 0,
              "Official conversation rows and totals follow the same policy");
        var state = new RoomReadState();
        check(RoomsView.CanMarkRead(true,true,true,true) && !RoomsView.CanMarkRead(false,true,true,true) &&
              !RoomsView.CanMarkRead(true,false,true,true) && !RoomsView.CanMarkRead(true,true,false,true) &&
              !RoomsView.CanMarkRead(true,true,true,false),
            "Tray, background, historical and empty views cannot mark new room messages as seen");
        var empty = new RoomReadState();
        check(empty.Probe(member,main,true,[],null) &&
              empty.Probe(member,main,true,rows[..1],empty.Get(main.Id)) && empty.Badge(main.Id)==1,
            "The first post after visiting an empty room is unread while away");
        check(rows.Length==3 && rows[^1].Body=="fixture-new" && rows[0].ServerMessageId==9007199254740993UL &&
              state.Probe(member,main,true,rows[..1],null) && state.Badge(main.Id)==0,
            "The newest owner page filters official messages, preserves server IDs and starts at a read baseline");
        var baseline = state.Get(main.Id);
        check(state.Probe(member,main,true,rows,baseline) && state.Badge(main.Id)==2 &&
              !state.Push(member,main,true,rows[^1]) && state.Push(member,secondary,false,rows[^1]) &&
              !state.Push(member,secondary,false,rows[^1] with { SenderId="111", Time=800 }),
            "Two owner messages produce two unread items, duplicate pushes and unrelated senders cannot inflate counts");
        var beforeRead=state.Get(main.Id);
        var allFans=new RoomReadState();
        allFans.Seen(member,main,true,rows[0]);
        allFans.Probe(member,main,true,rows,allFans.Get(main.Id));
        check(!allFans.SeenBeforePage(member,main,rows[^1].Time) &&
            !allFans.SeenBeforePage(member,secondary,rows[^1].Time+1) &&
            !allFans.SeenBeforePage("111",main,rows[^1].Time+1) &&
            allFans.SeenBeforePage(member,main,rows[^1].Time+1) &&
            allFans.Badge(main.Id)==0 && allFans.Get(main.Id)?.SeenId==rows[^1].ServerMessageId &&
            !allFans.Probe(member,main,true,rows,allFans.Get(main.Id)),
            "An all-fan page newer than the owner advances only the known owner ID in this channel");
        check(!state.Seen(member,main,true,rows[1]) && state.Seen(member,main,true,rows[^1]) &&
              state.Badge(main.Id)==0 && state.Badge(secondary.Id)==1 &&
              !state.Probe(member,main,true,rows,beforeRead) && state.Badge(main.Id)==0,
            "Only a visible current endpoint can clear its channel and a late HTTP result cannot revive a read item");
        bool saved = RoomReadState.Save(account,state.Entries.ToArray());
        var restored = RoomReadState.Open(account);
        check(saved && restored.Badge(secondary.Id)==1 && restored.Get(main.Id)?.SeenId==rows[^1].ServerMessageId &&
              !restored.Probe(member,main,true,rows,restored.Get(main.Id)) && restored.Badge(main.Id)==0 &&
              !RoomReadState.Open("900001").Entries.Any() && !RoomReadState.Open("").Entries.Any(),
            "Unread counts and read positions survive restart in only the originating account");
        var equalTime = rows[^1] with { Id="next", ServerMessageId=9007199254740997UL };
        check(restored.Probe(member,main,true,[rows[^1],equalTime],restored.Get(main.Id)) && restored.Badge(main.Id)==1 &&
              restored.Clear() && restored.Entries.All(m=>m.Count==0 && m.Latest==m.Seen),
            "Server ID disambiguates equal timestamps after restart and mark-all advances every channel");
        var page = Enumerable.Range(1,50).Select(i=>equalTime with { Time=700+i, ServerMessageId=(ulong)(9100000000000000+i) }).ToArray();
        var room = new Peer(member,member,"","","",Unread:50) { IsRoom=true };
        check(restored.Probe(member,main,true,page,restored.Get(main.Id)) && restored.Badge(main.Id)==50 &&
              room.Badge=="50+" && (room with { IsRoom=false,Unread=100 }).Badge=="99+" &&
              restored.Reconcile(member,new RoomChannel("221","789","new")) && restored.Get(main.Id)==null &&
              restored.Badge(secondary.Id)==0 && restored.Prune([]),
            "One page caps room unread at 50+, direct counts stay independent and a changed room drops its stale mark");

        var live = Broadcast.Parse(JsonElement.Parse("""{"liveId":"101","userInfo":{"userId":"567"}}"""),false,false);
        check(RoomLiveState.Hosts([live,live,live with { HostId="1",IsLive=false },
            live with { HostId="2",IsShow=true },live with { HostId="3",Scheduled=true }]).SetEquals(["567"]),
            "Live avatar effects target only actually broadcasting members, excluding replays, shows and scheduled streams");
        var restarted = live with { Id = "9007199254740993", Time = live.Time + 1 };
        RoomLiveState.Remember([restarted,live,live with { Id="102", IsLive=false }]);
        check(RoomLiveState.FindByHost("567") == restarted && RoomLiveState.FindById("101") == live &&
              RoomLiveState.FindById("9007199254740993") == restarted && RoomLiveState.FindById("102") == null,
            "Room header follows the latest session, while a shared live ID only resolves its own exact broadcast");
        RoomLiveState.Remember([]);
        check(RoomLiveState.FindById("101") == null && RoomLiveState.FindByHost("567") == null,
            "An empty live list immediately drops ended sessions and host lookups");
    }

    private static void CheckRouting(Action<bool,string> check)
    {
        var current = RoomService.ParseRoute(JsonElement.Parse("""{"serverId":901,"channelId":"122"}"""));
        var missing = RoomService.ParseRoute(JsonElement.Parse("""{"serverId":0,"channelId":"0"}"""));
        bool Incomplete(string json)
        {
            try { _=RoomService.ParseRoute(JsonElement.Parse(json)); return false; }
            catch (InvalidOperationException) { return true; }
        }
        check(current is { ServerId:"901",Id:"122" } && missing==null && Incomplete("{}") &&
              Incomplete("""{"serverId":0}""") && Incomplete("""{"serverId":"901","channelId":0}"""),
            "Only a jump explicitly returning two empty IDs suspends a route, incomplete replies retain the previous route");

        var routes = new Dictionary<string,RoomChannel> { ["10"]=new("900","120",""), ["11"]=current! };
        RoomMark[] marks = [new("10","900","120",true,100,1,101,2,1), new("10","900","121",false,110,3,111,4,1)];
        HashSet<string> watched = ["10","11"], suspended = [];
        if (missing==null) suspended.Add("10");
        var active = SocialUnread.ProbeChannels(routes,marks,watched,suspended);
        suspended.Remove("10");
        var restored = SocialUnread.ProbeChannels(routes,marks,watched,suspended);
        check(active.Length==1 && active[0].Member=="11" && restored.Length==3 &&
              restored.Count(x=>x.Member=="10")==2 && marks[0].Seen==100 && marks[1].Count==1 && watched.Count==2,
            "An unavailable room skips both cached channels without dropping another member, read marks or the route on recovery");

        var channels = Enumerable.Range(1,201).Select(i=>new RoomChannel(i.ToString(),i.ToString(),"")).ToArray();
        var sizes = new List<int>();
        Task<JsonElement> Fetch(string[] batch,CancellationToken ct)
        {
            sizes.Add(batch.Length);
            if (batch[0]=="101") return Task.FromException<JsonElement>(new IOException("fixture batch unavailable"));
            var items = batch.Select(id=>"{\"channelId\":\""+id+"\",\"msgContent\":\"fixture\"}");
            return Task.FromResult(JsonElement.Parse("{\"lastMsgList\":["+string.Join(',',items)+"]}"));
        }
        var (keys,failed) = RoomService.PreviewKeysAsync(channels,default,Fetch).GetAwaiter().GetResult();
        check(sizes is [100,100,1] && keys.Count==101 && keys.ContainsKey("1") && keys.ContainsKey("100") &&
              keys.ContainsKey("201") && !keys.ContainsKey("101"),
            "Of 201 preview servers, a failed middle batch preserves all 100 earlier results and still requests the final server");
        check(failed.SetEquals(channels[100..200].Select(c=>c.ServerId)),
            "Only servers in the failed batch qualify for early per-channel checks");

        bool Propagates(Exception problem)
        {
            int attempts = 0;
            try
            {
                RoomService.PreviewKeysAsync(channels,default,(_,_) =>
                {
                    attempts++;
                    return Task.FromException<JsonElement>(problem);
                }).GetAwaiter().GetResult();
                return false;
            }
            catch (Exception actual) { return ReferenceEquals(actual,problem) && attempts==1; }
        }
        check(Propagates(new OperationCanceledException()) &&
              new[] {401003,401004,401005,429}.All(status=>Propagates(new PocketException("fixture",status))),
            "Cancellation, login expiry and rate limiting stop subsequent preview batches and propagate to the monitor");
    }
}

public partial class RoomsView
{
    private void CheckLiveRows(Action<bool,string> check,Action layout)
    {
        var visible = People.GetVisualDescendants().OfType<RoomLiveIndicator>()
            .Where(x=>!x.Mic && x.IsEffectivelyVisible).ToArray();
        check(visible.Length>0 && visible.All(x=>x.DataContext is RoomEntry {IsLive:true} && x.Children.Count==3 && !x.Running) &&
              displayed.Any(r=>r.IsLive && r.Peer.HasUnread),
            "Live rings coexist with unread markers and the reduced-motion fixture uses no animation loop");
        if (visible.FirstOrDefault()?.DataContext is not RoomEntry row) return;
        var before = visible[0].Bounds;
        bool resumed=true;
        for (int i=0;i<4;i++)
        {
            visible[0].ApplyMotion(true);
            resumed &= visible[0].Running && visible[0].Bounds==before;
            visible[0].ApplyMotion(false);
            resumed &= !visible[0].Running;
        }
        check(resumed,"Live ring restarts after four stop/resume cycles without changing portrait bounds");
        row.SetLive(false);
        layout();
        check(!visible[0].IsVisible && !visible[0].Running && displayed.Contains(row),
            "Going offline hides the live treatment without recycling the member row");
        row.SetLive(true);
        layout();
        check(visible[0].Bounds == before && visible[0].RenderTransform == null &&
              visible[0].Children[0].Opacity == 0 && visible[0].Children[1].Opacity == 1,
            "Restoring a live row keeps the original geometry, with a static rim and hidden pulse under reduced motion");
        if (active != null)
        {
            string selected = active.UserId;
            bool wasLive = liveMembers.Contains(selected);
            bool initial = WatchRoomLive.IsVisible;
            if (wasLive) liveMembers.Remove(selected);
            else liveMembers.Add(selected);
            UpdateLiveHeader();
            bool changed = WatchRoomLive.IsVisible;
            if (wasLive) liveMembers.Add(selected);
            else liveMembers.Remove(selected);
            UpdateLiveHeader();
            layout();
            check(initial == wasLive && changed != initial && WatchRoomLive.IsVisible == initial,
                "A watched room gains and loses its live entry as the feed changes without reselecting the member");
        }
    }
}
