using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Desktop48.Media;
using Desktop48.Members;

namespace Desktop48;

internal sealed partial class FeedView
{
    internal void CheckLiveIdle(Action<bool,string> check, Action layout, Action<string> save, Action<int,int> resize)
    {
        if (!StartupProbe.Active || StartupProbe.Preview || shows || replay || external || !Active)
            throw new InvalidOperationException("The offline member feed is required.");
        var schedule = StartupProbe.ShowPages;
        var members = StartupProbe.MemberPages;
        var blank = new PageResult([], "0");
        var liveResult = Task.FromResult(blank);
        var delayed = new TaskCompletionSource<PageResult>();
        CancellationToken requested = default;
        bool hold = false;
        int calls = 0;
        long today = new DateTimeOffset(DateTime.Today.AddHours(18)).ToUnixTimeMilliseconds();
        string[] groups = ["SNH48 Team SII","GNZ48 Team G","BEJ48 Team B","SNH48 Team X"];
        string[] titles = ["《星光派对》剧场公演","《沿海公路》周末公演","《晚风》特别场","《花与海》剧场公演"];
        string[] hosts = ["林晚晴","许知夏","唐小满","顾南乔","陆心悦"];
        string[] captions = ["一起看日落","排练结束啦","聊聊新公演","晚安电台","今天的好消息"];
        var showsPage = new PageResult(Enumerable.Range(0,9).Select(i =>
            new Broadcast("stage-"+i, titles[i%4], groups[i%4],"","","", i==0 ? "直播中" : "未开始", "",
                today+(i==8 ? -86400000L : i*1800000L), true, i==0, i!=0, false, groups[i%4])).ToArray(), "0");
        var replaysPage = new PageResult(Enumerable.Range(0,20).Select(i =>
            new Broadcast("replay-"+i, captions[i%5], hosts[i%5], (8200+i).ToString(), "", "", "回放", "26:40",
                today-86400000L-i*3600000L, false, false, false, false, "SNH48")).ToArray(), "0");
        StartupProbe.MemberPages = (q,_,_) => q.Replay ? Task.FromResult(replaysPage) : liveResult;
        StartupProbe.ShowPages = (_,_,ct) =>
        {
            calls++;
            requested = ct;
            return hold ? delayed.Task : Task.FromResult(showsPage);
        };
        FeedCard[] Cards() => idle?.Scroll.GetVisualDescendants().OfType<FeedCard>().ToArray() ?? [];
        try
        {
            Refresh();
            save("Live-idle");
            check(idle?.Head is { IsEffectivelyVisible:true, Bounds.Width:>150 } && !skeleton.IsVisible &&
                timer.Interval.TotalSeconds == 120 && calls == 1 &&
                Cards().Select(x => x.EntryId).SequenceEqual(["stage-0","stage-1","stage-2","stage-3",
                    "replay-0","replay-1","replay-2","replay-3","replay-4"]) &&
                Cards().All(x => x.Bounds.Width > 150 && x.Bounds.Height > 130),
                "A successful empty live feed displays today's first four shows and five recent replays");
            var selected = new[] { "8201", "8207", "8209", "8214" };
            try
            {
                foreach (var id in selected) MemberFlags.ToggleLocalFollow(id);
                resize(2560,1392);
                save("Live-idle-maximized");
                var cards = Cards();
                var stages = cards.Where(c => c.EntryId.StartsWith("stage-")).ToArray();
                var records = cards.Where(c => c.EntryId.StartsWith("replay-")).ToArray();
                bool Fits(FeedCard[] row) => row.Length>0 && row[0].TranslatePoint(default,this) is { X: >= -1 and <= 1 } &&
                    row[^1].TranslatePoint(new Avalonia.Point(row[^1].Bounds.Width,0),this) is { } right &&
                    Math.Abs(right.X - Bounds.Width) < 2;
                check(stages.Length == 7 && records.Length == 20 && cards.DistinctBy(x=>x.EntryId).Count()==27 &&
                    records.Take(4).Select(x=>x.EntryId).SequenceEqual(["replay-1","replay-7","replay-9","replay-14"]) &&
                    calls == 1, "A maximized idle page fills seven show slots and twenty replay slots with four favorites first, without a refetch");
                check(idle?.Head is { } head && Math.Abs(head.TranslatePoint(new Avalonia.Point(head.Bounds.Width/2,0),this)!.Value.X - Bounds.Width/2) < 2 &&
                    Fits(stages) && Fits(records.Take(10).ToArray()) && Fits(records.Skip(10).ToArray()),
                    "The idle status is centered on the window, with both edges of each full row aligned to the toolbar");
                foreach (var (w,h) in new[] { (1920,1040), (1366,720), (980,570), (2560,1392) })
                {
                    resize(w,h);
                    layout();
                    var indicator = idle!.Head;
                    double left = indicator.TranslatePoint(default,top)!.Value.X;
                    double right = left + indicator.Bounds.Width;
                    check(left >= top.Children[0].Bounds.Right && right <= top.Bounds.Width &&
                        (right <= filters.Bounds.Left || indicator.Bounds.Bottom <= filters.Bounds.Top) &&
                        calls == 1 && Cards().All(card => card.Bounds.Width > 170 &&
                            card.TranslatePoint(default,this) is { } point && point.X >= 0 &&
                            point.X + card.Bounds.Width <= Bounds.Width+1),
                        $"At {w}x{h} idle status does not overlap the tabs or search, with no clipped cards or extra schedule load");
                    if (w==980) save("Live-idle-minimum");
                }
            }
            finally
            {
                foreach (var id in selected) MemberFlags.ToggleLocalFollow(id);
                resize(1220,760);
                layout();
            }
            idle?.RenderBili(Enumerable.Range(1,6).Select(i => new BiliView.Room(90000+i, titles[i%4], "",
                Ui.L("直播中"), true, groups[i%4])).ToArray());
            save("Live-idle-bili");
            check(idle?.Scroll.GetVisualDescendants().OfType<Button>().Count(b => b.Name == "IdleBiliRoom") == 5,
                "Signed-in preview is limited to five Bilibili rooms");
            var previous = idle;
            var checking = new TaskCompletionSource<PageResult>();
            liveResult = checking.Task;
            Refresh();
            layout();
            check(idle == previous && live.Busy && !skeleton.IsVisible && calls == 1,
                "Polling keeps the previous previews visible without duplicate requests");
            checking.SetException(new IOException("Offline live list failed"));
            layout();
            check(idle == null && live.Error.Length > 0 && retry.IsEffectivelyVisible &&
                empty.Text == live.Error && calls == 1, "A failed poll shows retry, never an empty broadcast list");

            liveResult = Task.FromResult(blank);
            followed.IsChecked = true;
            Refresh();
            layout();
            check(idle == null && retry.IsEffectivelyVisible && calls == 1 && empty.Text == Ui.L("没有符合条件的场次"),
                "Only-following and search filters cannot trigger idle recommendations");
            hold = true;
            followed.IsChecked = false;
            layout();
            check(idle != null && Cards().Length == 5 && calls == 2,
                "Slow schedule requests do not delay replay cards");
            SetPageActive(false);
            check(requested.IsCancellationRequested && idle == null && !timer.IsEnabled,
                "Leaving the live tab cancels in-flight previews and stops polling");
            delayed.SetResult(showsPage);
            layout();
            check(idle == null && !Active, "A late preview cannot repopulate a parked page");
            hold = false;
            SetPageActive(true);
            layout();
            check(idle != null && calls == 3 && Cards().Length == 9,
                "Returning to an idle feed restores all preview sections");
            StartupProbe.MemberPages = members;
            Refresh();
            layout();
            check(idle == null && timer.Interval.TotalSeconds == 45 && rows.IsEffectivelyVisible && lines.Count > 0 &&
                waitingSince == default && requested.IsCancellationRequested,
                "The next member stream restores the regular feed and its normal refresh cadence");
        }
        finally
        {
            StartupProbe.ShowPages = schedule;
            StartupProbe.MemberPages = members;
            if (!Active) SetPageActive(true);
            if (followed.IsChecked == true) followed.IsChecked = false;
            if (idle != null || live.Error.Length > 0 || live.Entries.Count == 0) Refresh();
            layout();
        }
    }
}
