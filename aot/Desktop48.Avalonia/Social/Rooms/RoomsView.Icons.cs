using System.Text.Json;
using System.Text.Json.Nodes;

namespace Desktop48.Social;

public partial class RoomsView
{
    private RoomIconCache roomIcons = new();
    private long iconRevision, nextIconAttempt;
    private bool fetchingIcons;

    private void ClearRoomIcons()
    {
        ++iconRevision;
        roomIcons = new();
        nextIconAttempt = 0;
        fetchingIcons = false;
    }

    private static string? CustomIcon(JsonElement item)
    {
        // Absent or invalid data is not proof that the member removed their portrait.
        var value = item.At("serverIcon");
        if (value.ValueKind == JsonValueKind.Null) return "";
        if (value.ValueKind != JsonValueKind.String) return null;
        string raw = value.GetString()!.Trim();
        if (raw is "" or "0" or "null" or "/") return "";
        if (raw.Length > 2048 || ChatMessage.MediaUrl(raw, true) is not { Length: > 0 } url) return null;
        return url.StartsWith("http://", StringComparison.Ordinal) ? "https://" + url[7..] : url;
    }

    private static IEnumerable<JsonElement> ServerRows(JsonElement data) =>
        data.At("serverApiList").Items().Concat(data.At("userTeamServerList").Items());

    private string RoomAvatar(Peer peer) => roomIcons.Get(peer.UserId) is { Length:>0 } icon
        ? icon : peer.Official ? peer.Avatar : "";

    private void SetRoomIcon(string id, string url)
    {
        string previous = roomIcons.Get(id);
        roomIcons.Set(id, url, RoomIconCache.Now);
        if (previous == url) return;
        foreach (var entry in displayed)
            if (entry.Peer.UserId == id) entry.SetRoomAvatar(RoomAvatar(entry.Peer));
        if (active?.UserId == id) SetRoomImage(HeadAvatar, RoomAvatar(active));
    }

    private void RememberRoomIcon(string id, JsonElement server)
    {
        if (!SameSession || CustomIcon(server) is not { } url) return;
        bool changed = roomIcons.Get(id) != url || !roomIcons.Fresh(id, RoomIconCache.Now);
        SetRoomIcon(id, url);
        if (changed) _ = roomIcons.SaveAsync();
    }

    private void ApplyRoomIcons()
    {
        foreach (var entry in displayed)
            entry.SetRoomAvatar(RoomAvatar(entry.Peer));
        if (fetchingIcons || StartupProbe.Active || !mounted || !SameSession || listSource == null ||
            Account.Token.Length == 0 || Environment.TickCount64 < nextIconAttempt) return;
        long now = RoomIconCache.Now;
        if (displayed.Any(x => !roomIcons.Fresh(x.Peer.UserId, now)))
            _ = RefreshRoomIconsAsync(listSource.Token);
    }

    private async Task RefreshRoomIconsAsync(CancellationToken ct)
    {
        fetchingIcons = true;
        long epoch = ++iconRevision;
        var token = Account.Token;
        bool Valid() => !ct.IsCancellationRequested && epoch == iconRevision && mounted && SameSession && token == Account.Token;
        try
        {
            // Don't block the first paint or start work on a transient page.
            await Task.Delay(240, ct);
            if (!Valid()) return;
            long now = RoomIconCache.Now;
            var ids = displayed.Select(row => row.Peer.UserId)
                .Where(id => id.Length > 0 && !roomIcons.Fresh(id, now))
                .Distinct().Take(RoomIconCache.Limit).ToArray();
            if (ids.Length == 0) return;
            nextIconAttempt = Environment.TickCount64 + 60_000;
            var mapping = await Pocket.PostAsync("/im/api/v1/team/star/server/map/get", new JsonObject(), ct, token);
            if (!Valid()) return;
            var map = mapping.At("userServerMap");
            var wanted = ids.GroupBy(id => map.Str(id)).Where(group => group.Key is not ("" or "0"))
                .ToDictionary(group => group.Key, group => group.ToArray());
            if (wanted.Count == 0) return;
            var tabs = await Pocket.PostAsync("/im/api/v1/im/team/tab/list", new JsonObject(), ct, token);
            if (!Valid()) return;
            var keys = tabs.At("serverTabList").Items().Select(row => row.Num("tabId")).Where(i => i > 0)
                .Distinct().Take(32).ToArray();
            if (keys.Length == 0) return;
            bool incomplete = false;
            bool changed = false;
            foreach (var tab in keys)
            {
                if (!Valid() || wanted.Count == 0) break;
                JsonElement list;
                try
                {
                    list = await Pocket.PostAsync("/im/api/v1/im/team/server/list", new JsonObject { ["tabId"] = tab }, ct, token);
                }
                catch (Exception e) when (e is not (OperationCanceledException or OutOfMemoryException))
                {
                    incomplete = true;
                    continue;
                }
                if (!Valid()) return;
                foreach (var server in ServerRows(list))
                {
                    string key = server.Str("serverId");
                    if (!wanted.TryGetValue(key, out var members)) continue;
                    if (CustomIcon(server) is not { } url) continue;
                    wanted.Remove(key);
                    foreach (string id in members)
                    {
                        // A more recent server/detail response wins over this background scan.
                        if (roomIcons.Fresh(id, RoomIconCache.Now)) continue;
                        SetRoomIcon(id, url);
                        changed = true;
                    }
                }
            }
            if (!Valid()) return;
            if (!incomplete)
            {
                foreach (string id in ids)
                {
                    if (roomIcons.Fresh(id, now: RoomIconCache.Now) || roomIcons.Get(id).Length != 0) continue;
                    roomIcons.Set(id, "", RoomIconCache.Now);
                    changed = true;
                }
            }
            if (changed) _ = roomIcons.SaveAsync();
        }
        catch (Exception e) when (e is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            if (Valid()) nextIconAttempt = Environment.TickCount64 + 60_000;
        }
        catch (Exception e) when (ct.IsCancellationRequested && e is not OutOfMemoryException) { }
        finally
        {
            if (epoch == iconRevision) fetchingIcons = false;
        }
    }
}
