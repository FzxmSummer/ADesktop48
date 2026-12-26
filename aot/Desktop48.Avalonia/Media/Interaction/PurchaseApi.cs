using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desktop48.Social;

namespace Desktop48.Media;

internal sealed record GiftChoice(string Id, string Name, bool Pocket, int Stock, int Price, string Category, string Image)
{
    public string Description => Appearance.English
        ? Pocket ? $"{Stock} left in inventory" : $"{Category}  ·  {Price} Drumsticks each"
        : Pocket ? $"背包剩余 {Stock}" : $"{Category}  ·  {Price} 鸡腿 / 件";
}

internal sealed record GiftRoute(string MemberId, string MemberName, string BusinessId, int BusinessCode, string ChannelId, string Crm);
internal sealed record GiftCatalog(GiftRoute Route, GiftChoice[] Items);
internal sealed record GiftLimits(int[] Choices, bool Custom, int Max)
{
    public bool Accepts(int count) => count >= 1 && count <= Max && (Custom || Choices.Contains(count));
}

internal sealed record QuestionType(int Type, int Public, int Private, int Anonymous)
{
    public string Label => Type switch { 1 => Ui.L("文字"), 2 => Ui.L("语音"), _ => Ui.L("视频") };
    public int Minimum(int visibility) => visibility switch { 1 => Public, 2 => Private, 3 => Anonymous, _ => -1 };
    public override string ToString() => Label;
}

internal sealed record Order(GiftRoute? Route, GiftChoice? Gift, int Quantity, int Answer, int Visibility,
    string Content, long Cost, string Summary);

/// <summary>Gift and question requests share one lock per paying account. The durable marker is
/// created before a write. A timeout or missing receipt never leads to an automatic retry.</summary>
internal sealed class PurchaseApi(PurchaseTarget target)
{
    public readonly LiveAccount Account = new();
    private static readonly HashSet<string> Sending = [];
    private static readonly Dictionary<string, long> Cooldown = new();
    private string Marker => Path.Combine(AppState.DataFolder, $"pending-{Account.Id}.txt");
    private const string GiftBase = "/gift/api/v1/gift/";
    private static int Natural(JsonElement row, string name) =>
        int.TryParse(row.Str(name), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : -1;

    public async Task<QuestionType[]> QuestionTypes(CancellationToken ct)
    {
        if (target.Kind != PurchaseKind.Question || !long.TryParse(target.MemberId, out var id) || id <= 0)
            throw new InvalidOperationException(Ui.L("成员信息无效。"));
        await Account.Profile(true, ct);
        var data = await Account.Request("/idolanswer/api/idolanswer/v2/custom/index", new() { ["memberId"] = id }, ct);
        var rows = data.At("customs").ValueKind == JsonValueKind.Array ? data.At("customs") : data.At("list");
        return rows.Items().Select(x => new QuestionType(Natural(x, "answerType"), Natural(x, "normalCost"),
                Natural(x, "privateCost"), Natural(x, "anonymityCost")))
            .Where(x => x.Type is 1 or 2 or 3).DistinctBy(x => x.Type).ToArray();
    }

    public async Task<GiftCatalog> Catalog(CancellationToken ct)
    {
        target.EnsureAllowed();
        int revision = PlayerSettings.GiftPermissionRevision;
        var profile = await Account.Profile(false, ct);
        target.EnsureAllowed(revision);
        GiftRoute route;
        if (target.Kind == PurchaseKind.Room)
        {
            if (!LiveAccount.ValidId(target.Id) || !long.TryParse(target.Id, out _)) throw new InvalidOperationException(Ui.L("房间频道无效。"));
            var data = await Account.Request("/im/api/v1/im/team/room/info", new() { ["channelId"] = target.Id }, ct);
            var info = data.At("channelInfo");
            var user = info.Str("ownerId");
            if (info.Str("channelId") is { Length: > 0 } current && current != target.Id ||
                !LiveAccount.ValidId(user) || !long.TryParse(info.Str("serverId"), out var server) || server <= 0 ||
                info.Str("ownerName").Length == 0) throw new InvalidOperationException(Ui.L("无法确认房主或房间信息。"));
            if (data.At("userFunction").At("sendGift").ValueKind != JsonValueKind.True ||
                info.Str("hasMsgBoard") is "0" or "false") throw new InvalidOperationException(Ui.L("当前房间未开放送礼权限。"));
            route = new(user, info.Str("ownerName"), info.Str("serverId"), 5, target.Id, "");
        }
        else
        {
            var detail = await Account.Detail(target.Id, target.MemberId, ct);
            target.EnsureAllowed(revision);
            if (detail.Name.Length == 0 || detail.Crm.Length == 0 && !LiveAccount.ValidId(detail.RoomId) ||
                !Uri.TryCreate(detail.Stream, UriKind.Absolute, out var stream) || stream.Scheme is not ("rtmp" or "rtmps"))
                throw new InvalidOperationException(Ui.L("无法确认正在直播的收礼成员。"));
            var state = await Account.Request(GiftBase + "get_receive_gift_state", new()
            {
                ["moduleType"] = 5, ["starIds"] = detail.MemberId, ["msgType"] = profile.Num("userRole") is 2 or 3 or 4 or 5 ? 2 : 1
            }, ct);
            if (state.Str("receiveGiftStatus") != "1")
                throw new InvalidOperationException(state.Str("receiveGiftTips") is { Length: > 0 } text ? text : Ui.L("当前直播间不能收礼。"));
            route = new(detail.MemberId, detail.Name, detail.Id, detail.Code, detail.RoomId, detail.Crm);
        }

        target.EnsureAllowed(revision);
        var body = new JsonObject { ["businessCode"] = route.BusinessCode, ["memberId"] = route.MemberId };
        if (target.Kind == PurchaseKind.Live) body["businessId"] = route.BusinessId;
        var list = await Account.Request(GiftBase + "list", body, ct);
        target.EnsureAllowed(revision);
        return ParseGifts(route, profile, list);
    }

    internal static GiftCatalog ParseGifts(GiftRoute route, JsonElement profile, JsonElement list)
    {
        var groups = list.ValueKind == JsonValueKind.Array ? list.Items() : [list];
        List<GiftChoice> gifts = [];
        HashSet<(string, bool)> seen = [];
        foreach (var group in groups)
        {
            if (group.Num("typeId") == 888) continue;
            foreach (var g in group.At("giftList").Items())
            {
                var id = g.Str("giftId", "id");
                var name = g.Str("giftName", "name");
                if (!LiveAccount.ValidId(id) || name.Length == 0 || g.Num("typeId") == 888 ||
                    g.Str("isVote") is "true" or "1" || g.Str("additionalData") is "true" or "1" ||
                    g.Str("hasSkill") is "true" or "1" || g.Str("isPocketGift") is not ("" or "0" or "1")) continue;
                if (g.Num("adaptUser") == 1 && profile.Num("vip") != 1 ||
                    g.Num("adaptUser") == 2 && profile.Num("card") != 1) continue;
                bool pocket = g.Str("isPocketGift") == "1";
                int stock = pocket ? Natural(g, "giftTotal") : 0, price = pocket ? 0 : Natural(g, "money");
                if (price < 0 || pocket && stock < 1 || !seen.Add((id, pocket))) continue;
                gifts.Add(new(id, name, pocket, stock, price, pocket ? Ui.L("背包") : group.Str("typeName"), g.Str("picPath")));
            }
        }
        return new(route, gifts.ToArray());
    }

    public async Task<GiftLimits> Quantities(string id, CancellationToken ct)
    {
        target.EnsureAllowed();
        if (target.Kind == PurchaseKind.Room) return new([1, 20, 48, 60, 99], true, 100);
        int revision = PlayerSettings.GiftPermissionRevision;
        var data = await Account.Request(GiftBase + "quantity_select", new() { ["giftId"] = id }, ct);
        target.EnsureAllowed(revision);
        if (data.Str("giftId") is { Length: > 0 } gift && gift != id) throw new InvalidOperationException(Ui.L("礼物已发生变化。"));
        bool custom = data.Str("isCustomQuantity") is "true" or "1";
        var choices = data.At("quantitySelectList").Items().Select(x => Natural(x, "quantity"))
            .Where(n => n is > 0 and <= 999).Distinct().ToArray();
        if (!custom && choices.Length == 0) throw new InvalidOperationException(Ui.L("暂无可选数量。"));
        return new(choices, custom, 999);
    }

    internal static JsonObject QuestionBody(string memberId, Order order, QuestionType[] prices)
    {
        var cost = prices.FirstOrDefault(t => t.Type == order.Answer)?.Minimum(order.Visibility) ?? -1;
        if (!LiveAccount.ValidId(memberId) || !long.TryParse(memberId, out var id) || order.Gift != null ||
            order.Answer is < 1 or > 3 || string.IsNullOrWhiteSpace(order.Content) || cost < 0 ||
            order.Cost < cost || order.Cost <= 0 || order.Content.Length > 200)
            throw new InvalidOperationException(Ui.L("翻牌价格或权限已变化，请重新检查。"));
        return new()
        {
            ["memberId"] = id, ["content"] = order.Content,
            ["type"] = order.Visibility, ["answerType"] = order.Answer, ["cost"] = order.Cost
        };
    }

    internal static JsonObject GiftBody(PurchaseKind kind, Order order, GiftCatalog catalog, GiftLimits limits)
    {
        var route = catalog.Route;
        var item = catalog.Items.FirstOrDefault(x => x.Id == order.Gift?.Id && x.Pocket == order.Gift?.Pocket);
        if (order.Gift == null || item == null || route != order.Route || item.Name != order.Gift.Name || item.Price != order.Gift.Price ||
            item.Pocket && item.Stock < order.Quantity || (long)item.Price * order.Quantity != order.Cost)
            throw new InvalidOperationException(Ui.L("收礼成员、礼物或价格已变化，请重新选择。"));
        if (!limits.Accepts(order.Quantity)) throw new InvalidOperationException(Ui.L("礼物数量已不可用。"));
        var body = new JsonObject()
        {
            ["acceptUserId"] = route.MemberId, ["businessCode"] = route.BusinessCode,
            ["giftId"] = item.Id, ["giftNum"] = order.Quantity, ["isPocketGift"] = item.Pocket ? 1 : 0
        };
        if (kind == PurchaseKind.Room)
        {
            body["businessId"] = long.Parse(route.BusinessId);
            body["sendToRoomId"] = long.Parse(route.ChannelId);
            body["crm"] = "";
            body["isScore"] = 0;
            body["tpNum"] = "0";
        }
        else
        {
            body["businessId"] = route.BusinessId;
            if (route.Crm.Length > 0) body["crm"] = route.Crm;
            else body["sendToRoomId"] = route.ChannelId;
        }
        return body;
    }

    private async Task<JsonObject> VerifyAsync(Order order, CancellationToken ct)
    {
        JsonObject body;
        if (target.Kind == PurchaseKind.Question)
        {
            body = QuestionBody(target.MemberId, order, await QuestionTypes(ct));
        }
        else
        {
            if (order.Gift == null) throw new InvalidOperationException(Ui.L("请选择礼物。"));
            var catalog = await Catalog(ct);
            var limits = await Quantities(order.Gift.Id, ct);
            body = GiftBody(target.Kind, order, catalog, limits);
        }
        if (order.Gift?.Pocket != true && await Account.Balance(ct) < order.Cost)
            throw new InvalidOperationException(Ui.L("余额不足，请在口袋48 App 内核对。"));
        return body;
    }

    internal static void RequireReceipt(PurchaseTarget target, Order order, JsonObject body, JsonElement result)
    {
        if (target.Kind == PurchaseKind.Question)
        {
            _ = LiveAccount.Amount(result.Str("totalMoney"));
        }
        else
        {
            if (Natural(result, "giftNum") != order.Quantity) throw new InvalidDataException();
            if (result.At("money").ValueKind != JsonValueKind.Undefined) _ = LiveAccount.Amount(result.Str("money"));
            foreach (var key in new[] { "acceptUserId", "giftId", "businessId", "businessCode", "isPocketGift" })
                if (result.At(key).ValueKind != JsonValueKind.Undefined && result.Str(key) != body[key]?.ToString())
                    throw new InvalidDataException();
            if (target.Kind == PurchaseKind.Live && result.At("liveId").ValueKind != JsonValueKind.Undefined &&
                result.Str("liveId") != target.Id) throw new InvalidDataException();
        }
    }

    public string? Review()
    {
        target.EnsureAllowed();
        Account.EnsureCurrent();
        if (!File.Exists(Marker)) return null;
        if (new FileInfo(Marker).Length > 8192) throw new IOException(Ui.L("待核对记录异常。"));
        return File.ReadAllText(Marker);
    }

    public void Acknowledge(string expected)
    {
        Account.EnsureCurrent();
        if (Sending.Contains(Account.Id) || Review() != expected) throw new InvalidOperationException(Ui.L("核对记录已变化，请重新打开。"));
        File.Delete(Marker);
    }

    public async Task SubmitConfirmedAsync(Order order, CancellationToken ct)
    {
        target.EnsureAllowed();
        int revision = PlayerSettings.GiftPermissionRevision;
        Account.EnsureCurrent();
        var owner = Account.Id;
        if (Review() != null || Environment.TickCount64 < Cooldown.GetValueOrDefault(owner) || !Sending.Add(owner))
            throw new InvalidOperationException(Ui.L("请勿重复提交，请先核对余额和记录。"));
        try
        {
            var body = await VerifyAsync(order, ct);
            ct.ThrowIfCancellationRequested();
            // Turning the switch back on cannot revive an earlier confirmation.
            target.EnsureAllowed(revision);
            Account.EnsureCurrent();
            Directory.CreateDirectory(AppState.DataFolder);
            using (var marker = new FileStream(Marker, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                marker.Write(Encoding.UTF8.GetBytes($"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n{order.Summary}"));
                marker.Flush(true);
            }
            var path = target.Kind == PurchaseKind.Question ? "/idolanswer/api/idolanswer/v1/user/question" : GiftBase + "send";
            await SendOnceAsync(target, order, body, () => Account.Request(path, body, CancellationToken.None),
                () => File.Delete(Marker));
            Cooldown[owner] = Environment.TickCount64 + 10_000;
        }
        finally { Sending.Remove(owner); }
    }

    internal static async Task SendOnceAsync(PurchaseTarget target, Order order, JsonObject body,
        Func<Task<JsonElement>> send, Action clearMarker)
    {
        // No request has been dispatched yet, so this order's new marker can be
        // dropped. Once sent, always process the receipt regardless of later edits.
        if (target.Blocked)
        {
            clearMarker();
            throw new InvalidOperationException(PlayerSettings.GiftDisabledMessage);
        }
        try
        {
            var result = await send();
            RequireReceipt(target, order, body, result);
            clearMarker();
        }
        catch (PocketException ex) when (ex.NotProcessed)
        {
            // No dispatch or an explicit rejection. HTTP errors and ambiguous responses
            // never enter this branch and leave the durable marker in place.
            clearMarker();
            throw;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            throw new InvalidOperationException(Ui.L("提交结果待确认。请在口袋48 App 内核对记录和余额后再操作。"), ex);
        }
    }
}
