using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desktop48;

internal sealed record Broadcast(string Id, string Title, string Host, string HostId, string Avatar, string Cover,
    string Badge, string Caption, long Time, bool IsShow, bool IsLive, bool Scheduled, bool Radio, string Group)
{
    internal int ShowGroup { get; init; }
    public string Date => Time > 0 && Time < 253402300800000 ? DateTimeOffset.FromUnixTimeMilliseconds(Time).LocalDateTime
        .ToString("MM-dd  HH:mm") : "";
    public string Color => Scheduled ? "#ED9639" : Radio ? "#7058DB" : IsLive ? "#F34170" : "#465383";
    public string Action => IsLive ? "录制" : "下载";
    public string RecordingKey => (IsShow ? "show:" : "member:")+Id;
    public string FullTitle => $"{Host} · {Title}";
    public bool Personal => !IsShow && HostId.Length > 0;
    public bool CanPlay => !Scheduled;
    public string Info => Caption == "" ? Date : Caption;

    public static Broadcast Parse(JsonElement item, bool show, bool replay)
    {
        // Lists use userInfo. getLiveOne uses user, including radio shares opened
        // before the live list has ever been visited. The sharer is never the host.
        var user = item.At("userInfo");
        if (user.Str("userId","id") is "" or "0" && item.At("user").ValueKind==JsonValueKind.Object)
            user=item.At("user");
        string hostId=user.Str("userId","id").Trim();
        if (hostId is "" or "0") hostId=item.Str("ownerId").Trim();
        if (hostId=="0") hostId="";
        var radio = item.Num("liveType") == 2;
        var scheduled = show && !replay && item.Num("status") != 2;
        var name = show ? item.Str("subTitle") : user.Str("nickname", "nickName", "starName", "userName");
        var title = item.Str("title");
        var caption = replay ? item.Str("duration") : item.Num("onlineUserNum") is > 0 and var n ? $"{n:N0} 人气" : "";
        var group = show ? item.At("teamList").Items().FirstOrDefault().Str("teamName") : name.Split('-')[0];
        return new Broadcast(item.Str("liveId"), title.Length > 0 ? title : name, name, hostId,
            user.Str("avatar","userAvatar"), item.Str("coverPath").Split(',', ';')[0],
            scheduled ? "未开始" : radio ? "电台" : replay ? "回放" : item.Num("liveMode") == 1 ? "录屏" : "直播中",
            caption, item.Num(show ? "stime" : "ctime"), show, !replay && !scheduled, scheduled, radio, group)
        { ShowGroup = show ? (int)item.At("teamList").Items().FirstOrDefault().Num("groupId") : 0 };
    }
}

internal sealed record PageResult(IReadOnlyList<Broadcast> Items, string Next);
internal sealed record FeedQuery(bool Shows, bool Replay, int Group = 0, string MemberId = "0", DateTime? Day = null, string Team = "0")
{
    public static readonly string[] GroupNames = ["全部团体", "SNH48", "BEJ48", "GNZ48", "CKG48", "CGT48"];
    public static readonly int[] GroupIds = [0, 10, 11, 12, 14, 21];
    private const string Base = "/live/api/v1/live/";

    public static string EndCursor(DateTime day)
    {
        // Original service uses an epoch of 2016-11-01 CST and 22 low sequence bits.
        long ms = new DateTimeOffset(day.Date.AddDays(1)).ToUnixTimeMilliseconds() + 5000;
        if (day < new DateTime(2019, 4, 15)) ms = 1555292220000; // Migrated records share one ID range.
        return (Math.Max(0, ms - 1477929600000L) << 22).ToString();
    }

    // getOpenLiveList uses a string timestamp, not a page number. Each record
    // mode begins at "0" and advances using the service's own next value.
    internal JsonObject ShowRequest(string cursor) => new()
    {
        ["groupId"] = Group, ["next"] = cursor, ["debug"] = false, ["record"] = Replay
    };

    // The first page can include records just after midnight. The last page
    // can overlap the preceding day. Use the local midnight at each end (DST)
    // and stop the cursor as soon as the lower bound is crossed.
    internal PageResult WithinDay(PageResult page)
    {
        if (Shows || !Replay || Day is not { } day) return page;
        var start = new DateTimeOffset(day.Date).ToUnixTimeMilliseconds();
        var end = new DateTimeOffset(day.Date.AddDays(1)).ToUnixTimeMilliseconds();
        var next = page.Items.Any(x => x.Time < start) ? "0" : page.Next;
        return new(page.Items.Where(x => x.Time >= start && x.Time < end).ToArray(), next);
    }

    public async Task<PageResult> ReadAsync(string cursor, CancellationToken ct)
    {
        var date = !Shows && Replay ? Day?.Date : null;
        if (date.HasValue && cursor == "0") cursor = EndCursor(date.Value);
        var group = !Shows && !Replay ? 0 : Group;
        JsonObject data = Shows ? ShowRequest(cursor) : new()
        {
            ["loadMore"] = "true", ["userId"] = Replay ? MemberId : "0",
            ["teamId"] = Replay ? Team : "0", ["groupId"] = group.ToString(), ["record"] = Replay ? "true" : "false"
        };
        for (int i = 0; ; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (!Shows) data["next"] = cursor;
            var content = await Pocket.PostAsync(Base + (Shows ? "getOpenLiveList" : "getLiveList"), data, ct, "").ConfigureAwait(false);
            var rows = content.At("liveList");
            if (rows.ValueKind is not (JsonValueKind.Array or JsonValueKind.Null)) throw new InvalidDataException("直播列表数据异常，请稍后重试。");
            var list = rows.Items().Select(x => Broadcast.Parse(x, Shows, Replay)).Where(x => x.Id.Length > 0).ToList();
            if (Shows)
                list = Replay ? list.OrderByDescending(x => x.Time).ToList() : list.OrderBy(x => x.Time).ToList();
            var next = content.Str("next");
            if (cursor == next || list.Count == 0 || !long.TryParse(next, out var value) || value <= 0 ||
                (!Shows && !Replay)) next = "0";
            var page = WithinDay(new(list, next));
            ct.ThrowIfCancellationRequested();
            if (!Shows && !Replay) Social.RoomLiveState.Remember(page.Items);
            if (date.HasValue && page.Items.Count == 0 && page.Next != "0" && i < (date.Value.Year <= 2019 ? 19 : 2))
            {
                cursor = page.Next;
                continue;
            }
            return page;
        }
    }

    internal static async Task<JsonElement> DetailAsync(Broadcast item, CancellationToken ct)
    {
        if (item.Scheduled) throw new InvalidOperationException("公演尚未开始。");
        var data = new JsonObject { ["liveId"] = item.Id };
        if (!item.IsShow) { data["type"] = 1; data["userId"] = "0"; }
        return await Pocket.PostAsync(Base + (item.IsShow ? "getOpenLiveOne" : "getLiveOne"), data, ct).ConfigureAwait(false);
    }

    public static async Task<(string Url, string Comments)> StreamAsync(Broadcast item, CancellationToken ct) =>
        StreamFrom(item, await DetailAsync(item,ct).ConfigureAwait(false));

    internal static (string Url, string Comments) StreamFrom(Broadcast item, JsonElement detail)
    {
        if (detail.Str("liveId") is { Length: > 0 } id && id != item.Id)
            throw new InvalidOperationException(Appearance.English ? "This broadcast is unavailable." : "该场次暂不可用。");
        if (item.IsLive && detail.Str("review") is "true" or "1") throw new InvalidOperationException("本场直播已结束，请前往回放。");
        var url = item.IsShow ? Preferred(detail.At("playStreams"), item.IsLive) : detail.Str("playStreamPath");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("rtmp" or "rtmps" or "https" or "http"))
            throw new InvalidOperationException("当前没有可用的播放地址，请稍后刷新。");
        var comments = detail.Str("msgFilePath");
        if (comments.StartsWith('/') && !comments.StartsWith("//")) comments = "https://source.48.cn" + comments;
        return (url, item.IsLive ? "" : comments);
    }

    // Both public performances and replays can contain several quality levels.
    // Only choose addresses actually returned for this session. Keep signed URLs intact.
    internal static string Preferred(JsonElement streams, bool live)
    {
        string best = "";
        int bestRank = 0;
        foreach (var stream in streams.Items())
        {
            string url = stream.Str("streamPath").Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Host.Length == 0 ||
                uri.Scheme is not ("https" or "http" or "rtmp" or "rtmps") || uri.UserInfo.Length > 0) continue;
            // Type 3 is the advertised super-HD variant, type 2 is HD. Unknown
            // types remain a fallback. Prefer seekable replay URLs to live-only RTMP.
            int rank = !live && uri.Scheme is ("rtmp" or "rtmps") ? 1 :
                stream.Num("streamType") switch { 3 => 4, 2 => 3, _ => 2 };
            if (rank <= bestRank) continue;
            bestRank = rank;
            best = url;
            if (rank == 4) break;
        }
        return best;
    }
}
