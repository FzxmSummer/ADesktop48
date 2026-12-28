using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desktop48.Media;
using Desktop48.Members;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class FeedView
{
    private LiveIdle? idle;
    private DateTime waitingSince;
    // Live and stage pages share sign-in, logout and in-memory-only sessions.
    private static readonly Lazy<BiliAccount> Session=new(()=>new BiliAccount());
    private BiliAccount BiliSession => Session.Value;

    private bool UpdateLiveIdle()
    {
        // Only a successfully loaded, genuinely empty member feed qualifies.
        // A soft refresh keeps existing previews in place until the response arrives.
        if (shows || replay) return false;
        if (live.Entries.Count > 0) waitingSince = default;
        if (Filtered || live.Entries.Count > 0 || live.Error.Length != 0 ||
            live.Updated == default || (live.Busy && idle == null))
        {
            CloseIdle();
            return false;
        }
        if (idle == null)
        {
            if (waitingSince == default) waitingSince = live.Updated;
            idle = new LiveIdle(this, lifetime!.Token);
            timer.Interval = TimeSpan.FromSeconds(120);
            rows.IsVisible = status.IsVisible = false;
            Grid.SetColumn(idle.Head, 1);
            top.Children.Add(idle.Head);
            board.Children.Add(idle.Scroll);
            FitFilters(Bounds.Width);
            idle.Clock(hostWindow?.IsActive == true);
        }
        idle.Update();
        return true;
    }

    private void CloseIdle()
    {
        if (idle == null) return;
        var previous = idle;
        idle = null;
        previous.Dispose();
        top.Children.Remove(previous.Head);
        board.Children.Remove(previous.Scroll);
        timer.Interval = TimeSpan.FromSeconds(45);
        rows.IsVisible = status.IsVisible = true;
        FitFilters(Bounds.Width);
    }

    private sealed class LiveIdle : IDisposable
    {
        private readonly FeedView owner;
        private readonly CancellationTokenSource active;
        private CancellationTokenSource? loading;
        private readonly DispatcherTimer clock = new() { Interval = TimeSpan.FromSeconds(30) };
        private readonly TextBlock summary = Label("", 11, Muted);
        private readonly TextBlock waited = Label("", 12, Accent, true);
        private readonly TextBlock last = Label("", 11, Muted);
        private readonly TextBlock hint = Label("", 14, Muted);
        private readonly StackPanel stages = new(), replays = new(), bili = new();
        private Broadcast[] replayData = [], showData = [];
        private BiliView.Room[] biliData = [];
        private string showTitle = "";
        private int showSlots = 4, replaySlots = 5, replayRows = 1;
        private DateTime checkedAt;
        private long opening;
        internal readonly Border Head;
        internal readonly ScrollViewer Scroll;
        internal CancellationToken Token => active.Token;
        private static string L(string zh, string en) => Appearance.English ? en : zh;

        internal LiveIdle(FeedView owner, CancellationToken ct)
        {
            this.owner = owner;
            active = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var dot = new Border
            {
                Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Margin = new Thickness(5),
                Background = Brush.Parse("#ED4676"), BoxShadow = BoxShadows.Parse("0 0 0 4 #26ED4676")
            };
            var title = Label(L("当前没有成员直播", "No members live right now"), 13, Ink, true);
            last.HorizontalAlignment = waited.HorizontalAlignment = HorizontalAlignment.Right;
            var meta = new Border
            {
                BorderBrush = DividerBrush, BorderThickness = new Thickness(1,0,0,0),
                Padding = new Thickness(13,0,0,0), Child = Column(waited, last)
            };
            Head = new Border
            {
                Child = Row("Auto,*,Auto", dot, Column(title,summary), meta),
                Padding = new Thickness(14,5), CornerRadius = new CornerRadius(28),
                BorderBrush = DividerBrush, BorderThickness = new Thickness(1), Background = Skin.Surface,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
                MaxWidth = Appearance.English ? 389 : 335, ClipToBounds = true,
                BoxShadow = BoxShadows.Parse("0 3 9 0 #0D6556AE")
            };
            // Keep the two-line summary usable at minimum width. Full timing is
            // available on hover even if the space between the two toolbars is narrow.
            meta.IsVisible = false;
            Head.SizeChanged += (_, e) => meta.IsVisible = e.NewSize.Width >= (Appearance.English ? 346 : 292);
            hint.HorizontalAlignment = HorizontalAlignment.Center;
            hint.Margin = new Thickness(0,28);
            var sections = new StackPanel
            {
                Spacing = 16, Margin = new Thickness(0,0,0,12),
                Children = { bili, stages, replays, hint }
            };
            Scroll = new ScrollViewer { Content = sections };
            Scroll.SizeChanged += (_, e) => Fit(e.NewSize);
            owner.top.SizeChanged += OnToolbarSize;
            owner.filters.SizeChanged += OnToolbarSize;
            CenterHeader();
            stages.IsVisible = replays.IsVisible = bili.IsVisible = false;
            clock.Tick += (_, _) => Header();
            MemberFlags.Changed += RenderReplays;
        }

        private void OnToolbarSize(object? sender, SizeChangedEventArgs args) => CenterHeader();

        private void CenterHeader()
        {
            // The filters are wider than the tabs. Only use the full toolbar's center when
            // neither group can overlap the status. Otherwise stay between the two groups.
            bool full = owner.top.Bounds.Width >= Head.MaxWidth + 2 * Math.Max(
                owner.filters.Bounds.Width, owner.top.ColumnDefinitions[0].ActualWidth) + 40;
            Grid.SetColumn(Head, full ? 0 : 1);
            Grid.SetColumnSpan(Head, full ? 3 : 1);
        }

        private void Fit(Size size)
        {
            if (size.Width <= 0 || size.Height <= 0 || active.IsCancellationRequested) return;
            int shows = Columns(size.Width, true), records = Columns(size.Width, false);
            // Preserve the original four/five preview density for small windows.
            // Reflow only at a column breakpoint. All items are already in memory.
            int lines = size.Height >= 1070 && records >= 7 ? 2 : 1;
            if (showSlots != shows) { showSlots = shows; RenderShows(); }
            if (records != replaySlots || lines != replayRows)
            {
                replaySlots = records;
                replayRows = lines;
                RenderReplays();
                if (biliData.Length > 0) RenderBili(biliData);
            }
        }

        internal void Clock(bool running)
        {
            clock.IsEnabled = running;
            if (running) Header();
        }

        internal void Header()
        {
            var minutes = Math.Max(0,(int)(DateTime.Now - owner.waitingSince).TotalMinutes);
            waited.Text = minutes == 0 ? L("刚刚开始等待","Just started waiting") :
                L($"已等待 {minutes} 分钟",$"Waiting {minutes} min");
            last.Text = L($"上次检查 {owner.live.Updated:HH:mm}", $"Checked {owner.live.Updated:HH:mm}");
            summary.Text = owner.live.Busy ? L("正在检查开播…","Checking for live streams…") :
                AppState.Settings.AutoRefresh ? L("每 120 秒自动检查开播","Checking every 120 seconds") :
                L("自动刷新已关闭，按 F5 检查","Auto-refresh off · F5 to check");
            ToolTip.SetTip(Head, $"{summary.Text}\n{waited.Text} · {last.Text}");
        }

        internal void Report(string text)
        {
            summary.Text = text;
            ToolTip.SetTip(Head, text);
        }

        internal void Update()
        {
            Header();
            if (owner.live.Busy || checkedAt == owner.live.Updated) return;
            checkedAt = owner.live.Updated;
            loading?.Cancel();
            loading?.Dispose();
            loading = CancellationTokenSource.CreateLinkedTokenSource(active.Token);
            var ct = loading.Token;
            SetHint(L("正在查找近期场次…", "Looking for recent broadcasts…"));
            _ = PreviewAsync(ct);
        }

        private void SetHint(string message)
        {
            hint.Text = message;
            hint.IsVisible = !bili.IsVisible && !stages.IsVisible && !replays.IsVisible;
        }

        private async Task PreviewAsync(CancellationToken ct)
        {
            // These are independent sections. One slow or unavailable service
            // cannot delay a successful sibling or invalidate the live list.
            async Task<bool> Attempt(Func<CancellationToken,Task> read)
            {
                try { await read(ct); return true; }
                catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
            }
            var shows = Attempt(LoadShows);
            var records = Attempt(LoadReplays);
            var rooms = Attempt(LoadBili);
            await Task.WhenAll(shows, records, rooms);
            if (ct.IsCancellationRequested) return;
            SetHint(shows.Result && records.Result
                ? L("近期没有可看的场次，稍后再来看看吧", "No recent broadcasts yet. Check back later.")
                : L("暂时无法加载推荐，按 F5 重试", "Could not load previews. Press F5 to retry."));
        }

        private static Task<PageResult> Read(FeedQuery query, string cursor, CancellationToken ct) =>
            StartupProbe.Active ? StartupProbe.SamplePage(query, cursor, ct) : query.ReadAsync(cursor,ct);

        private async Task LoadShows(CancellationToken ct)
        {
            var page = await Read(new(true,false), "0", ct);
            ct.ThrowIfCancellationRequested();
            var all = page.Items.DistinctBy(x => x.Id).OrderBy(x => x.Time).ToArray();
            long start = new DateTimeOffset(DateTime.Today).ToUnixTimeMilliseconds();
            long end = new DateTimeOffset(DateTime.Today.AddDays(1)).ToUnixTimeMilliseconds();
            var today = all.Where(x => x.Time >= start && x.Time < end).ToArray();
            showTitle = today.Length > 0 ? L($"今日公演 · {today.Length} 场", $"Today's shows · {today.Length}") :
                L("近期公演", "Upcoming shows");
            showData = today.Length > 0 ? today : all;
            RenderShows();
        }

        private void RenderShows()
        {
            if (showData.Length == 0) { stages.Children.Clear(); stages.IsVisible = false; return; }
            Render(stages, Glyph.Mic, showTitle, () => AppState.Main.ShowPage("Shows"),
                showData.Take(showSlots), true, showSlots);
        }

        private async Task LoadReplays(CancellationToken ct)
        {
            if (!StartupProbe.Active && !MemberFlags.PocketReady)
            {
                try { await MemberFlags.RefreshAsync(ct); }
                catch (Exception ex) when (ex is not OutOfMemoryException) { ct.ThrowIfCancellationRequested(); }
            }
            bool preferFollowed = MemberFlags.LocalFollowIds.Length + MemberFlags.PocketFollowIds.Length > 0;
            var data = new List<Broadcast>();
            var ids = new HashSet<string>();
            var cursors = new HashSet<string>();
            string cursor = "0";
            int matches = 0;
            for (int i = 0; i < 5 && cursors.Add(cursor); i++)
            {
                PageResult page;
                try { page = await Read(new(false,true), cursor, ct); }
                catch (Exception ex) when (i > 0 && ex is not OutOfMemoryException) { break; }
                ct.ThrowIfCancellationRequested();
                foreach (var item in page.Items)
                {
                    if (!ids.Add(item.Id)) continue;
                    data.Add(item);
                    if (!MemberFlags.IsBlocked(item.HostId) && MemberFlags.IsFollowed(item.HostId)) matches++;
                }
                cursor = page.Next;
                if (!preferFollowed || matches >= 5 || page.Items.Count == 0 || cursor == "0") break;
            }
            ct.ThrowIfCancellationRequested();
            replayData = data.OrderByDescending(x => x.Time).ToArray();
            RenderReplays();
        }

        private void RenderReplays()
        {
            var visible = replayData.Where(x => !MemberFlags.IsBlocked(x.HostId)).ToArray();
            int limit = replaySlots * replayRows;
            var favorites = visible.Where(x => MemberFlags.IsFollowed(x.HostId)).Take(limit).ToArray();
            var items = favorites.Length == 0 ? visible.Take(limit).ToArray() : favorites;
            var label = favorites.Length > 0 ? L("看看回放 · 你关注的成员", "Replays from members you follow")
                : L("看看回放", "Recent replays");
            if (replaySlots > 5 && favorites.Length > 0 && items.Length < limit)
            {
                // Use the remaining space for recent replays already in the response.
                // Keep a distinct caption so they are never labelled as followed.
                items = favorites.Concat(visible.Where(x => !MemberFlags.IsFollowed(x.HostId))).Take(limit).ToArray();
                if (items.Length > favorites.Length)
                    label = L("看看回放 · 关注优先", "Recent replays · Following first");
            }
            Render(replays, Glyph.VideoClip, label, () => owner.Mode(true,false), items, false, replaySlots);
        }

        private void Render(StackPanel panel, Glyph icon, string label, Action more, IEnumerable<Broadcast> items, bool show, int columns)
        {
            var rows = new StackPanel { Spacing = CardGap(Scroll.Bounds.Width, show) };
            foreach (var group in items.Chunk(columns))
            {
                var cards = new CardRow(columns, show);
                foreach (var item in group) cards.Children.Add(new FeedCard(item, owner.Resolve, owner.ShowMenu));
                rows.Children.Add(cards);
            }
            Section(panel, icon, label, more, rows);
        }

        private void Section(StackPanel section, Glyph icon, string title, Action more, Panel cards)
        {
            section.Children.Clear();
            if (!(section.IsVisible = cards.Children.Count > 0)) return;
            hint.IsVisible = false;
            var link = ActionButton("", more);
            link.Classes.Add("cover");
            link.Padding = new Thickness(8,6);
            link.Content = Row("Auto,Auto", Label(L("查看全部","View all"), 13, Accent), Symbol(Glyph.ChevronRight, 14));
            Caption.Describe(link, L("查看全部","View all") + " · " + title);
            section.Spacing = 7;
            section.Children.Add(Row("Auto,*,Auto", section==bili ? AboutIcons.BiliMark(20,Avalonia.Media.Brush.Parse("#00A1D6")) : Symbol(icon, 20), Label(title, 17, Ink, true), link));
            section.Children.Add(cards);
        }

        private async Task LoadBili(CancellationToken ct)
        {
            if (StartupProbe.Active || !owner.BiliSession.SignedIn) return;
            try
            {
                var rooms = await owner.BiliSession.Followed(false, ct);
                ct.ThrowIfCancellationRequested();
                RenderBili(rooms);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!ct.IsCancellationRequested) bili.IsVisible = false;
            }
        }

        internal void RenderBili(BiliView.Room[] rooms)
        {
            biliData = rooms;
            int minSlots = Math.Max(1, (int)Math.Ceiling(Scroll.Bounds.Width / 440));
            int slots = Math.Min(replaySlots, Math.Max(minSlots, rooms.Length));
            var strip = new Grid { ColumnSpacing = 12 };
            for (int i=0; i<slots; ++i) strip.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            foreach (var room in rooms.Where(x => x.Live).Take(slots))
            {
                var name = room.Group;
                var tile = Tile(Row("Auto,*", Portrait(room.Avatar, System.Globalization.StringInfo.GetNextTextElement(name), 35),
                    Column(Label(name, 14, Ink, true), Label(room.Title, 12, Muted))), () => Play(room));
                tile.Name = "IdleBiliRoom";
                Caption.Describe(tile, $"{name} · {room.Title}");
                Grid.SetColumn(tile,strip.Children.Count);
                strip.Children.Add(tile);
            }
            Section(bili, Glyph.Live, L($"Bilibili 正在直播 · {rooms.Length} 个", $"Live on Bilibili · {rooms.Length}"),
                () => { owner.Mode(false,true); owner.other?.ShowFollowing(); }, strip);
        }

        private async void Play(BiliView.Room room)
        {
            if (StartupProbe.Active || opening == room.Id || owner.idle != this) return;
            var ct = active.Token;
            opening = room.Id;
            Report(Ui.L("正在获取播放地址…"));
            try
            {
                var playback = await BiliPlayback.ResolveAsync(room,owner.BiliSession,ct);
                if (ct.IsCancellationRequested || opening != room.Id) return;
                if (!playback.Room.Live) Report(playback.Room.Status);
                else { Header(); playback.Play(); }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!ct.IsCancellationRequested && opening == room.Id)
                    Report(ex is BiliLiveApi.Problem ? ex.Message : BiliLiveApi.ConnectionError);
            }
            finally { if (opening == room.Id) opening = 0; }
        }

        public void Dispose()
        {
            clock.Stop();
            owner.top.SizeChanged -= OnToolbarSize;
            owner.filters.SizeChanged -= OnToolbarSize;
            MemberFlags.Changed -= RenderReplays;
            active.Cancel();
            loading?.Dispose();
            active.Dispose();
        }
    }
}
