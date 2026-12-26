using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Desktop48.Members;

namespace Desktop48;

internal sealed partial class FeedView
{
    private IReadOnlyList<Member>? selectorFixture;

    // Exercise a 20-entry server page with actual panel measurements, resize
    // notifications, delayed completions and a date overlapping both midnights.
    internal void CheckReplayPaging(Action<bool,string> check, Action layout, Action<string> save,
        Action<int,int> resize)
    {
        if (!StartupProbe.Active || StartupProbe.Preview || !Active || shows || !replay || external)
            throw new InvalidOperationException("The isolated member replay tab is required.");
        var original = StartupProbe.MemberPages;
        var scroll = Scroller ?? throw new InvalidOperationException("Replay viewport not found");
        const string second = "1687012241973256638", third = "1687012241973256637", fourth = "1687012241973256636";
        var requests = new List<(FeedQuery Query, string Cursor)>();
        var delayed = new TaskCompletionSource<PageResult>();
        CancellationToken pending = default;
        var selectedDay = DateTime.Today.AddDays(-1);
        long start = new DateTimeOffset(selectedDay).ToUnixTimeMilliseconds();
        long end = new DateTimeOffset(selectedDay.AddDays(1)).ToUnixTimeMilliseconds();
        string[] names = ["林晚晴","许知夏","唐小满","顾南乔","陆心悦","陈语桐","江初宁","苏澄","周星雨","孟晴"];
        string[] titles = ["排练室的午后","一起看日落","今天的好消息","聊聊新公演","晚安电台","给大家唱首歌","日常分享"];
        Broadcast Replay(int number, long time) => new("video-"+number, titles[number%titles.Length],
            "SNH48-" + names[number%names.Length], (8100+number%names.Length).ToString(), "", "",
            "回放", "00:36:42", time, false, false, false, false, "SNH48");
        PageResult Page(int first, int count, string next) => new(Enumerable.Range(first, count)
            .Select(i => Replay(i, end - i * 600000L)).ToArray(), next);

        int thirdAttempts = 0;
        bool twoPagesOnly = true;
        Task<PageResult> Read(FeedQuery q, string cursor, CancellationToken token)
        {
            requests.Add((q,cursor));
            if (q.Day != null)
            {
                return Task.FromResult(cursor == "0" ? new PageResult([Replay(1, end), Replay(2, end-1)], second) :
                    new PageResult([Replay(3, start), Replay(4, start-1)], third));
            }
            if (cursor == "0") return Task.FromResult(Page(1,20,second));
            if (cursor == second) return Task.FromResult(Page(21,20,twoPagesOnly ? "0" : third));
            if (cursor == third && ++thirdAttempts == 2)
                return Task.FromException<PageResult>(new IOException("Replay connection interrupted"));
            if (cursor == third && thirdAttempts > 2) return Task.FromResult(Page(40,21,fourth));
            pending = token;
            return delayed.Task;
        }

        StartupProbe.MemberPages = Read;
        try
        {
            ScrollTop();
            Refresh();
            layout();
            check(columns == 4 && requests.Count == 1 && history.Entries.Count == 20 &&
                scroll.Extent.Height > scroll.Viewport.Height && !pageAction.IsVisible,
                "Narrow member replay view keeps one complete page until the reader nears the bottom");

            var first = history.Filter("SNH48", false, 1);
            _ = history.Filter("  snh48  ", false, 1);
            int reused = 0;
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1024; i++)
                if (ReferenceEquals(first, history.Filter("  snh48  ", false, 1))) reused++;
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            check(first.Length == 20 && reused == 1024 && allocated == 0,
                $"Repeated replay filters reused {reused}/1024 arrays with {allocated} managed bytes allocated");
            bool emptyGroup = history.Filter("SNH48", false, 2).Length == 0;
            bool emptyText = history.Filter("not-in-replays", false, 1).Length == 0;
            check(emptyGroup && emptyText && !ReferenceEquals(first, history.Filter("SNH48", false, 1)),
                "Group and text changes replace the one cached replay filter");

            const string picked = "8102";
            var initial = history.Filter("", false, 0);
            try
            {
                MemberFlags.ToggleLocalFollow(picked);
                var prioritised = history.Filter("", false, 0);
                var only = history.Filter("", true, 0);
                MemberFlags.ToggleBlock(picked);
                bool hidden = history.Filter("", true, 0).Length == 0;
                var blocked = history.Filter("", false, 0);
                check(!ReferenceEquals(initial, prioritised) && prioritised.Take(2).Select(x => x.Id).SequenceEqual(["video-2","video-12"]) &&
                    only.Length == 2 && hidden && blocked.Length == 18 && blocked.All(x => x.HostId != picked),
                    "Follow, only-following and block changes invalidate replay ranking and retain server order");
            }
            finally
            {
                if (MemberFlags.IsBlocked(picked)) MemberFlags.ToggleBlock(picked);
                if (MemberFlags.IsLocalFollowed(picked)) MemberFlags.ToggleLocalFollow(picked);
            }
            var restored = history.Filter("", false, 0);
            MemberFlags.AccountChanged(); // Run the actual invalidation handler without a login.
            var current = history.Filter("", false, 0);
            check(!ReferenceEquals(restored, current) && current.SequenceEqual(initial) && requests.Count == 1,
                "An account change drops the cached ranking without reloading replay pages");
            resize(2560,1440);
            layout();
            save("Replay-wide");
            var tiles = rows.GetVisualDescendants().OfType<FeedCard>().ToArray();
            check(columns == 10 && rows.Bounds.Width is >= 2506 and <= 2510 && tiles.Length >= 10 &&
                tiles.All(c => c.Bounds.Width is >= 235 and <= 238) &&
                Math.Abs(tiles[1].Bounds.Left - tiles[0].Bounds.Right - 16) < 1 &&
                requests.Count == 2 && requests[0].Cursor == "0" && requests[1].Cursor == second &&
                history.Entries.Count == 40 && scroll.Extent.Height >= scroll.Viewport.Height - 12 &&
                !pageAction.IsVisible && scroll.Offset.Y < 1,
                $"2560x1440 replays automatically fill ten columns of 236px cards and 16px gutters with 20 + 20 entries. " +
                $"Grid {rows.Bounds.Width} / {columns}, {tiles.Length} cards, heights {scroll.Extent.Height}/{scroll.Viewport.Height}, offset {scroll.Offset.Y}, requests {requests.Count}, more {pageAction.IsVisible}");
            var appended = history.Filter("", false, 0);
            check(current.Length == 20 && appended.Length == 40 && appended.SequenceEqual(history.Entries),
                "Appending replays replaces the cached result without modifying earlier arrays");
            resize(2560,1392);
            layout();
            save("Replay-maximized");
            check(columns == 10 && Columns(rows.Bounds.Width,true) == 7 && CardGap(rows.Bounds.Width,true) == 20 &&
                history.Entries.Count == 40 &&
                scroll.Extent.Height > scroll.Viewport.Height && requests.Count == 2,
                "Maximized 2560x1392 maintains replay and stage poster sizing without a duplicate page request");
            // A shorter viewport makes the third page eligible only on scroll.
            twoPagesOnly = false;
            resize(2560,1080);
            layout();
            requests.Clear();
            Refresh();
            layout();
            binding = true;
            search.Text = "not-a-replay";
            layout();
            binding = false;
            Paint();
            layout();
            check(lines.Count == 0 && requests.Count == 2 && !history.Busy,
                "An empty local replay search cannot auto-fetch the rest of the archive");
            binding = true;
            search.Clear();
            Paint();
            layout();
            binding = false;

            scroll.ScrollToEnd();
            layout();
            layout();
            check(requests.Count == 3 && history.Appending && requests[^1].Cursor == third,
                "Repeated near-bottom events coalesce into one member replay request");
            followed.IsChecked = true;
            layout();
            delayed.SetResult(Page(750,1,"0"));
            layout();
            check(pending.IsCancellationRequested && requests.Count == 3 && !history.Busy &&
                lines.Count == 0 && history.Entries.Count == 40 && history.Next == third,
                "Only-following stops a pending page without fetching all replays for an empty local result");
            followed.IsChecked = false;
            layout();
            scroll.ScrollToEnd();
            layout();
            layout();
            double previous = scroll.Offset.Y;
            check(requests.Count == 4 && history.AppendFailed && history.Next == third &&
                history.Entries.Count == 40 && pageAction.IsEffectivelyVisible && previous > 0,
                "A failed automatic member page keeps the cursor, existing cards, and an explicit retry");
            pageAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            layout();
            check(requests.Count == 5 && !history.Busy && !history.AppendFailed && !pageAction.IsVisible &&
                history.Entries.Count == 60 && history.Entries.DistinctBy(x => x.Id).Count() == 60 &&
                Math.Abs(scroll.Offset.Y - previous) < 2,
                "Member replay retry deduplicates the overlap without moving the reader");
            SetPageActive(false);
            layout();
            selectorFixture = [new Member { Name = "林晚晴", UserId = "8100", GroupId = "10",
                TeamId = "12", Team = "SII", Group = "SNH48" }];
            SetPageActive(true);
            layout();
            check(requests.Count == 5 && Math.Abs(scroll.Offset.Y - previous) < 2 && history.Entries.Count == 60,
                "Returning to a paged replay grid restores the current viewport without resetting the cursor");

            var initialOptions = member!.ItemsSource;
            SetPageActive(false);
            scroll.Offset = default;
            SetPageActive(true);
            bool immediate = Math.Abs(scroll.Offset.Y - previous) < 2;
            ScrollTop();
            layout();
            check(immediate && scroll.Offset.Y < 1 && ReferenceEquals(initialOptions, member.ItemsSource) &&
                member.ItemCount == 3 && requests.Count == 5,
                "Returning reuses the directory selector and restores before paint without overriding a later scroll-to-top");
            selectorFixture = [.. selectorFixture, new Member { Name = "许知夏", UserId = "8101", GroupId = "11" }];
            Populate();
            check(!ReferenceEquals(initialOptions, member.ItemsSource) && member.ItemCount == 4 && requests.Count == 5,
                "A refreshed member snapshot rebuilds only the selector, without refetching the replay list");

            delayed = new();
            scroll.ScrollToEnd();
            layout();
            bool loading = history.Appending && requests[^1].Cursor == fourth;
            groups.SelectedIndex = 1;
            layout();
            delayed.SetResult(Page(900,1,"0"));
            layout();
            check(loading && pending.IsCancellationRequested && history.Entries.Count == 40 &&
                requests[^1] == (new FeedQuery(false,true,10),second) && scroll.Offset.Y < 1,
                "A change of replay group cancels the outgoing page, ignores its late response and fills the new group");
            check(member.ItemCount == 3 && member.SelectedIndex == 0, "Group changes invalidate the previous selector");
            selectorFixture = null;
            member!.ItemsSource = new[] { Any, new Choice("Team SII","0","12"), new Choice(names[0],"8100") };
            member.SelectedIndex = 1;
            layout();
            check(requests[^1] == (new FeedQuery(false,true,10,Team:"12"),second),
                "Member replay pages retain the selected team and group");
            member.SelectedIndex = 2;
            layout();
            check(requests[^1] == (new FeedQuery(false,true,10,"8100"),second),
                "Member replay pages retain the selected individual and group");
            day!.SelectedDate = selectedDay;
            layout();
            var dateQuery = new FeedQuery(false,true,10,"8100",selectedDay);
            check(requests[^2] == (dateQuery,"0") && requests[^1] == (dateQuery,second) &&
                history.Entries.Select(x => x.Time).SequenceEqual([end-1,start]) && !history.CanAppend,
                "Replay pages include the selected midnight, exclude next midnight and stop at the previous day");

            // A broken server can advance cursors indefinitely without new IDs.
            int repeated = 0;
            StartupProbe.MemberPages = (_,_,_) => Task.FromResult(Page(1,1,(++repeated).ToString()));
            day.SelectedDate = null;
            layout();
            layout();
            check(repeated == 4 && history.Entries.Count == 1 && !history.CanAppend,
                "Three duplicate-only member pages end automatic pagination even with changing cursors");
            var delayedRefresh = new TaskCompletionSource<PageResult>();
            int refreshes = 0;
            StartupProbe.MemberPages = (_,_,ct) =>
            {
                refreshes++;
                pending = ct;
                return delayedRefresh.Task;
            };
            Refresh();
            Refresh();
            SetPageActive(false);
            delayedRefresh.SetResult(Page(951, 2, "0"));
            SetPageActive(true);
            layout();
            check(refreshes == 1 && pending.IsCancellationRequested && history.Entries is [{ Id:"video-1" }],
                "Identical pending refreshes coalesce and a late result cannot replace the restored replay page");
        }
        finally
        {
            StartupProbe.MemberPages = original;
            selectorFixture = null;
            binding = true;
            followed.IsChecked = false;
            groups.SelectedIndex = 0;
            member!.ItemsSource = new[] { Any };
            member.SelectedIndex = 0;
            day!.SelectedDate = null;
            search.Clear();
            binding = false;
            resize(980,570);
            if (!Active) SetPageActive(true);
            ScrollTop();
            Refresh();
            layout();
        }
    }
}
