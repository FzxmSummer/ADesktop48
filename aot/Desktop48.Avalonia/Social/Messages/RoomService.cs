using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desktop48.Social;

internal sealed record Peer(string Id, string UserId, string Name, string Avatar, string Preview,
    long Updated = 0, long Unread = 0, string SearchText = "")
{
    public string TimeLabel => ChatMessage.FormatTime(Updated, compact: true);
    public string Initial => Name.Length > 0 ? StringInfo.GetNextTextElement(Name) : "·";
    internal bool IsRoom { get; init; }
    internal bool Official { get; init; }
    public string Badge => IsRoom && Unread>=50 ? "50+" : Unread > 99 ? "99+" : Unread.ToString();
    public bool HasUnread => UserId != RoomReadState.DaiWang && Unread > 0;
}

internal sealed record RoomChannel(string ServerId, string Id, string Name)
{
    public override string ToString() => Name;
}
internal sealed record ChatPage<T>(IReadOnlyList<T> Rows, long Cursor);
internal sealed record HistoryPage(IReadOnlyList<ChatMessage> Rows, long Cursor, long Oldest, bool AtEnd);
internal enum MessageScope { Member, All, Essence }

internal static class RoomService
{
    public static async Task<ChatPage<Peer>> ConversationsAsync(long lastTime, CancellationToken ct)
    {
        const int limit = 20;
        var page = await Pocket.PostAsync("/message/api/v1/user/message/list",
            new JsonObject { ["lastTime"] = lastTime, ["limit"] = limit }, ct);
        var entries = page.At("data").Items().ToArray();
        List<Peer> result = [];
        foreach (var entry in entries)
        {
            var user = entry.At("user");
            var club = entry.At("club");
            var id = entry.Str("conversationId");
            var userId = user.Str("userId");
            if (id.Length == 0) id = userId.Length > 0 ? userId : club.Str("clubId");
            if (id.Length == 0) continue;
            var name = club.Str("clubName");
            if (name.Length == 0) name = user.Str("nickname", "nickName");
            var avatar = club.Str("clubAvatar");
            if (avatar.Length == 0) avatar = user.Str("avatar");
            var preview = entry.Str("newestMessage");
            var media = ChatMessage.Object(entry.At("newestMessage"));
            if (media.ValueKind == JsonValueKind.Object)
                preview = media.Str("text") is { Length: > 0 } value ? value : "[媒体消息]";
            result.Add(new Peer(id, userId, name.Length > 0 ? name : "未知会话", ChatMessage.MediaUrl(avatar, true),
                preview, entry.Num("newestMessagetime"), entry.Num("noreadNum")));
        }
        return new(result, entries.Length < limit ? 0 : page.Num("lastTime"));
    }

    internal static async Task<RoomChannel?> ResolveRoomAsync(string userId, CancellationToken ct)
    {
        var data = await Pocket.PostAsync("/im/api/v1/im/server/jump",
            new JsonObject { ["starId"] = Account.ApiId(userId), ["targetType"] = 1 }, ct);
        return ParseRoute(data);
    }

    // An incomplete/malformed reply is not evidence that a prior route was closed.
    // Only explicit empty or zero values in BOTH fields suspend background probes.
    internal static RoomChannel? ParseRoute(JsonElement data)
    {
        static bool Empty(JsonElement field) => field.ValueKind is JsonValueKind.Number or JsonValueKind.String &&
            field.Str().Trim() is "" or "0";
        static bool Positive(string id) => id.Length is > 0 and <= 32 && id[0]!='0' && id.All(char.IsAsciiDigit);
        if (Empty(data.At("channelId")) && Empty(data.At("serverId"))) return null;
        string channel = data.Str("channelId").Trim(), server = data.Str("serverId").Trim();
        if (!Positive(channel) || !Positive(server))
            throw new InvalidOperationException("该成员暂无可访问的房间。");
        return new(server, channel, "主房间");
    }

    public static async Task<IReadOnlyList<RoomChannel>> ChannelsAsync(RoomChannel room, CancellationToken ct)
    {
        var details = await Pocket.PostAsync("/im/api/seine/server/detail",
            new JsonObject { ["serverId"] = Account.ApiId(room.ServerId) }, ct);
        return details.At("channelInfoList").Items()
            .Select(x => new RoomChannel(room.ServerId, x.Str("channelId"), x.Str("channelName")))
            .Where(x => x.Id.Length > 0 && x.Name.Length > 0).Append(room).DistinctBy(x => x.Id)
            .OrderByDescending(x => x.Id == room.Id).ToList();
    }

    // classic/last/message/get usually has only channelId, serverId, starName and
    // msgContent. It is a change detector, not a source of unread counts or times.
    internal static Dictionary<string,int> PreviewKeys(JsonElement page)
    {
        var result = new Dictionary<string,int>();
        foreach (var item in page.At("lastMsgList").Items().Concat(page.At("messageList").Items()).Concat(page.At("list").Items()))
        {
            string channel = item.Str("channelId").Trim();
            if (channel is "" or "0") continue;
            result[channel] = HashCode.Combine(item.Str("msgidClient","msgIdClient","msgIdServer","messageId"),
                item.Str("msgTime"),item.At("msgContent").ToString());
        }
        return result;
    }

    internal static bool Recoverable(Exception ex) => ex is not (OperationCanceledException or OutOfMemoryException or
        PocketException { Status:401003 or 401004 or 401005 or 429 });

    private static Task<JsonElement> FetchPreviewsAsync(string[] batch, CancellationToken ct) =>
        Pocket.PostAsync("/im/api/v1/team/classic/last/message/get",
            new JsonObject { ["serverIdList"] = new JsonArray(batch.Select(Account.ApiId).ToArray()) },ct);

    internal static async Task<(Dictionary<string,int> Keys,HashSet<string> FailedServers)> PreviewKeysAsync(RoomChannel[] channels, CancellationToken ct,
        Func<string[],CancellationToken,Task<JsonElement>>? fetch=null)
    {
        fetch ??= FetchPreviewsAsync;
        Dictionary<string,int> result = [];
        HashSet<string> failed = [];
        foreach (var batch in channels.Select(c=>c.ServerId).Distinct().Chunk(100))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var page = await fetch(batch,ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                foreach (var (id,key) in PreviewKeys(page)) result[id] = key;
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                // A bad server batch must not discard earlier keys or skip later servers.
                ct.ThrowIfCancellationRequested();
                failed.UnionWith(batch);
            }
        }
        return (result,failed);
    }

    private const int DirectLimit = 10;
    public static async Task<HistoryPage> ReadAsync(Peer target, RoomChannel? channel, MessageScope scope,
        long cursor, CancellationToken ct)
    {
        bool direct = channel == null;
        JsonElement page;
        if (direct)
        {
            if (target.UserId is "" or "0") throw new InvalidOperationException("该会话未提供可查看的用户信息。");
            page = await Pocket.PostAsync("/message/api/v1/user/message/info",
                new JsonObject { ["targetUserId"] = Account.ApiId(target.UserId), ["lastTime"] = cursor, ["limit"] = DirectLimit }, ct);
        }
        else
        {
            var url = scope switch
            {
                MessageScope.Member => "/im/api/v1/team/message/list/homeowner",
                MessageScope.All => "/im/api/v1/team/message/list/all",
                _ => "/im/api/v1/team/essence/message/list"
            };
            page = await Pocket.PostAsync(url, new JsonObject
            {
                ["channelId"] = Account.ApiId(channel!.Id),
                ["serverId"] = Account.ApiId(channel.ServerId),
                ["nextTime"] = cursor, ["limit"] = 50
            }, ct).ConfigureAwait(false);
        }
        ct.ThrowIfCancellationRequested();
        return ParseHistory(page, direct, scope);
    }

    internal static HistoryPage ParseHistory(JsonElement page, bool direct, MessageScope scope)
    {
        var list = direct ? page.At("data") : default;
        if (!direct)
        {
            if (scope == MessageScope.Essence) list = page.At("essenceMessageList");
            if (list.ValueKind != JsonValueKind.Array) list = page.At("message");
            if (list.ValueKind != JsonValueKind.Array) list = page.At("messageList");
        }
        if (list.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null or JsonValueKind.Undefined))
            throw new InvalidDataException(Ui.L("刷新失败，请重试"));
        var next = page.Num(direct ? "lastTime" : "nextTime");
        var items = list.Items().ToArray();
        // A deleted message or a system-only page can still move the raw time boundary.
        long earliest = items.Select(x => x.Num(direct ? "timestamp" : "msgTime"))
            .Where(x => x > 0).DefaultIfEmpty().Min();
        var rows = items.Select(x => ChatMessage.Parse(x, direct)).OfType<ChatMessage>()
            .Where(x => direct || scope != MessageScope.Member || x.SenderId != "121569667")
            .DistinctBy(x => x.Id).OrderBy(x => x.Time).ThenBy(x=>x.ServerMessageId).ToArray();
        // The inbox repeats lastTime on its short final page. Regular room pages
        // can legitimately return nextTime=0 in the middle of a conversation.
        bool end = direct ? items.Length < DirectLimit : scope == MessageScope.Essence && next <= 0;
        return new(rows, next, earliest, end);
    }
}
