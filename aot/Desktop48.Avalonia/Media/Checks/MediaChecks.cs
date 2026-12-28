using System.Text.Json;
using Desktop48.Social;

namespace Desktop48.Media;

/// <summary>Pure offline fixtures. No user account, socket, HTTP request or payment is opened.</summary>
internal static class MediaChecks
{
    internal static void Run(Action<bool, string> check)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException("An isolated test profile is required.");
        var initial = PlayerSettings.Current with { AllowGiftSending = false };
        check(new PlayerPreferences() is { Gifts: true, AllowGiftSending: false },
            "Gift effects do not grant gift-sending permission on a new install");
        check(initial.LiveComments && initial.ReplayComments, "Live and replay overlays default to on");
        check(PlayerSettings.SetComments(live: true, enabled: false) &&
              PlayerSettings.Read() is { LiveComments:false, ReplayComments:true, AllowGiftSending:false },
              "Disabling live comments persists immediately and leaves replay enabled");
        check(PlayerSettings.SetComments(live: false, enabled: false) &&
              PlayerSettings.SetComments(live: true, enabled: true) &&
              PlayerSettings.Read() is { LiveComments:true, ReplayComments:false },
              "Replay visibility is independent and persists across player sessions");
        PlayerSettings.Current = initial with { Volume = 31, FontSize = 17, Rows = 4, Gifts = false, ReplayRate = 1.5f };
        PlayerSettings.Current = PlayerSettings.Current with { OpacityPercent = 67 };
        PlayerSettings.Flush();
        check(PlayerSettings.Read() == PlayerSettings.Current && PlayerSettings.Current.Volume == 31,
            "Player preferences survive a round trip and retain changes across windows");
        File.WriteAllText(Path.Combine(AppState.DataFolder, "player.json"), """{"Rows":900,"FontSize":0,"Volume":111,"ReplayRate":42}""");
        check(PlayerSettings.Read() is { Rows:5, FontSize:12, Volume:100, ReplayRate:1, OpacityPercent:100, Gifts:true, AllowGiftSending:false, LiveComments:true, ReplayComments:true },
            "Legacy profiles default to no gift sending and bound out-of-range player settings");
        PlayerSettings.Current = initial;
        PlayerSettings.Flush();
        GiftPermissionChecks(check);
        var lines = new string('x', 16500) + "\r\n[00:01:05]晚风\t第二行\r[00:00:01]阿晴\t你好\n[00:00:01]小羽\t第三行";
        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(lines));
        var parsed = ReplayComments.ReadAsync(stream, default).GetAwaiter().GetResult();
        var reference = ReplayComments.Parse(lines);
        check(parsed.Count == 3 && Enumerable.Range(0, 3).All(i => parsed.Line(i) == reference.Line(i)) &&
            parsed.Line(0).Contains("你好") && parsed.Line(1).Contains("第三行") && parsed.Cursor(1000) == 2,
            "Streamed replay discards oversized lines, accepts mixed line endings and preserves order on ties");
        static JsonElement Json(string json) => JsonElement.Parse(json);
        var variants = Json("""
            [{"streamType":1,"streamPath":"https://example.invalid/standard"},
             {"streamType":2,"streamPath":"https://example.invalid/hd"},
             {"streamType":"3","streamPath":"https://example.invalid/best.m3u8?part=1%2F2&index=9"}]
            """);
        check(FeedQuery.Preferred(variants, true) == "https://example.invalid/best.m3u8?part=1%2F2&index=9" &&
            FeedQuery.Preferred(variants, false) == FeedQuery.Preferred(variants, true),
            "Shows prioritize the highest offered HD tier on live and replay and leave the URL intact");
        var missing = Json("""
            [{"streamType":3,"streamPath":"file:///non-media"},
             {"streamType":3,"streamPath":"   "},{"streamType":2,"streamPath":"https://example.invalid/hd"}]
            """);
        check(FeedQuery.Preferred(missing, true) == "https://example.invalid/hd" &&
            FeedQuery.Preferred(missing, false) == "https://example.invalid/hd" &&
            FeedQuery.Preferred(Json("[]"), false) == "",
            "Shows skip unusable higher-tier addresses and handle unavailable variants");
        var show = new StreamSource("test", new Uri("https://example.invalid/master.M3U8?id=1"), false,
            PreferHighQuality:true);
        check(show.HasQualityModes && !(show with { PreferHighQuality=false }).HasQualityModes &&
            !(show with { Address=new Uri("https://example.invalid/direct.mp4") }).HasQualityModes,
            "Only opted-in adaptive performance manifests receive the quality strategy");
        static bool Refused(Action action)
        {
            try { action(); return false; }
            catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException) { return true; }
        }
        static (bool Success, bool Pending, int Calls) Simulate(PurchaseTarget target, Order order,
            System.Text.Json.Nodes.JsonObject body, Func<JsonElement> reply)
        {
            bool pending = true;
            int calls = 0;
            Task<JsonElement> Send()
            {
                calls++;
                return Task.FromResult(reply());
            }
            try
            {
                PurchaseApi.SendOnceAsync(target, order, body, Send, () => pending = false).GetAwaiter().GetResult();
                return (true, pending, calls);
            }
            catch (Exception ex) when (ex is InvalidOperationException or PocketException)
            {
                return (false, pending, calls);
            }
        }
        static JsonElement Reply(string json) => Pocket.ReadEnvelope(Json(json), strict: true);
        const string liveId = "9199900011112222333";
        static LiveChatPanel.Message Message(string envelope, string text = "", int type = 0)
        {
            var bytes = NimWire.Encode((1, "fixture"), (2, type), (3, text), (4, envelope), (7, "用户甲"));
            return LiveChatPanel.Parse(NimWire.Decode(bytes), "9199900011112222333", "31", "34");
        }

        check(Message("""{"sourceId":9199900011112222333,"messageType":"BARRAGE_NORMAL","user":{"nickName":"用户乙"}}""",
            "测试") is { Sender: "用户乙", Body: "测试", IsGift: false }, "直播弹幕保留长直播 ID 并分离用户名和正文");
        check(Message("""{"sourceId":"32","messageType":"BARRAGE_NORMAL"}""", "测试").Body == null, "直播弹幕丢弃跨场消息");
        check(Message("", """{"messageType":"CLOSELIVE"}""").Stop == null, "普通文本中的 JSON 不作为关播信号");
        check(Message("""{"messageType":"CLOSELIVE"}""").Stop != null, "关播消息停止互动连接");
        check(Message("""{"messageType":"DISABLE_SPEAK","targetId":"9"}""").Stop == null, "他人禁言不影响本账号");
        check(Message("""{"messageType":"DISABLE_SPEAK","targetId":"31"}""").Stop != null, "本人互动权限变化立即生效");
        check(Message("""{"sourceId":"9199900011112222333","liveId":"32","messageType":"CLOSELIVE"}""").Stop == null,
            "控制消息必须匹配全部场次字段");
        check(Message("""{"sourceId":"32","data":{"messageType":"CLOSELIVE"}}""").Stop == null &&
            Message("""{"messageType":"CLOSELIVE"}""", """{"liveId":"32"}""", 100).Stop == null,
            "嵌套控制消息保留外层和附加字段中的场次");
        check(Message("""{"sourceId":"9199900011112222333","liveId":"32","messageType":"BARRAGE_NORMAL"}""", "测试").Body != null,
            "普通弹幕以主场次字段为准");
        check(Message("""{"messageType":"DISABLE_SPEAK","opType":3}""").Stop == null &&
            Message("""{"messageType":"DISABLE_SPEAK","opType":3,"targetId":31}""").Stop != null, "踢出只对明确的本人目标生效");
        check(Message("""{"operatorType":2,"operatorId":8,"data":{"messageType":"DISABLE_SPEAK"}}""").Stop == null &&
            Message("""{"messageType":"DISABLE_SPEAK","operator_type":2,"operator_id":"34"}""").Stop != null,
            "管理员操作校验房主并保留嵌套消息的外层身份");
        check(Message("""{"messageType":"DISABLE_SPEAK","operatorType":4}""").Stop == null, "未知操作人不能断开互动");
        check(LiveChatPanel.ReadOnline(NimWire.Encode((101,0)))==0 &&
            LiveChatPanel.ReadOnline([1,..NimWire.Encode((7,NimWire.Encode((101,328))))])==328 &&
            LiveChatPanel.ReadOnline(NimWire.Encode((101,"bad")))==null && LiveChatPanel.ReadOnline([255,255])==null,
            "Online chat count handles wrapped replies and unknown values");
        var snapshot=Message("""{"messageType":"LIVEUPDATE","liveUpdateInfo":{"online":3109,"allMoney":"8751","topList":[{"user":{"userId":1,"userName":"甲"},"money":"3200"},{"userId":1},{"user":{"nickname":"乙"}}]}}""");
        check(snapshot.GiftTotal==8751 && snapshot.Leaders is [{ Name:"甲", Amount:3200 },{ Name:"乙",Amount:null }] &&
            Message("""{"messageType":"LIVEUPDATE","liveUpdateInfo":{"liveId":"1","allMoney":120,"topList":[]}}""")==default,
            "Rank order, distinct profiles, optional amounts and broadcast isolation");
        check(Message("""{"data":{"messageType":"LIVEUPDATE"},"liveUpdateInfo":"{\"allMoney\":0,\"topList\":[]}"}""")
            is {GiftTotal:0,Leaders.Length:0} && Message("""{"messageType":"LIVEUPDATE","liveUpdateInfo":{"online":333}}""")==default,
            "Popularity cannot substitute for chat count or gifts, and explicit empty lists clear rankings");
        check(Message("", """{"messageType":"PRESENT_NORMAL","presentInfo":{"presentName":"鲜花","giftNum":2}}""", 100)
            is { Sender: "用户甲", Body: "送出 鲜花 × 2", IsGift: true }, "解析直播礼物播报与礼物标志");
        check(Message("""{"messageType":"GIFT_NORMAL","giftNum":48,"data":{"giftInfo":{"name":"星光"}},"user":{"nickName":"小　雨"}}""")
            is { Sender: "小　雨", Body: "送出 星光 × 48", IsGift: true }, "外层数量与含空格的昵称保留为独立字段");
        check(Message("""{"messageType":"GIFT_NORMAL","giftInfo":{"money":500,"giftName":"星光","picPath":"gift/star.png"}}""")
            is { UnitPrice:500,GiftIcon:"https://source.48.cn/gift/star.png" } &&
            Message("""{"messageType":"GIFT_NORMAL","giftInfo":{"giftPic":"https://example.invalid/icon.png"}}""").GiftIcon==null,
            "Only trusted CDN gift thumbnails and explicit price metadata reach the overlay");
        check(Message("{}", "送出 星光 × 48") is { Body: "送出 星光 × 48", IsGift: false },
            "普通文本无法伪装成礼物事件");
        check(Message("""{"messageType":"BARRAGE_NOTIFY"}""", "<p>通知</p>").Body == null, "富文本通知不混入普通弹幕");
        check(Message("{}", new string('x', 1000)).Body?.Length == 180 &&
              Message("{}", new string('x', 179) + "🙂").Body?.Length == 179, "限制单条弹幕显示长度并保留完整字符");

        var previous = new Pocket.ImSession("first");
        var active = new Pocket.ImSession("second");
        active.Update("second", "prefix|current|v");
        previous.Update("first", "prefix|late|v");
        active.Update("first", "prefix|foreign|v");
        active.Update("", "prefix|anonymous|v");
        check(active.Read("second") == "current" && active.Read("first") == "" && previous.Read("second") == "",
            "旧会话、匿名响应与当前会话的弹幕授权隔离");
        check(new Pocket.ImSession("second").Read("second") == "", "重新登录不会继承上次的弹幕授权");

        var profile = Json("""{"userId":31,"verification":true,"commentStatus":99}""");
        check(!Refused(() => LiveAccount.RequirePermission(profile, "31", true)), "实名且有发言权限可进入提问流程");
        check(Refused(() => LiveAccount.RequirePermission(profile, "32", false)), "账号不匹配时禁止支付");
        check(Refused(() => LiveAccount.RequirePermission(Json("""{"userId":31,"commentStatus":99}"""), "31", false)),
            "实名状态缺失禁止送礼");
        check(Refused(() => LiveAccount.RequirePermission(Json("""{"userId":31,"verification":1,"commentStatus":44}"""), "31", true)),
            "禁言状态禁止提问和弹幕");
        check(LiveChatPanel.MemberPermission(Json("""{"userFunction":{"sendText":false},"channelInfo":{"hasMsgBoard":1}}""")) == false &&
              LiveChatPanel.MemberPermission(Json("""{"userFunction":{"sendText":true}}""")) == true &&
              LiveChatPanel.MemberPermission(Json("""{"userFunction":{"sendText":false},"channelInfo":{"hasMsgBoard":0}}""")) == null,
            "识别成员房间禁言，区分已关闭留言板的直播频道");

        const string messageId = "44a459b4-5338-4e79-a739-2a56de6c800d";
        const string bodyText = "合成测试 · 你好！";
        var sender = Json("""
            {"userId":"31","verification":true,"commentStatus":99,"userAvatar":"/fixture.png",
             "level":12,"roleId":4,"vip":true,"badge":[7,"88"]}
            """);
        byte[] Outgoing(JsonElement user, string key, string text, string owner = "31") =>
            LiveChatPanel.BuildBarrage(messageId, "9002", liveId, "fixture-im", key, owner, "账号甲", user, text);
        var sent = NimWire.Decode(Outgoing(sender, "fixture-key", " " + bodyText + " "));
        var metadata = Json(sent.Text(4));
        var filter = Json(sent.Text(11));
        check(sent.Count == 6 && sent.Text(1) == messageId && sent.Text(2) == "0" && sent.Text(3) == bodyText &&
            sent.Text(10) == "1" && filter.Str("type") == "1" && filter.Str("data") == bodyText,
            "直播文字包包含客户端消息 ID、正文及内容审核数据");
        check(metadata.Str("messageType") == "BARRAGE_NORMAL" && metadata.Str("sourceId") == liveId &&
            metadata.Str("roomId") == "9002" && metadata.At("config").Str("build") == "181022" &&
            metadata.At("user").Str("avatar") == "/fixture.png" && metadata.At("user").At("badge").Items()
                .Select(x => x.GetString()).SequenceEqual(["7", "88"]) &&
            LiveChatPanel.Parse(sent, liveId, "31", "34") is { Sender: "账号甲", SenderId: "31", Body: bodyText, IsGift: false },
            "直播文字包完整保留场次、成员资料、徽章和发送者身份");
        check(metadata.Str("md5").Length == 32 &&
            Json(NimWire.Decode(Outgoing(sender, "", bodyText)).Text(4)).Str("md5") != metadata.Str("md5"),
            "当前已授权会话处理可选的弹幕签名后缀");
        check(Refused(() => Outgoing(sender, "", bodyText, "32")) &&
            Refused(() => Outgoing(Json("""{"userId":31,"verification":1,"commentStatus":44}"""), "", bodyText)) &&
            Refused(() => Outgoing(sender, "", "  ")) && Refused(() => Outgoing(sender, "", new string('x', 101))),
            "弹幕构造拒绝账号变化、禁言、空白及超长正文");
        var delivered = new LiveChatPanel.Deliveries();
        var own = new LiveChatPanel.Message("账号甲", bodyText, SenderId: "31");
        check(delivered.Confirm(messageId, NimWire.Encode((1, "server-1")), bodyText, 100) &&
              delivered.Accept("other", own with { SenderId = "32" }, "31", 200) &&
              !delivered.Accept("server-1", own, "31", 300) && !delivered.Accept("server-1", own, "31", 400),
            "成功回执先显示，回推不重复，也不吞掉他人同文弹幕");
        check(delivered.Accept("early", own, "31", 500) &&
              !delivered.Confirm("early", [], bodyText, 600) && delivered.Confirm("next", [], bodyText, 700) &&
              !delivered.Accept("rewritten", own, "31", 800) && delivered.Confirm("later", [255], bodyText, 900) &&
              delivered.Accept("old", own, "31", 11_000),
            "处理回推先到、空回执、重写 ID 和去重超时");

        var target = new PurchaseTarget(PurchaseKind.Live, liveId, "34", "成员甲");
        var route = new GiftRoute("34", "成员甲", liveId, 0, "9002", "fixture");
        var data = Json("""
            [{"typeName":"礼物","giftList":[
              {"giftId":9123456789012345678,"giftName":"花","money":10},
              {"giftId":9123456789012345678,"giftName":"花","money":10},
              {"giftId":5,"giftName":"口袋花","isPocketGift":1,"giftTotal":2},
              {"giftId":6,"giftName":"过期花","isPocketGift":1,"giftTotal":0},
              {"giftId":7,"giftName":"投票","isVote":1,"money":1},
              {"giftId":8,"giftName":"特权","adaptUser":1,"money":2},
              {"giftId":9,"giftName":"未知价格"}]}]
            """);
        var catalog = PurchaseApi.ParseGifts(route, profile, data);
        check(catalog.Items.Length == 2, "礼物去重并排除投票、专享、无库存及缺失价格的礼物");
        var limits = new GiftLimits([1, 2, 48], false, 999);
        var custom = new GiftLimits([], true, 100);
        check(limits.Accepts(2) && !limits.Accepts(3) && !limits.Accepts(1000), "直播数量白名单");
        check(custom.Accepts(100) && !custom.Accepts(101) && !custom.Accepts(0), "房间自定义数量边界");
        if (catalog.Items.Length == 2)
        {
            var order = new Order(route, catalog.Items[0], 2, 0, 0, "", 20, "");
            var body = PurchaseApi.GiftBody(PurchaseKind.Live, order, catalog, limits);
            var serialized = Json(body.ToJsonString());
            check(serialized.Str("giftId") == "9123456789012345678" && serialized.Str("businessId") == liveId &&
                serialized.Str("crm") == "fixture" && serialized.At("sendToRoomId").ValueKind == JsonValueKind.Undefined,
                "直播礼物路由与长整型 ID 序列化");
            var room = route with { BusinessId = "1234", BusinessCode = 5, Crm = "" };
            var roomBody = Json(PurchaseApi.GiftBody(PurchaseKind.Room, order with { Route = room },
                catalog with { Route = room }, custom).ToJsonString());
            check(roomBody.At("businessId").ValueKind == JsonValueKind.Number && roomBody.Num("sendToRoomId") == 9002 &&
                roomBody.Num("businessCode") == 5, "房间礼物按频道和服务器路由");
            check(Refused(() => PurchaseApi.GiftBody(PurchaseKind.Live, order with { Cost = 19 }, catalog, limits)),
                "确认金额不一致阻止送礼");
            check(Refused(() => PurchaseApi.GiftBody(PurchaseKind.Live, order with { Route = room }, catalog, limits)),
                "收礼目标变化阻止送礼");
            check(Refused(() => PurchaseApi.GiftBody(PurchaseKind.Live,
                order with { Gift = catalog.Items[1], Quantity = 3, Cost = 0 }, catalog, custom)), "背包库存不足阻止送礼");
            check(Refused(() => PurchaseApi.RequireReceipt(target, order, body, Json("""{"giftNum":2,"acceptUserId":9}"""))),
                "收礼账号不匹配时回执待核对");
            check(Refused(() => PurchaseApi.RequireReceipt(target, order, body, Json("""{"money":100}"""))),
                "不能用余额代替支付回执");
            check(!Refused(() => PurchaseApi.RequireReceipt(target, order, body, Json("""{"giftNum":2,"acceptUserId":34}"""))),
                "送礼数量及收礼成员可核对");
            (bool Success, bool Pending, int Calls) Gift(string json) => Simulate(target, order, body, () => Reply(json));
            var roomTarget = target with { Kind = PurchaseKind.Room, Id = "9002" };
            check(Gift("{}") == (false, false, 0) &&
                Simulate(roomTarget, order, body, () => default) == (false, false, 0),
                "Disabled live and room orders clear only the unsent marker and never dispatch");
            check(PlayerSettings.SetGiftSending(true) && !target.Blocked && !roomTarget.Blocked,
                "Opt-in applies to both live and room targets");
            check(Gift("""{"status":200,"success":true,"content":{"giftNum":2,"money":"1.50"}}""") == (true, false, 1),
                "完整的送礼回执可以清除待核对记录");
            check(Gift("""{"content":{"giftNum":2}}""") == (false, true, 1) &&
                Gift("""{"status":0,"content":{"giftNum":2}}""") == (false, true, 1) &&
                Gift("""{"status":"200","content":{"giftNum":2}}""") == (false, true, 1),
                "缺失、零值和错误类型的状态码均保留待核对记录");
            check(Gift("""{"status":200,"success":"false","content":{"giftNum":2}}""") == (false, true, 1) &&
                Gift("""{"status":200,"content":{"giftNum":2,"money":-1}}""") == (false, true, 1),
                "异常成功标志和无效余额不能作为付款成功依据");
            check(Gift("""{"status":403,"success":false,"content":null}""") == (false, false, 1) &&
                Gift("""{"status":401003}""") == (false, false, 1),
                "明确的业务拒绝和登录失效可解除待确认锁，不重试");
            check(Gift("""{"status":403,"success":false,"content":{"giftNum":2}}""") == (false, true, 1) &&
                Gift("""{"status":500,"success":false}""") == (false, true, 1) &&
                Gift("""{"status":403}""") == (false, true, 1),
                "拒绝与回执冲突、服务端异常及不完整的拒绝均保留记录");
            check(Simulate(target, order, body, () => { Pocket.CheckRateLimit(1000); return default; }) == (false, false, 1) &&
                Simulate(target, order, body, () => throw new PocketException("HTTP 429", 429)) == (false, true, 1),
                "区分本地限流与已发送后的 HTTP 错误");
            check(Simulate(target, order, body, () => throw new TimeoutException()) == (false, true, 1),
                "送礼超时保留记录且不会自动重发");
            check(Simulate(target, order, body, () =>
            {
                PlayerSettings.SetGiftSending(false);
                return Reply("""{"status":200,"content":{"giftNum":2,"money":1}}""");
            }) == (true, false, 1) && target.Blocked, "Already dispatched receipts remain valid after disabling gifts");
        }

        QuestionType[] offers = [new(2, 20, 50, 80)];
        var question = new Order(null, null, 0, 2, 2, "测试文字", 50, "");
        var questionTarget = new PurchaseTarget(PurchaseKind.Question, "", "34", "成员甲");
        check(!questionTarget.Blocked && !PlayerSettings.Current.AllowGiftSending,
            "Question submission is independent of gift-sending permission");
        var questionBody = PurchaseApi.QuestionBody("34", question, offers);
        check(Simulate(questionTarget, question, questionBody,
            () => Reply("""{"content":{"totalMoney":100}}""")) == (false, true, 1) &&
            Simulate(questionTarget, question, questionBody,
            () => Reply("""{"status":200,"content":{"totalMoney":"20.50"}}""")) == (true, false, 1),
            "翻牌须核对状态码及余额，支持小数余额");
        var payload = Json(PurchaseApi.QuestionBody("34", question, offers).ToJsonString());
        check(payload.Num("memberId") == 34 && payload.Num("answerType") == 2 && payload.Num("type") == 2 &&
            payload.Num("cost") == 50 && payload.Str("content") == "测试文字", "翻牌提交格式及最低价相等边界");
        check(Refused(() => PurchaseApi.QuestionBody("34", question with { Cost = 49 }, offers)), "私密翻牌价格不足被拦截");
        check(Refused(() => PurchaseApi.QuestionBody("34", question with { Visibility = 3 }, offers)), "匿名价格独立计算");
        check(Refused(() => PurchaseApi.QuestionBody("34", question with { Content = "  " }, offers)), "空白提问被拦截");
        check(Refused(() => PurchaseApi.QuestionBody("34", question with { Content = new string('字', 201) }, offers)),
            "翻牌超过 200 字被拦截");
        check(!Refused(() => PurchaseApi.QuestionBody("34", question with { Content = new string('字', 200) }, offers)),
            "翻牌允许恰好 200 字");
        check(Refused(() => PurchaseApi.QuestionBody("34", question with { Answer = 1 }, offers)), "未开放回答方式被拦截");
        check(Refused(() => PurchaseApi.QuestionBody("34", question with { Visibility = 0 }, offers)), "无效可见范围被拦截");
    }

    private static void GiftPermissionChecks(Action<bool, string> check)
    {
        static bool Blocked(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException ex) { return ex.Message == PlayerSettings.GiftDisabledMessage; }
        }

        var live = new PurchaseTarget(PurchaseKind.Live, "123", "34", "示例");
        var room = live with { Kind = PurchaseKind.Room };
        var question = live with { Kind = PurchaseKind.Question };
        foreach (var target in new[] { live, room })
        {
            var api = new PurchaseApi(target);
            var order = new Order(null, null, 1, 0, 0, "", 0, "fixture");
            check(target.Blocked && Blocked(target.EnsureAllowed) &&
                Blocked(() => api.Catalog(default).GetAwaiter().GetResult()) &&
                Blocked(() => api.Quantities("1", default).GetAwaiter().GetResult()) &&
                Blocked(() => api.Review()) &&
                Blocked(() => api.SubmitConfirmedAsync(order, default).GetAwaiter().GetResult()),
                $"{target.Kind} gift gate precedes login, catalog, order review and submission");
        }
        check(PlayerSettings.GiftDisabledMessage.Contains(PlayerSettings.GiftSendingLabel),
            "The disabled notice names the exact switch in Settings");
        var old = PlayerSettings.Current;
        int changes = 0;
        void Count() => changes++;
        PlayerSettings.GiftSendingChanged += Count;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                using var locked = File.Open(Path.Combine(AppState.DataFolder, "player.json"),
                    FileMode.Open, FileAccess.Read, FileShare.Read);
                check(!PlayerSettings.SetGiftSending(true) && live.Blocked && changes == 0,
                    "Cannot grant spending permission when the preference cannot be saved");
            }
            PlayerSettings.Current = old with { Gifts = false };
            check(PlayerSettings.SetGiftSending(true) && PlayerSettings.SetGiftSending(true) &&
                PlayerSettings.Read() is { Gifts:false, AllowGiftSending:true } && changes == 1,
                "Explicit opt-in persists immediately without enabling effects or duplicating notifications");
            int revision = PlayerSettings.GiftPermissionRevision;
            PlayerSettings.Current = PlayerSettings.Current with { Gifts = true };
            check(!live.Blocked && changes == 1 && PlayerSettings.SetGiftSending(false) &&
                PlayerSettings.Read() is { Gifts:true, AllowGiftSending:false } && changes == 2,
                "Disabling immediately persists, notifies active windows and preserves the effects preference");
            PlayerSettings.SetGiftSending(true);
            bool stale = false;
            try { live.EnsureAllowed(revision); }
            catch (InvalidOperationException) { stale = true; }
            question.EnsureAllowed(revision);
            check(stale && !live.Blocked && !question.Blocked, "An off/on cycle invalidates earlier gift confirmations only");
            if (OperatingSystem.IsWindows())
            {
                using var locked = File.Open(Path.Combine(AppState.DataFolder, "player.json"),
                    FileMode.Open, FileAccess.Read, FileShare.Read);
                check(!PlayerSettings.SetGiftSending(false) && room.Blocked && live.Blocked,
                    "Disabling still takes effect for this session if the settings write fails");
            }
        }
        finally
        {
            PlayerSettings.GiftSendingChanged -= Count;
            PlayerSettings.Current = old;
            PlayerSettings.Flush();
        }
    }
}
