using Avalonia.Threading;
using Desktop48.Members;

namespace Desktop48.Social;

/// <summary>Account-local unread markers. No message bodies or contact names are stored on disk.</summary>
public static partial class SocialUnread
{
    private static readonly Dictionary<string, long> RoomTimes = [];
    private static readonly Dictionary<string, long> RoomBadges = [];
    private static readonly Dictionary<string, string> RoomNames = [];
    private static readonly Dictionary<string, long> DirectBadges = [];
    private static readonly Dictionary<string, long> Seen = [];
    private static CancellationTokenSource? run;
    private static bool started;
    private static (int Rooms, int Messages) counts;
    internal static (int Rooms, int Messages) Current => counts;
    // Reuse the monitor's directory. Tray updates must never start a network request
    // or expose message bodies, private conversations or account identifiers.
    private static (string Id, string Name, long Count)[]? traySnapshot;
    internal static (string Id, string Name, long Count)[] UnreadRooms() =>
        traySnapshot ??= RoomBadges.Count == 0 ? [] : RoomBadges
            .OrderByDescending(x => RoomTimes.GetValueOrDefault(x.Key))
            .Select(x => (x.Key, RoomNames.GetValueOrDefault(x.Key, Ui.L("房间")), x.Value)).ToArray();

    internal static event Action<IReadOnlyDictionary<string, ChatMessage>>? Previews;
    internal static event Action<IReadOnlyList<Peer>>? Conversations;
    public static event Action<int, int>? Changed;

    public static void Start()
    {
        if (started || StartupProbe.Active) return;
        started = true;
        Account.Changed += Restart;
        Restart();
    }

    public static void Stop()
    {
        started = false;
        Account.Changed -= Restart;
        Restart();
        writes.GetAwaiter().GetResult();
    }

    private static void Restart()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Restart); return; }
        run?.Cancel();
        run?.Dispose();
        run = null;
        ResetRoomState();
        RoomTimes.Clear();
        RoomBadges.Clear();
        RoomNames.Clear();
        traySnapshot = null;
        DirectBadges.Clear();
        Seen.Clear();
        Publish();
        if (!started || Account.Token.Length == 0 || StartupProbe.Active) return;
        run = new();
        restore = RestoreAsync(Account.UserId,run.Token);
        _ = MonitorRoomsAsync(run.Token);
        _ = MonitorAsync(run.Token);
    }

    private static async Task MonitorAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(2500, ct);
            while (!ct.IsCancellationRequested)
            {
                if (AppState.Settings.AutoRefresh)
                {
                    try
                    {
                        var page = await RoomService.ConversationsAsync(0, ct);
                        ct.ThrowIfCancellationRequested();
                        // A partial inbox page says nothing about unread counts on later pages.
                        if (page.Cursor == 0) DirectBadges.Clear();
                        UpdateConversations(page.Rows);
                        Conversations?.Invoke(page.Rows);
                    }
                    catch (PocketException e) when (e.Status is 401003 or 401004 or 401005) { return; }
                    catch (Exception e) when (e is not OutOfMemoryException) { /* Keep existing counts when offline. */ }
                }
                await Task.Delay(TimeSpan.FromMinutes(1), ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    internal static void UpdateConversations(IEnumerable<Peer> peers)
    {
        foreach (var peer in peers) DirectBadges[peer.Id] = ConversationCount(peer, Seen.GetValueOrDefault(peer.Id, -1));
        Publish();
    }

    internal static long ConversationCount(Peer peer, long seen) =>
        peer.UserId == RoomReadState.DaiWang || seen >= peer.Updated ? 0 : Math.Max(0, peer.Unread);

    internal static bool IsUnread(long previous, long latest, bool preview) =>
        latest > previous && (!preview || previous > 0);

    internal static void ReadDirect(Peer peer)
    {
        Seen[peer.Id] = peer.Updated;
        DirectBadges.Remove(peer.Id);
        Publish();
    }

    internal static long Badge(string id, bool direct) =>
        (direct ? DirectBadges : RoomBadges).GetValueOrDefault(id);

    internal static void Clear(IEnumerable<Peer> displayed, bool direct)
    {
        if (!direct)
        {
            if (state.Clear()) UpdateRoomCounts();
            return;
        }
        foreach (var peer in displayed)
        {
            Seen[peer.Id] = peer.Updated;
            DirectBadges.Remove(peer.Id);
        }
        Publish();
    }

    private static void Publish()
    {
        static int Count(Dictionary<string, long> inbox) => inbox.Values.Sum(n => (int)Math.Clamp(n, 0, 9999));
        var next = (Count(RoomBadges), Count(DirectBadges));
        if (counts == next) return;
        counts = next;
        Changed?.Invoke(next.Item1, next.Item2);
    }
}
