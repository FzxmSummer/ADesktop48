namespace Desktop48.Social;

// Keep the actual session alongside the member list. A share references one
// session by ID, while the room header follows that member's latest session.
internal static class RoomLiveState
{
    internal const int Lifetime = 120_000;
    private sealed record Snapshot(Broadcast[] Items, HashSet<string> Members, long At);
    private static volatile Snapshot? current;

    private static bool IsCurrent(Broadcast b) =>
        b.Personal && b.IsLive && !b.Scheduled && b.HostId != "0" && b.Id.Length > 0 && b.Id != "0";

    internal static HashSet<string> Hosts(IEnumerable<Broadcast> items) =>
        items.Where(IsCurrent).Select(b => b.HostId).ToHashSet();

    internal static void Remember(IReadOnlyList<Broadcast> items)
    {
        var live = items.Where(IsCurrent).ToArray();
        current = new(live, live.Select(b => b.HostId).ToHashSet(), Environment.TickCount64);
    }

    private static Snapshot? Latest =>
        current is { } saved && Environment.TickCount64 - saved.At < Lifetime ? saved : null;

    internal static Broadcast[]? Recent(int maxAge) =>
        current is { } s && Environment.TickCount64 - s.At < maxAge ? s.Items : null;

    internal static HashSet<string>? Fresh() => Latest?.Members;
    internal static Broadcast? FindById(string liveId) => Latest?.Items.FirstOrDefault(b => b.Id == liveId);
    internal static Broadcast? FindByHost(string memberId) =>
        Latest?.Items.Where(b => b.HostId == memberId).MaxBy(b => b.Time);
}
