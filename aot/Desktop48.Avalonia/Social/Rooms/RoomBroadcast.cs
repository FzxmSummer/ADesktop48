using System.Text.Json;
using Desktop48.Media;

namespace Desktop48.Social;

// Message fields identify a session. Never navigate to the supplied jumpPath,
// use it as a stream URL, or grant the person who shared it the host's identity.
internal sealed record RoomBroadcast(string Id, bool Replay, bool Radio, long Start)
{
    internal string Action => Replay ? (Appearance.English ? "Watch replay" : "观看回放") :
        (Appearance.English ? "Open broadcast" : "查看直播");

    internal static string Cover(JsonElement source) => ChatMessage.MediaUrl(source.Str(
        "liveCover", "sharePic", "coverPath", "picPath", "liveImg", "shareImg", "cover", "pic", "imgUrl").Split(',', ';')[0], true);

    private static string IdOf(JsonElement source)
    {
        static bool Valid(string id) => id.Length is > 0 and <= 20 && id.All(char.IsAsciiDigit) && id.Any(c => c != '0');
        foreach (var key in new[] { "liveId", "liveID", "liveid", "live_id" })
            if (source.Str(key).Trim() is var id && Valid(id)) return id;
        var path = source.Str("jumpPath");
        if (path.Length is > 0 and <= 8192)
            foreach (var part in path.Split('?', '&', '#'))
            {
                var parts = part.Split('=', 2);
                if (parts.Length == 2 && parts[0].ToLowerInvariant() is "id" or "liveid" or "live_id" &&
                    Valid(parts[1])) return parts[1];
            }
        return "";
    }

    internal static RoomBroadcast? Parse(string kind, JsonElement info, JsonElement body, JsonElement item)
    {
        string id = IdOf(info);
        if (id == "") id = IdOf(body);
        if (id == "") id = IdOf(item);
        if (id == "") return null;
        static bool ReplayFlag(JsonElement obj) =>
            obj.Str("type").Equals("playback",StringComparison.OrdinalIgnoreCase) ||
            new[] {"review","isPlayback","isReview"}.Any(k => obj.Num(k) > 0 || obj.Str(k) == "true");
        static long Time(JsonElement obj) => obj.Num("ctime") is > 0 and var t ? t :
            obj.Num("stime") is > 0 and var s ? s : obj.Num("startTime");
        long start = Time(info);
        if (start <= 0) start = Time(body);
        if (start <= 0) start = Time(item);
        if (start is > 0 and < 10_000_000_000) start *= 1000;
        return new(id, kind.Contains("PLAYBACK") || ReplayFlag(info) || ReplayFlag(body) || ReplayFlag(item),
            info.Num("liveType") == 2 || body.Num("liveType") == 2, start);
    }

    internal Broadcast Target(ChatMessage row)
    {
        if (!Replay && RoomLiveState.FindById(Id) is { } match) return match;
        return new(Id, row.HasBody ? row.Body : Action, row.Sender, "", "", row.Picture, Action, "",
            Start > 0 ? Start : row.Time, false, false, false, Radio, "");
    }

    // review can change while a card is on screen. Prefer the current detail
    // over a stale on-air list. An explicit replay always stays a replay.
    internal static Broadcast Resolve(Broadcast candidate, JsonElement detail, bool explicitReplay)
    {
        bool live = !explicitReplay && detail.Str("review") switch
        {
            "1" or "true" => false,
            "0" or "false" => true,
            _ => candidate.IsLive || Uri.TryCreate(detail.Str("playStreamPath"),UriKind.Absolute,out var stream)
                && stream.Scheme is "rtmp" or "rtmps"
        };
        var meta = Broadcast.Parse(detail, false, !live);
        return candidate with
        {
            IsLive = live,
            HostId = LiveAccount.ValidId(meta.HostId) ? meta.HostId : candidate.HostId,
            Avatar = meta.Avatar.Length>0 ? meta.Avatar : candidate.Avatar,
            Host = meta.Host.Length != 0 ? meta.Host : candidate.Host,
            Title = detail.Str("title") is { Length: > 0 } title ? title : candidate.Title,
            Cover = meta.Cover.Length != 0 ? meta.Cover : candidate.Cover,
            Radio = meta.Radio || candidate.Radio,
            Time = meta.Time > 0 ? meta.Time : candidate.Time
        };
    }
}

public partial class RoomsView
{
    private CancellationTokenSource? openingBroadcast;

    private void OpenRoomBroadcast(Broadcast item) => OpenRoomBroadcast(item, null);

    private async void OpenRoomBroadcast(Broadcast item, RoomBroadcast? share)
    {
        if (StartupProbe.Active || !mounted || !SameSession || threadSource == null) return;
        Cancel(ref openingBroadcast);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(threadSource.Token);
        openingBroadcast = request;
        var ct = request.Token;
        var session = new WeakReference<string>(Account.Token);
        var hint = Ui.L("正在获取播放地址…");
        Progress.Text = hint;
        try
        {
            var detail = await FeedQuery.DetailAsync(item, ct);
            if (ct.IsCancellationRequested || !mounted || !SameSession) return;
            item = RoomBroadcast.Resolve(item, detail, share?.Replay == true);
            var (url, comments) = FeedQuery.StreamFrom(item, detail);
            var renew = LivePlayback.RefreshAddress(item, session);
            VoicePlayback.Stop();
            if (item.IsLive) LivePlayback.Play(item, url, renew);
            else MediaHub.Play(item.FullTitle, url, Images.Normalize(item.Cover), comments: comments, renew: renew, photoMember:item.Host);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested && mounted && SameSession) AppState.Notify(Error(ex));
        }
        finally
        {
            if (openingBroadcast == request)
            {
                openingBroadcast = null;
                if (mounted && Progress.Text == hint) Progress.Text = HistoryProgress();
            }
        }
    }
}
