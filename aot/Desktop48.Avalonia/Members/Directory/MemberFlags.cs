using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Desktop48.Social;

namespace Desktop48.Members;

// Local flags survive account changes. The account's follow list is memory-only,
// tied to the active login and never merged into the file on disk.
public static class MemberFlags
{
    // Keep the existing member-flags.json contract: favorites + blocked.
    internal sealed record Flags(HashSet<string> Favorites, HashSet<string> Blocked);
    private sealed record PocketList(string Owner, HashSet<string> Ids, long Refreshed);
    private static string FilePath => Path.Combine(AppState.DataFolder, "member-flags.json");
    private static readonly object FileLock = new();
    private static readonly SemaphoreSlim Requests = new(1, 1);
    private static volatile Flags local = Load();
    private static volatile PocketList? remote;
    private static int session;
    private static long revision;
    // Increment at publication, including an import committed on a worker
    // before the UI receives Changed. Sessions need no event subscriptions.
    internal static long Revision => Volatile.Read(ref revision);
    public static event Action? Changed;

    static MemberFlags() => Account.Changed += AccountChanged;

    internal static void AccountChanged()
    {
        Interlocked.Increment(ref session);
        remote = null;
        Interlocked.Increment(ref revision);
        Changed?.Invoke();
    }

    // Called on a worker while Avalonia initializes. Type initialization publishes
    // the complete local snapshot once, so an early edit cannot overwrite unread IDs.
    internal static void Preload() => _ = local;

    private static PocketList? Current => remote is { } list && list.Owner == Account.Token ? list : null;
    public static bool PocketReady => Current != null;
    public static string[] LocalFollowIds => [.. local.Favorites];
    internal static string[] BlockedIds => [.. local.Blocked];
    public static string[] PocketFollowIds => Current is { } list ? [.. list.Ids] : [];
    public static bool IsLocalFollowed(string id) => local.Favorites.Contains(id);
    public static bool IsPocketFollowed(string id) => Current?.Ids.Contains(id) == true;
    public static bool IsFollowed(string id) => IsLocalFollowed(id) || IsPocketFollowed(id);
    public static bool IsBlocked(string id) => local.Blocked.Contains(id);

    private static Flags Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                using var file = File.OpenRead(FilePath);
                using var document = JsonDocument.Parse(file);
                return ReadFlags(document.RootElement);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        return new([], []);
    }

    // Only explicitly selected files reach the import path. No access to the
    // original app's data directory, credentials, promotions or configuration.
    internal static Task<Flags> ReadImportAsync(Stream stream, CancellationToken ct) =>
        Task.Run(async () =>
        {
            if (!stream.CanSeek || stream.Length > 16 * 1024 * 1024)
                throw new InvalidDataException(Ui.L("名单文件过大。"));
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            ct.ThrowIfCancellationRequested();
            return ReadFlags(document.RootElement);
        }, ct);

    internal static Flags ReadFlags(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException(Ui.L("名单文件格式不正确。"));
        HashSet<string>? ReadIds(params string[] names)
        {
            foreach (var name in names)
            {
                if (!root.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) continue;
                return value.EnumerateArray().Select(x => x.Str()).Where(ValidId)
                    .Select(id => id.TrimStart('0')).ToHashSet();
            }
            return null;
        }
        var followed = ReadIds("favorites", "Favorites", "followedMemberIds");
        var blocked = ReadIds("blocked", "Blocked", "blockedMemberIds", "hiddenMemberIds");
        if (followed == null && blocked == null) throw new InvalidDataException(Ui.L("请选择原版名单或本地收藏文件。"));
        return new(followed ?? [], blocked ?? []);
    }

    private static bool ValidId(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out long number) && number > 0;

    private static void Save(Flags next)
    {
        Directory.CreateDirectory(AppState.DataFolder);
        var temp = FilePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(next, MemberJson.Default.Flags));
            File.Move(temp, FilePath, true);
            local = next;
            Interlocked.Increment(ref revision);
        }
        finally { File.Delete(temp); }
    }

    internal static async Task<bool> MergeLocalAsync(Flags additions, CancellationToken ct)
    {
        bool changed = await Task.Run(() =>
        {
            lock (FileLock)
            {
                ct.ThrowIfCancellationRequested();
                if (additions.Favorites.IsSubsetOf(local.Favorites) && additions.Blocked.IsSubsetOf(local.Blocked))
                    return false;
                Save(new([.. local.Favorites, .. additions.Favorites], [.. local.Blocked, .. additions.Blocked]));
                return true;
            }
        }, ct);
        // Resume on the caller's UI context, even if the sheet closed during the commit.
        if (changed) Changed?.Invoke();
        return changed;
    }

    public static void ToggleLocalFollow(string id) => ToggleLocal(id, false);
    public static void ToggleBlock(string id) => ToggleLocal(id, true);

    private static void ToggleLocal(string id, bool block)
    {
        if (!ValidId(id)) throw new ArgumentException(Ui.L("该成员暂无口袋 ID。"));
        id = id.TrimStart('0');
        lock (FileLock)
        {
            var ids = new HashSet<string>(block ? local.Blocked : local.Favorites);
            if (!ids.Remove(id)) ids.Add(id);
            Save(block ? local with { Blocked = ids } : local with { Favorites = ids });
        }
        Changed?.Invoke();
    }

    public static async Task RefreshAsync(CancellationToken ct = default)
    {
        var token = Account.Token;
        if (token.Length == 0) return;
        var generation = Volatile.Read(ref session);
        await Requests.WaitAsync(ct);
        bool changed;
        try
        {
            if (Account.Token != token || session != generation) return;
            var previous = Current;
            if (previous != null && Environment.TickCount64 - previous.Refreshed < 60_000) return;
            var payload = await Pocket.PostAsync("/user/api/v1/friendships/friends/id", new JsonObject(), ct, token);
            if (Account.Token != token || session != generation) return;
            if (payload.At("data").ValueKind != JsonValueKind.Array) throw new InvalidDataException(Ui.L("关注列表返回异常"));
            var ids = payload.At("data").Items().Select(x => x.Str()).Where(ValidId).ToHashSet();
            changed = previous == null || !ids.SetEquals(previous.Ids);
            remote = new(token, ids, Environment.TickCount64);
            if (changed) Interlocked.Increment(ref revision);
        }
        finally { Requests.Release(); }
        if (changed) Changed?.Invoke();
    }

    public static async Task TogglePocketFollowAsync(string id, CancellationToken ct = default)
    {
        if (!ValidId(id)) throw new ArgumentException(Ui.L("该成员暂无口袋 ID。"));
        if (Account.Token.Length == 0) throw new InvalidOperationException(Ui.L("请先登录口袋48。"));
        var original = Current ?? throw new InvalidOperationException(Ui.L("请先同步口袋关注。"));
        var generation = Volatile.Read(ref session);
        var add = !original.Ids.Contains(id);
        await Requests.WaitAsync(ct);
        try
        {
            if (Current is not { } active || active.Owner != original.Owner || session != generation)
                throw new InvalidOperationException(Ui.L("账号已切换，请重试。"));
            if (active.Ids.Contains(id) == add) return; // coalesce rapid clicks from multiple views
            var action = add ? "add" : "remove";
            await Pocket.PostAsync("/user/api/v2/friendships/friends/" + action,
                new JsonObject { ["toSourceId"] = Account.ApiId(id), ["toType"] = 1 }, ct, active.Owner);
            if (Account.Token != active.Owner || session != generation) return;
            var ids = new HashSet<string>(active.Ids);
            if (add) ids.Add(id); else ids.Remove(id);
            remote = active with { Ids = ids };
            Interlocked.Increment(ref revision);
        }
        finally { Requests.Release(); }
        Changed?.Invoke();
    }

    public static Task ToggleFollowAsync(string id, CancellationToken ct = default)
    {
        if (Account.Token.Length != 0) return TogglePocketFollowAsync(id, ct);
        ToggleLocalFollow(id);
        return Task.CompletedTask;
    }
}
