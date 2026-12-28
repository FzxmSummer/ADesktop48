using System.Text;
using System.Text.Json;
using Avalonia.Media;
using Desktop48.Members;

namespace Desktop48.Social;

/// <summary>Fixture-only checks. Deliberately no access to persisted sessions or the network.</summary>
internal static class SocialChecks
{
    private static void CheckRoomRows(Action<bool, string> check)
    {
        var identity = new RoomIdentity(new Member { Team = "TEAM SII", TeamColor = " #479cd7 " });
        check(identity.Team == "SII" && identity.PortraitRing.Color == Color.Parse("#479CD7") &&
              identity.Tint.Color == Color.Parse("#1F479CD7") && identity.Outline.Color == Color.Parse("#4D479CD7"),
              "Original team color on avatar, 12% badge fill and 30% badge outline");
        var alternate = new RoomIdentity(new Member { Team = "TEAM SII", TeamColor = "a23" });
        check(alternate.PortraitRing.Color == Color.Parse("#AA2233") &&
              alternate.Wash.GradientStops[0].Color == Color.Parse("#2AAA2233") &&
              alternate.Wash.GradientStops[^1].Color == Color.Parse("#07AA2233"),
              "Team colors follow the supplied RGB, including shorthand, independently of the team name");
        var unknown = new RoomIdentity(new Member { Team = "TEST", TeamColor = "bad-color" });
        var white = new RoomIdentity(new Member { Team = "TEST", TeamColor = "ffffff" });
        var black = new RoomIdentity(new Member { Team = "TEST", TeamColor = "000000" });
        check(!RoomIdentity.Default.HasTeam && unknown.PortraitRing.Color == Color.Parse("#6D5AE0") &&
              (Appearance.Dark ? black.Ink.Color.R >= 190 : white.Ink.Color.R <= 105),
              "Missing team, original app brand fallback and high contrast badge text");

        var peer = new Peer("r1", "p1", "A", "", "hello", 1, 2);
        var entry = new RoomEntry(peer, identity, true, true);
        List<string?> changed = [];
        entry.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        entry.Update(peer with { });
        entry.Update(peer with { Id = "r2", Unread = 4 });
        entry.Update(peer with { Updated = 2, Unread = 0 });
        check(changed is [nameof(RoomEntry.Peer)] && !entry.Peer.HasUnread && entry.Peer.Updated == 2,
              "Read markers and time update the existing row once without notifying unchanged previews");
        changed.Clear();
        entry.Update(entry.Peer with { Preview = "new\nmessage" });
        check(changed is [nameof(RoomEntry.Peer), nameof(RoomEntry.Preview)] && entry.Preview == "new message" &&
              entry.Pinned && ReferenceEquals(entry.Identity, identity),
              "Preview changes keep the existing team, avatar and pin state");
    }

    private static void CheckEmoji(Action<bool, string> check)
    {
        const string plain = "收到 🥰";
        const string unknown = "[图片消息] [没有这种表情] [未结束";
        check(ReferenceEquals(plain, PocketEmoji.Render(plain)) && ReferenceEquals(unknown, PocketEmoji.Render(unknown)),
            "Plain text, media labels and unknown or unfinished emoji pass through without allocating a new string");
        check(PocketEmoji.Render("A[呲牙][龇牙]\nB[爱心][NO][OK][ok][doge][unknown]") == "A😁😁\nB❤️🙅👌[ok]🐶[unknown]",
            "Pocket emoji preserve line breaks and case, with both spellings of the grinning face");

        static RoomLine Line(string json) => new(ChatMessage.Parse(JsonElement.Parse(json), false)!, null, "9000", null, true);
        var reply = Line("""
            {"msgType":"REPLY","bodys":{"replyInfo":{"replyName":"示例","replyText":"[比心]","text":"收到[呲牙]"}}}
            """);
        check(reply is { DisplayBody:"收到😁", DisplayPreview:"收到😁", DisplayQuote:"示例 · 💖" } &&
            reply.Message is { Body:"收到[呲牙]", Preview:"收到[呲牙]", Quote:"示例 · [比心]" } &&
            reply.Message.Id.Contains("收到[呲牙]"),
            "Reply display and copy use emoji while quotes, outgoing text and fallback IDs retain the raw tokens");
        var card = Line("""
            {"msgType":"FLIPCARD","bodys":{"flipCardInfo":{"question":"问题[微笑]","answer":"回答[龇牙]"}}}
            """);
        var gift = Line("""{"msgType":"GIFT_NORMAL","bodys":{"giftInfo":{"giftName":"[礼物]","giftNum":1}}}""");
        check(card is { DisplayBody:"回答😁", DisplayQuote:"问题🙂" } && gift.DisplayBody == "[礼物] × 1",
            "Question and answer display emoji without changing a generated gift caption");
        var entry = new RoomEntry(new Peer("r1", "p1", "A", "", "早安[太阳]", 1, 0), RoomIdentity.Default, false, true);
        var first = entry.Preview;
        entry.Update(entry.Peer with { Preview = "晚安\n[月亮]" });
        check(first == "早安☀️" && entry.Preview == "晚安 🌙" && entry.Peer.Preview == "晚安\n[月亮]",
            "Initial and updated sidebar previews display emoji on one line without changing the stored text");
    }

    private static void CheckQuestions(Action<bool, string> check)
    {
        static ChatMessage Direct(string json) => ChatMessage.Parse(JsonElement.Parse(json), true)!;
        static RoomLine Line(ChatMessage message) => new(message, null, "9000", null, false);
        var question = Line(Direct("""
            {"messageId":11,"timestamp":1,"messageType":"FLIPCARD_QUESTION","userId":"9000",
             "content":{"questionId":9007199254740993,"questionStatus":2,"text":"已回答","answerType":3}}
            """));
        var unrelated = Line(Direct("""
            {"messageId":12,"messageType":"FLIPCARD_ANSWER","content":{"questionId":9007199254740992,"text":"回复"}}
            """));
        RoomLine.SyncQuestionStatuses([question, unrelated]);
        check(question.HasStatus && !unrelated.HasStatus && question.Message.Flip is
            { Status:FlipStatus.Sent, QuestionId:"9007199254740993" } && question.StatusTip.Length > 0 &&
            question.StatusText == Ui.L("已提问"), "Question age, text, numeric status and adjacent answers do not imply a reply");
        var answer = Line(Direct("""
            {"messageId":13,"messageType":"FLIPCARD_ANSWER","content":{"questionId":"9007199254740993","text":"正确的回复"}}
            """));
        var changes = new List<string?>();
        question.PropertyChanged += (_, e) => changes.Add(e.PropertyName);
        RoomLine.SyncQuestionStatuses([answer, question, unrelated]);
        RoomLine.SyncQuestionStatuses([answer, question, unrelated]);
        check(question.StatusText == Ui.L("已回答") && question.Message.Flip?.Status == FlipStatus.Answered &&
            changes is [nameof(RoomLine.StatusText), nameof(RoomLine.StatusTip), nameof(RoomLine.StatusBrush)],
            "A precise question ID pairs across pages and notifies the visible row once");
        var recall = Direct("""
            {"messageId":11,"messageType":"FLIPCARD_QUESTION","content":{"questionId":"9007199254740993","isWithdrawn":true}}
            """);
        RoomLine.SyncQuestionStatuses([question, answer], [recall]);
        check(question.StatusText == Ui.L("已撤回") && Line(question.Message).StatusText == Ui.L("已撤回"),
            "A previously loaded question can receive an explicit withdrawal on refresh");
        var expired = Line(Direct("""
            {"messageType":"FLIPCARD_QUESTION","content":{"questionStatus":"EXPIRED","text":"test"}}
            """));
        var noId = Line(Direct("""
            {"messageType":"FLIPCARD_QUESTION","content":{"questionId":"0","text":"test"}}
            """));
        var noIdReply = Line(Direct("""{"messageType":"FLIPCARD_ANSWER","content":{"text":"reply"}}"""));
        RoomLine.SyncQuestionStatuses([noId, noIdReply, expired]);
        check(expired.StatusText == Ui.L("已过期") && noId.Message.Flip?.Status == FlipStatus.Sent &&
            !Line(Direct("""{"messageType":"TEXT","content":{"isAnswered":true,"text":"ordinary"}}""")).HasStatus,
            "Explicit expiry is honored while ordinary chats and missing question IDs never produce an inferred reply");
    }

    internal static void Run(Action<bool, string> check)
    {
        CheckRoomRows(check);
        var shared = ChatMessage.Parse(JsonElement.Parse("""
            {"msgType":"SHARE_LIVE","bodys":{"shareInfo":"{\"jumpPath\":\"pocket://live?uid=2&id=123456789123456789\",\"liveImg\":\"/cover.png\",\"liveType\":2}"}}
            """),false)!;
        check(shared is { Share: { Id:"123456789123456789",Radio:true,Replay:false },IsPhoto:false,HasPlayableCover:true,
            Picture:"https://source.48.cn/cover.png" }, "Shared broadcast uses the exact session ID from the nested payload, never the sharer ID");
        var replayCard = ChatMessage.Parse(JsonElement.Parse("""
            {"msgType":"100","bodys":{"messageType":"SHARE_PLAYBACK","livePushInfo":{"liveID":1111}}}
            """),false)!;
        check(replayCard is { Share: { Id:"1111",Replay:true }, HasAttachment:true, IsPhoto:false, HasPicture:false, HasBody:false } &&
            ChatMessage.Parse(JsonElement.Parse("""{"msgType":"OPEN_LIVE","liveId":12,"bodys":{}}"""),false)?.Share?.Id == "12" &&
            ChatMessage.Parse(JsonElement.Parse("""{"msgType":"LIVEPUSH","bodys":{"live_id":4,"isReview":true}}"""),false)?.Share?.Replay == true,
            "Posterless and outer-ID shares open a session with the correct replay type");
        check(ChatMessage.Parse(JsonElement.Parse("""{"msgType":"SHARE_WEB","bodys":{"liveId":91,"sharePic":"/1.jpg"}}"""),false)
            is { Share:null, IsPhoto:true } &&
            ChatMessage.Parse(JsonElement.Parse("""{"msgType":"LIVEPUSH","bodys":{"liveId":"0","jumpPath":"file:///c:/?uid=99&id=2.bad"}}"""),false)?.Share == null,
            "Web shares and malformed or zero IDs cannot start the player");
        var candidate = shared.Share!.Target(shared);
        var onAir = JsonElement.Parse("""{"review":false,"userInfo":{"userId":"420","nickname":"host"}}""");
        var resolved = RoomBroadcast.Resolve(candidate,onAir,false);
        check(resolved.IsLive && resolved.HostId == "420" && !RoomBroadcast.Resolve(candidate,onAir,true).IsLive &&
            !RoomBroadcast.Resolve(resolved,JsonElement.Parse("""{"review":1}"""),false).IsLive,
            "Broadcast details identify the host, protect explicit replays and convert ended live shares to replay");
        var radio=JsonElement.Parse("""
            {"review":false,"liveType":2,"user":{"userId":421,"userName":"主播","userAvatar":"/avatar.png"},
             "chatroomId":0,"roomId":9002,"playStreamPath":"rtmp://example.invalid/live"}
            """);
        var cold=RoomBroadcast.Resolve(candidate with {HostId="",IsLive=false},radio,false);
        check(cold is { HostId:"421",Personal:true,IsLive:true,Radio:true,Host:"主播",Avatar:"/avatar.png" } &&
            Media.LivePlayback.MemberSource(cold,radio.Str("playStreamPath"))?.MemberLive==cold &&
            Media.LiveAccount.InteractionRoom(radio)=="9002","Cold room radio share resolves detail.user and skips a zero chatroomId");
        check(!RoomBroadcast.Resolve(candidate,radio,true).IsLive &&
            RoomBroadcast.Resolve(candidate,JsonElement.Parse("""{"user":{"userId":423},"playStreamPath":"rtmp://example.invalid/live"}"""),false).IsLive &&
            !RoomBroadcast.Resolve(candidate with {HostId=""},JsonElement.Parse("""{"review":false,"userId":2}"""),false).Personal,
            "RTMP fallback respects explicit replay, and the sharer never becomes the host");
        CheckEmoji(check);
        UnreadChecks.Run(check);
        CheckQuestions(check);
        var properties = NimWire.Encode((14, "987654321012345678"), (13, "client"), (10, "房间消息"),
            (12, """{"user":{"userId":111,"nickName":"成员"}}"""), (9, 0), (7, 1740000000), (1, 34), (2, 56));
        var packet = NimWire.Packet(24, 11, 44, properties);
        int pos = 0;
        int length = NimWire.ReadVarint(packet, ref pos);
        var push = NimWire.Unpack(packet, pos);
        check(length == packet.Length - pos && push is { Service: 24, Command: 11, Serial: 44, Status: 200 },
            "QChat push header and correlation fields");
        var values = NimWire.Decode(push.Body);
        var row = RoomChat.ParsePush(values);
        check(row is { Id: "client", Time: 1740000000000L, Sender: "成员", SenderId: "111", Body: "房间消息" },
            "QChat text, sender and timestamp normalized");
        if (row != null)
        {
            RoomLine At(long time) => new(row with { Time = time }, null, "222", "111", true);
            List<RoomLine> feed = [At(1), At(3)];
            feed.Insert(RoomsView.InsertAt(feed, 2), At(2));
            feed.Insert(RoomsView.InsertAt(feed, 4), At(4));
            check(feed.Select(x => x.Message.Time).SequenceEqual([1L, 2L, 3L, 4L]), "Delayed HTTP messages fill gaps between pushes");
            var mine = new RoomLine(row, null, "111", "222", true);
            var compact = new RoomLine(row with { Time = row.Time + 1000 }, row, "222", "111", true);
            check(mine.Own && !mine.CanReply && compact.Host && compact.CanReply && !compact.ShowHeader &&
                mine.Side != compact.Side, "Own, host, reply eligibility and compact consecutive rows");
        }
        var rich = ChatMessage.Parse(JsonElement.Parse("""
            {"msgIdClient":"test","bodys":"测试","extInfo":{"bubbleId":"55","user":{"userId":"11","roleId":2,
            "avatar":"/img/photo.png","level":"17","vip":true,"pfUrl":"/img/outline.png","badge":["/img/one.png","file:///d:/bad","42"]}}}
            """), false);
        check(rich is { IsMember:true, Vip:true, Level:17, HasFrame:true, BubbleId:55 } &&
            rich == rich.WithProfile(JsonElement.Parse("""{"roleId":2,"level":"17","vip":true,"pfUrl":"/img/outline.png"}"""), 55),
            "The display model ignores graphical badges and retains role, level, VIP and avatar decoration state");
        if (rich != null)
        {
            const string fallback = "https://source.48.cn/img/fallback.png";
            RoomLine Portrait(ChatMessage message) => new(message, null, "11", null, true, fallback);
            var framed = Portrait(rich);
            check(framed is { Own:true, Avatar:"https://source.48.cn/img/photo.png", ShowRole:true } &&
                framed.Ring == framed.LevelColor && Portrait(rich with { Avatar = "" }).Avatar == fallback,
                "Decorated senders use their real photo, fallback, text label and level ring");
            var plain = rich.WithProfile(JsonElement.Parse("""{"pfUrl":"","vip":true}"""));
            var junior = new RoomLine(plain with { Level = 6 }, null, null, null, true);
            var missingPortrait = new RoomLine(plain with { Avatar = "", Vip = false }, null, null, null, true);
            check(!plain.HasFrame && junior.Avatar == framed.Avatar && junior.Ring == junior.LevelColor &&
                junior.Ring != framed.Ring && missingPortrait.Avatar.Length == 0 && missingPortrait.Ring == Skin.CardLine,
                "An ordinary user's ring matches the level label, with a neutral fallback when no level is known");
            var alternate = ChatMessage.Parse(JsonElement.Parse("""
                {"extInfo":{"user":{"avatar":"0","userAvatar":"img/actual.jpg","pfUrl":"img/frame.png"}}}
                """),false);
            var onlyFrame = ChatMessage.Parse(JsonElement.Parse("""
                {"extInfo":{"user":{"pfUrl":"img/frame.png"}}}
                """),false);
            check(alternate?.Avatar == "https://source.48.cn/img/actual.jpg" && onlyFrame?.Avatar.Length == 0,
                "Alternate avatar fields are accepted and a frame URL can never become the portrait");
        }
        var date = new DateTime(2026, 6, 10);
        check(RoomLine.DividerText(date, date.AddMinutes(-1), date) == "今天"
            && RoomLine.DividerText(date.AddDays(-1), null, date) == "昨天"
            && RoomLine.DividerText(date.AddMinutes(5), date, date) == ""
            && RoomLine.DividerText(date.AddMinutes(6), date, date) == "00:06", "Date and gap dividers");
        var pins = new RoomPins(initial: ["10", "10", "0", "bad", "20"]);
        Peer[] rooms = [new("10", "10", "甲", "", "", 1), new("20", "20", "乙", "", "", 999),
            new("30", "30", "丙", "", "", 3, SearchText: "bing")];
        check(pins.Filter(rooms, "", _ => false).Select(r => r.Id).SequenceEqual(["10","20"]),
            "Pinned and unfollowed rooms keep manual order despite newer previews");
        check(pins.Toggle("30") && pins.Toggle("10") && !pins.Toggle("../unsafe") &&
            pins.Filter(rooms, "", _ => true).Select(r => r.Id).SequenceEqual(["30","20","10"]),
            "Multiple pins, unpin and invalid IDs");
        check(pins.Filter(rooms, "BING", _ => false).Single().Id == "30" &&
            RoomPins.FileName("1") != RoomPins.FileName("2") && RoomPins.FileName("") != RoomPins.FileName("1"),
            "Pin settings separate guest and profile, search matches all rooms");
        var store = Path.Combine(AppState.DataFolder, "test-pins.txt");
        var saved = new RoomPins(store);
        check(saved.Toggle("10") && saved.Toggle("30") && File.ReadAllLines(store) is ["30", "10"] &&
            saved.Toggle("30") && File.ReadAllLines(store) is ["10"], "Persisting multiple pins and removing one in the isolated profile");
        check(values.Text(14) == "987654321012345678", "QChat keeps server ID precision");
        values[9] = "100"u8.ToArray();
        values[11] = Encoding.UTF8.GetBytes("""{"messageType":"REPLY","replyInfo":{"text":"谢谢","replyName":"对方","replyText":"你好"}}""");
        check(RoomChat.ParsePush(values) is { Body: "谢谢", Quote: "对方 · 你好" }, "QChat reply and quote");
        values[11] = """{"messageType":"DELETE"}"""u8.ToArray();
        check(RoomChat.ParsePush(values) == null, "Ignore deletion events as chat text");
        values[9] = "1"u8.ToArray();
        values[11] = """{"url":"/media/test.jpg"}"""u8.ToArray();
        check(RoomChat.ParsePush(values)?.Picture == "https://source.48.cn/media/test.jpg", "Room image URL normalization");
        check(ChatMessage.Parse(JsonElement.Parse("""
            {"msgType":1,"bodys":"bad","msgContent":{"imageInfo":{"url":"0","imageUrl":"//source.48.cn/room/img?sig=test%2B15","w":930,"h":600}}}
            """),false) is { IsPhoto:true, Picture:"https://source.48.cn/room/img?sig=test%2B15", ImageWidth:930,ImageHeight:600, HasBody:false } &&
            ChatMessage.Parse(JsonElement.Parse("""
            {"msgType":"IMAGE","bodys":"https://source.48.cn/room/image"}
            """),false) is { IsPhoto:true, HasBody:false },
            "A bad image envelope or empty primary URL falls back to a signed photo without printing its address");
        check(ChatMessage.Parse(JsonElement.Parse("""{"msgType":"EXPRESSIMAGE","bodys":{"expressImgInfo":{"url":"/a.webp"}}}"""),false)
                  is { IsSticker:true, IsPhoto:true } &&
              ChatMessage.Parse(JsonElement.Parse("""{"msgType":1,"bodys":{"expressImgInfo":{"url":"/a.png"}}}"""),false)
                  is { IsSticker:true, IsPhoto:true } &&
              ChatMessage.Parse(JsonElement.Parse("""{"msgType":1,"bodys":{"url":"/a.png","w":120,"h":120}}"""),false)
                  is { IsSticker:false, IsSmallPicture:true },
              "Explicit sticker metadata is independent from image size and extension");
        var clip = ChatMessage.Parse(JsonElement.Parse("""
            {"msgType":3,"bodys":{"url":"https://kd48-nosdn.yunxinsvr.com/room/clip?sig=a%2Bb","ext":"mp4","w":1080,"h":1920,"dur":19380}}
            """),false);
        check(clip is {HasAttachment:true,HasVideo:true,HasPicture:false,IsPhoto:false,VideoDuration:"0:19",
            PlayUrl:"https://kd48-nosdn.yunxinsvr.com/room/clip?sig=a%2Bb"} &&
            RoomThumbnail.Slot(clip,new Avalonia.Size(298,260)) is { Width:146, Height:260 },
            "A portrait video with no poster or extension has its own playback target and 0:19 duration");
        check(ChatMessage.Parse(JsonElement.Parse("""
            {"msgType":"VIDEO","bodys":{"videoInfo":{"url":"null","videoPath":"/room/video","cover":"0","firstFrame":"/room/cover"}}}
            """),false) is {HasVideo:true,IsPhoto:false,Picture:"https://source.48.cn/room/cover",PlayUrl:"https://mp4.48.cn/room/video"} &&
            ChatMessage.Parse(JsonElement.Parse("""
            {"msgType":"VIDEO","bodys":{"url":"file:///private","cover":"/room/cover"}}
            """),false) is {MissingVideo:true,IsPhoto:false,HasPlayer:false},
            "Nested video covers never open as photos, even if the play address is unavailable");
        values[9] = "2"u8.ToArray();
        values[11] = """{"url":"/media/test.m4a","duration":18}"""u8.ToArray();
        check(RoomChat.ParsePush(values) is { Voice.Duration:18000, HasVideo:false, PlayUrl:"https://mp4.48.cn/media/test.m4a" },
            "QChat audio is an inline voice note with duration, separate from video");
        check(ChatMessage.Parse(JsonElement.Parse("""
            {"msgType":"AUDIO_REPLY","bodys":{"replyInfo":{"replyText":"question","voiceUrl":"/media/voice.aac","durationMs":3400}}}
            """), false) is { Voice.Duration:3400, Quote:"question", HasVideo:false },
            "Audio replies retain the quote and millisecond duration");
        check(ChatMessage.Parse(JsonElement.Parse("""
            {"messageType":"FLIPCARD_AUDIO","bodys":{"flipCardAudioInfo":{"answer":"{\"url\":\"/sample.mp3\"}"}}}
            """), false) is { Voice:not null, HasVideo:false } &&
            ChatMessage.Parse(JsonElement.Parse("""
            {"messageType":"FLIPCARD_ANSWER","content":{"answerType":2,"text":"{\"url\":\"/sample\",\"duration\":12}"}}
            """), true) is { Voice.Duration:12000, HasVideo:false },
            "Room and inbox audio answers never use a video window");
        check(ChatMessage.Parse(JsonElement.Parse("""{"msgType":"VIDEO","bodys":{"url":"/video.mp4"}}"""), false)
                is { Voice:null, HasVideo:true } &&
              ChatMessage.Parse(JsonElement.Parse("""{"msgType":"AUDIO","bodys":{"url":"file:///private.wav"}}"""), false)
                is { Voice:null, HasPlayer:false },
            "Video keeps its existing player and remote messages cannot open local voice files");
        check(ChatMessage.MediaUrl("file:///C:/not-a-media-file") == "" && ChatMessage.MediaUrl("https://48.cn.example/a") == "",
            "Block local and untrusted attachment URLs");
        bool rejected = false;
        try { NimWire.Decode([1, 1, 42, 0]); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Reject truncated IM property tables");
        rejected = false;
        try { NimWire.Unpack([24, 11, 1, 0, 1, 255, 255, 255, 127]); }
        catch (InvalidDataException) { rejected = true; }
        check(rejected, "Bound IM decompression before allocating");
        var endpoint = Encoding.UTF8.GetBytes("test.invalid:443");
        check(RoomChat.ChooseAddress([1, .. NimWire.Varint(endpoint.Length), .. endpoint], 0) == "test.invalid:443",
            "Parse QChat address list");
        var rights = RoomChat.ParsePermissions(JsonElement.Parse("""{"userFunction":{"sendText":true,"sendGift":false,"cdTime":10},"followFlag":false}"""));
        check(rights == (true, false, 10000L), "Room permissions and server cooldown");
        var cooldowns = new Dictionary<string,long> { ["old/room"] = 50, ["recent/room"] = 51 };
        RoomChat.ExpireCooldowns(cooldowns, 86_400_050);
        check(cooldowns.Count == 1 && cooldowns.ContainsKey("recent/room"),
            "Room send history drops obsolete account/channel IDs and respects the maximum cooldown");
        check(!RoomChat.PreferVisitor(true, true, true) && !RoomChat.PreferVisitor(false, false, false) &&
              RoomChat.PreferVisitor(true, false, false) && RoomChat.PreferVisitor(false, false, true),
            "Choose room subscription by actual account follow list, independent of followFlag");
        check(RoomChat.ParsePermissions(JsonElement.Parse("""{"channelInfo":{"hasMsgBoard":0},"userFunction":{"sendText":true,"sendGift":true}}"""))
               is { Send:false, Gift:false } &&
              !RoomChat.ParsePermissions(JsonElement.Parse("""{"channelInfo":{"functionType":"USER_LIVE"},"userFunction":{"sendText":true}}""")).Send,
            "Closed boards and live-channel fallbacks do not accept room posts");
        var draft = new RoomsView.PendingDraft(row!.Id, row.SenderId, "first", null);
        check(draft.Matches(row) && !draft.Matches(row with { SenderId = "other" }) && !draft.Matches(row with { Id = "unrelated" })
            && draft.Unedited("first", null) && !draft.Unedited("edited", null) && !draft.Unedited("first", row),
            "Late confirmation requires both sender and client ID and preserves a changed draft or reply");
        var missing = RoomChat.ParsePermissions(JsonElement.Parse("{}"));
        check(!missing.Send && !missing.Gift && missing.Cooldown >= 1500, "Unknown room rights fail closed");
        check(RoomChat.ParsePermissions(JsonElement.Parse("""{"userFunction":{"sendText":"1"}}""")).Send &&
              RoomChat.ParsePermissions(JsonElement.Parse("""{"userFunction":{"cdTime":10}}""")).Send &&
              !RoomChat.ParsePermissions(JsonElement.Parse("""{"userFunction":{"sendText":false,"cdTime":30}}""")).Send,
            "Room permission formats, legacy cooldown and explicit denial");
        var actor = JsonElement.Parse("""{"userId":"987654321012345678","level":7,"nickname":"示例"}""");
        var room = new RoomChannel("1000","2000","主房间");
        var body = NimWire.Decode(RoomChat.BuildMessage(room,"test",actor,"示例","晚安",null,"echo"));
        check(body.Text(1) == room.ServerId && body.Text(2) == room.Id && body.Text(9)=="0" &&
              body.Text(10)=="晚安" && !body.ContainsKey(11) && body.Text(13)=="echo" &&
              JsonElement.Parse(body.Text(12)).At("user").Str("userId")=="987654321012345678",
            "Plain messages retain channel, client ID and exact sender ID without network");
        var quoted = NimWire.Decode(RoomChat.BuildMessage(room,"test",actor,"示例","晚安",row,"echo"));
        check(quoted.Text(9)=="100" && !quoted.ContainsKey(10) &&
              JsonElement.Parse(quoted.Text(11)).At("replyInfo").Str("replyMessageId") == "client" &&
              RoomChat.Acknowledged([], "echo", actor, "示例", "晚安", row) is { Id:"echo", Level:7, Body:"晚安" } &&
              RoomChat.Acknowledged(NimWire.Encode((13,"ack"),(7,"1740000000")), "echo", actor,"示例","晚安",null)
                  is { Id:"ack", Time:1740000000000L },
            "Quoted messages and empty or populated acknowledgements, without posting");
        var peer = new Peer("test", "123", "", "", "", Updated: 1000, Unread: 3);
        check(SocialUnread.ConversationCount(peer, 1000) == 0 && SocialUnread.ConversationCount(peer, 900) == 3,
            "Conversation read markers");
        check(!SocialUnread.IsUnread(0, 10, true) && !SocialUnread.IsUnread(10, 10, false)
            && SocialUnread.IsUnread(10, 11, true) && SocialUnread.IsUnread(0, 11, false),
            "Initial room baseline, live pushes and duplicate suppression");
    }
}
