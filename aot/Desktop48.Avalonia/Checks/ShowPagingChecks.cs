using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Desktop48;

internal sealed partial class FeedView
{
    // Use the real virtualized list and its scroll events. Only the transport is
    // replaced, including delayed responses that deliberately ignore cancellation.
    internal void CheckShowPaging(Action<bool,string> check, Action layout)
    {
        if (!shows || !StartupProbe.Active || StartupProbe.Preview || !Active || replay)
            throw new InvalidOperationException("Expected the isolated schedule view.");
        layout();
        var scroll = Scroller ?? throw new InvalidOperationException("Missing show list scroller");
        var requests = new List<(int Group, bool Replay, string Cursor)>();
        var pending = new TaskCompletionSource<PageResult>();
        CancellationToken observed = default;
        int attempts = 0;
        const string schedule = "1798263900000", second = "1795929300000", third = "1794653100000";
        static Broadcast Show(int id, bool past = true) => new($"test-{id}", $"Stage {id}", "Team", "", "", "",
            past ? "回放" : "未开始", "", 1778013480000L + id, true, false, !past, false, "SNH48");
        static PageResult Page(int first, int count, string next) =>
            new(Enumerable.Range(first, count).Select(i => Show(i)).ToArray(), next);

        Task<PageResult> Read(FeedQuery query, string cursor, CancellationToken ct)
        {
            requests.Add((query.Group, query.Replay, cursor));
            if (cursor == second)
            {
                observed = ct;
                return pending.Task;
            }
            if (cursor == third && ++attempts == 1)
                return Task.FromException<PageResult>(new IOException("Offline append failure"));
            PageResult result = (query.Replay, cursor) switch
            {
                (false, "0") => new([Show(1, false)], schedule),
                (false, schedule) => new([], schedule),
                (true, "0") => Page(query.Group == 10 ? 1 : 101, 49, second),
                (true, third) => Page(89, 8, second), // repeated cursor must end the archive
                _ => throw new InvalidOperationException("Unexpected show page")
            };
            return Task.FromResult(result);
        }

        var body = new FeedQuery(true, true, 10).ShowRequest(second);
        check(body.Count == 4 && body["groupId"]!.GetValue<int>() == 10 &&
            body["record"]!.GetValue<bool>() && !body["debug"]!.GetValue<bool>() &&
            body["next"]!.GetValue<string>() == second,
            "Shows use numeric group, Boolean flags and the exact server timestamp as a string");
        try
        {
            // A scheduled card can become playable without the list growing.
            // This transport returns completed tasks only, so no dispatcher waits.
            var source = new FeedQuery(true, false, 10);
            var single = new FeedSession();
            StartupProbe.ShowPages = (query, _, _) =>
                Task.FromResult(new PageResult([Show(42, query.Replay)], "0"));
            single.LoadAsync(source).GetAwaiter().GetResult();
            var scheduled = single.Filter("", false, 0);
            single.LoadAsync(source, more: true).GetAwaiter().GetResult();
            var playable = single.Filter("", false, 0);
            check(scheduled is [{ Scheduled:true }] && playable is [{ CanPlay:true }] &&
                scheduled[0].Id == playable[0].Id && ReferenceEquals(playable, single.Filter("", false, 0)),
                "An in-place schedule upgrade invalidates a same-length filter and reuses the new replay result");
            StartupProbe.ShowPages = Read;
            ScrollTop();
            groups.SelectedIndex = 1;
            layout();
            check(requests.SequenceEqual([(10,false,"0"),(10,false,schedule),(10,true,"0")]) &&
                session.Entries.Count == 49 && session.Entries[0] is { Id:"test-1", CanPlay:true, IsLive:false } &&
                scroll.Extent.Height > scroll.Viewport.Height && !pageAction.IsVisible,
                "A short schedule fills the viewport from history and upgrades a duplicate to a playable replay");

            // Local search must not request the entire archive when nothing matches.
            binding = true;
            search.Text = "no-such-show";
            Paint();
            layout();
            binding = false;
            check(lines.Count == 0 && session.Entries.Count == 49 && requests.Count == 3,
                "Searching shows only filters existing cards and keeps the loaded list");
            binding = true;
            search.Clear();
            Paint();
            layout();
            binding = false;
            check(lines.Count > 0 && session.Entries.Count == 49 && requests.Count == 3,
                "Clearing local show search restores loaded pages without another request");

            scroll.ScrollToEnd();
            layout();
            double bottom = scroll.Offset.Y;
            scroll.Offset = new Vector(0, Math.Max(0,bottom-24));
            layout();
            double position = scroll.Offset.Y;
            check(session.Appending && requests.Count == 4 && requests[^1] == (10,true,second) &&
                position > 0 && !pageAction.IsVisible,
                "Repeated near-bottom events start only one pending show page");
            pending.SetResult(Page(49, 41, third));
            layout();
            check(session.Entries.Count == 89 && session.Entries.DistinctBy(x => x.Id).Count() == 89 &&
                Math.Abs(scroll.Offset.Y - position) < 2 && session.Next == third && requests.Count == 4,
                "Appending keeps the reader position and removes overlapping performance IDs");

            scroll.ScrollToEnd();
            layout();
            layout();
            check(session.AppendFailed && pageAction.IsVisible && requests.Count == 5 &&
                session.Next == third && session.Entries.Count == 89,
                "An append error keeps the list and cursor and suspends automatic requests");
            pageAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            layout();
            scroll.ScrollToEnd();
            layout();
            check(requests.Count == 6 && attempts == 2 && session.Entries.Count == 96 &&
                !session.CanAppend && !pageAction.IsVisible && !session.AppendFailed,
                "Retry resumes the failed page and a cursor cycle stops further loading");

            pending = new();
            Mode(true, false);
            layout();
            check(session.Entries.Count == 49 && requests[^1] == (10,true,"0") &&
                session.Entries.All(e => e.CanPlay) && scroll.Offset.Y < 1,
                "The replay tab owns a separate cursor and scroll position");
            int loaded = requests.Count;
            scroll.Offset = new Vector(0, 230);
            layout();
            Mode(false,false);
            ScrollTop();
            layout();
            bool home = scroll.Offset.Y < 1;
            Mode(true,false);
            layout();
            check(home && Math.Abs(scroll.Offset.Y - 230) < 2 && requests.Count == loaded && session.Entries.Count == 49,
                "A deferred schedule restore cannot override Home or the cached replay tab position");
            scroll.ScrollToEnd();
            layout();
            bool started = session.Appending;
            groups.SelectedIndex = 2;
            layout();
            pending.SetResult(Page(800, 1, "0"));
            layout();
            check(started && observed.IsCancellationRequested && session.Entries.Count == 49 &&
                session.Entries[0].Id == "test-101" && requests[^1] == (11,true,"0"),
                "Changing group cancels the previous cursor and discards a late result");

            pending = new();
            scroll.ScrollToEnd();
            layout();
            started = session.Appending;
            SetPageActive(false);
            pending.SetResult(Page(900, 1, "0"));
            layout();
            check(started && observed.IsCancellationRequested && session.Entries.Count == 49 && !session.Busy,
                "Leaving Shows cancels pending automatic pagination without accepting late cards");
        }
        finally
        {
            StartupProbe.ShowPages = null;
            ScrollTop();
            if (!Active) SetPageActive(true);
            groups.SelectedIndex = 0;
            Mode(false, false);
            ScrollTop();
            layout();
        }
    }
}
