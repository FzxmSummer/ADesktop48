namespace Desktop48;

internal sealed class FeedSession
{
    private CancellationTokenSource? load;
    private readonly Dictionary<string,int> positions = [];
    private readonly HashSet<(bool Replay, string Cursor)> requested = [];
    private bool archive;
    private int duplicates;
    private readonly List<Broadcast> entries = [];
    public IReadOnlyList<Broadcast> Entries => entries;
    private Broadcast[]? filtered;
    private (string Text, bool Followed, int Group, long Flags) filterKey;
    public bool Busy { get; private set; }
    public bool Appending { get; private set; }
    public bool AppendFailed { get; private set; }
    public bool Paged => requested.Count > 1;
    public string Next { get; private set; } = "0";
    // A schedule that exhausted its timestamps continues with the first archive
    // page. A standalone replay tab starts in the archive and has its own cursor.
    public bool CanAppend => (Next != "0" && query is { Shows:true } or { Replay:true }) ||
        (Updated != default && query is { Shows:true, Replay:false } && !archive);
    public string Error { get; private set; } = "";
    public DateTime Updated { get; private set; }
    public event Action? Changed;
    private FeedQuery? query;

    public void Stop()
    {
        load?.Cancel();
        load = null;
        Busy = Appending = false;
    }

    public async Task LoadAsync(FeedQuery current, bool more = false)
    {
        if (more && (Busy || query != current || !CanAppend)) return;
        Stop();
        using var own = load = new CancellationTokenSource();
        if (query != current)
        {
            query = current;
            ResetPages();
        }
        string cursor = more ? Next : "0";
        var source = more && current.Shows && (archive || cursor == "0")
            ? current with { Replay = true } : current;
        Busy = true;
        Appending = more;
        AppendFailed = false;
        Error = "";
        Changed?.Invoke();
        try
        {
            var page = StartupProbe.Active ? await StartupProbe.SamplePage(source, cursor, own.Token) :
                await source.ReadAsync(cursor, own.Token);
            if (own.IsCancellationRequested) return;
            if (!more) ResetPages();
            archive = source.Replay;
            requested.Add((archive, cursor));
            int count = entries.Count;
            foreach (var item in page.Items)
            {
                if (positions.TryAdd(item.Id, entries.Count))
                {
                    entries.Add(item);
                    filtered = null;
                }
                else if (current.Shows && archive && item.CanPlay)
                {
                    // A scheduled performance may have ended between requests.
                    // Upgrade its card to the playable replay in the same slot.
                    int existing = positions[item.Id];
                    if (entries[existing].Scheduled || entries[existing].IsLive)
                    {
                        entries[existing] = item;
                        filtered = null;
                    }
                }
            }
            // A changing cursor is not proof of progress. Bound automatic
            // requests if the server repeats a page or every new host is blocked.
            bool progress = current.Shows ? entries.Count > count :
                entries.Skip(count).Any(item => !Members.MemberFlags.IsBlocked(item.HostId));
            duplicates = progress ? 0 : duplicates + 1;
            Next = requested.Contains((archive, page.Next)) || duplicates >= 3 ||
                page.Items.Count == 0 ? "0" : page.Next;
            if (Next == "0") duplicates = 0;
            Updated = DateTime.Now;
        }
        catch (Exception e) when (!own.IsCancellationRequested && e is not OutOfMemoryException)
        {
            AppendFailed = more;
            Error = e.Message;
        }
        catch (OperationCanceledException) { }
        catch (Exception) when (own.IsCancellationRequested) { }
        finally
        {
            if (load == own)
            {
                load = null;
                Busy = Appending = false;
                Changed?.Invoke();
            }
        }
    }

    private void ResetPages()
    {
        entries.Clear();
        filtered = null;
        filterKey = default;
        positions.Clear();
        requested.Clear();
        Next = "0";
        archive = false;
        duplicates = 0;
        Updated = default;
    }

    // FeedView reads slices of this array and copies only changed rows. Keep
    // one result per session, never a history of searches or account tokens.
    internal Broadcast[] Filter(string text, bool followed, int group)
    {
        long revision = Members.MemberFlags.Revision;
        if (filtered != null && filterKey.Flags == revision &&
            filterKey.Followed == followed && filterKey.Group == group &&
            text.AsSpan().Trim().Equals(filterKey.Text.AsSpan(), StringComparison.OrdinalIgnoreCase))
            return filtered;

        var normalized = text.Trim();
        var result = BuildFilter(normalized, followed, group);
        filterKey = (normalized, followed, group, revision);
        return filtered = result;
    }

    // Keep LINQ captures off the allocation-free path for repeated paints.
    private Broadcast[] BuildFilter(string text, bool followed, int group)
    {
        return entries.Where(x => !Members.MemberFlags.IsBlocked(x.HostId) &&
            (!followed || Members.MemberFlags.IsFollowed(x.HostId)) &&
            (group <= 0 || x.Host.StartsWith(FeedQuery.GroupNames[group], StringComparison.OrdinalIgnoreCase)) &&
            (text.Length == 0 || x.FullTitle.Contains(text, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(x => Members.MemberFlags.IsFollowed(x.HostId)).ToArray();
    }
}
