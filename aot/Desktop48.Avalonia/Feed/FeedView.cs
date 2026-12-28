using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Media;
using Desktop48.Members;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class FeedView : UserControl
{
    private sealed record Choice(string Name, string Id, string Team = "0")
    {
        public override string ToString() => Name;
    }
    private sealed record Line(Broadcast[] Data, int Columns, bool[] Following);
    private static readonly Choice Any = new(Ui.L("全部成员"),"0");
    private readonly bool shows;
    private readonly FeedSession live = new(), history = new();
    private FeedSession session => replay ? history : live;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(45) };
    private Window? hostWindow;
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(135) };
    private readonly ComboBox groups = new() { Width = 123, ItemsSource = FeedQuery.GroupNames.Select(Ui.L).ToArray(), SelectedIndex = 0 };
    private readonly CheckBox followed = new() { Content = Ui.L("仅关注"), VerticalAlignment = VerticalAlignment.Center };
    private ComboBox? member;
    private CalendarDatePicker? day;
    private readonly TextBox search;
    private readonly TextBlock status = Label("", 12, Muted);
    private readonly TextBlock empty = Label("", 15, Muted);
    private readonly LoadingSurface skeleton;
    private readonly ContentControl content = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    private readonly ListBox rows;
    private ObservableCollection<Line> lines = [];
    private readonly Grid board, top;
    private readonly StackPanel filters = new() { Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center };
    private readonly FeedTabs tabs;
    private readonly Button pageAction, retry, reload;
    private bool pagingQueued;
    private bool replay, external, binding;
    private int columns = 5, population, navigation;
    private WeakReference<IReadOnlyList<Member>>? choiceDirectory;
    private int choiceGroup;
    private List<Choice>? choices;
    private Vector? deferredOffset;
    private BiliView? other;
    private CancellationTokenSource? lifetime;
    private FeedQuery? lastLive, lastReplay;
    private readonly Vector[] offsets = new Vector[2];
    private ScrollViewer? Scroller => rows.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    internal FeedView(bool show = false, Action<int>? switchFeed = null)
    {
        shows = show;
        tabs = new FeedTabs(index =>
        {
            if ((index is 2 or 3) != shows) switchFeed?.Invoke(index);
            else Mode(index is 1 or 3,index == 4);
        }) { Name="BroadcastSections" };
        followed.IsVisible = !show;
        var tabsFrame = new Border
        {
            Background = Skin.Surface, BorderBrush = DividerBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(24), Padding = new Thickness(4), Child = tabs,
            BoxShadow = BoxShadows.Parse("0 3 9 0 #0D6556AE")
        };
        search = SearchField(shows ? Ui.L("搜索已加载的公演") : Ui.L("搜索成员或标题"));
        search.Width = 210;
        if (shows) ToolTip.SetTip(search, Appearance.English
            ? "Search loaded shows. Clear the search to continue loading as you scroll."
            : "在已加载的公演中查找。清空搜索后，继续下滑即可加载更多场次。");
        else ToolTip.SetTip(search, Appearance.English
            ? "Search loaded cards. Clear the search and Following filter to continue loading replays."
            : "在已加载的场次中搜索。清空搜索并关闭仅关注后，继续下滑即可加载更多回放。");
        search.KeyDown += (_, e) => { if (e.Key == Key.Escape) { search.Clear(); e.Handled = true; } };
        reload = Tool(Glyph.ArrowClockwise,Ui.L("刷新   F5"), Refresh);
        reload.CornerRadius = new CornerRadius(19);
        reload.Width = reload.Height = 37;
        ToolTip.SetTip(groups, Ui.L("筛选团体"));
        foreach (var control in new Control[] { followed,groups,search,reload }) filters.Children.Add(control);
        filters.HorizontalAlignment = HorizontalAlignment.Right;
        top = Row("Auto,*,Auto",tabsFrame,status,filters);
        top.RowDefinitions = new RowDefinitions("Auto,Auto");
        tabsFrame.HorizontalAlignment = HorizontalAlignment.Left;
        status.HorizontalAlignment = HorizontalAlignment.Left;
        status.Margin = new Thickness(5,0);
        SizeChanged += (_,e) => { if (e.WidthChanged) FitFilters(e.NewSize.Width); };
        rows = VirtualList<Line>(BuildLine);
        rows.Classes.Add("feed");
        rows.ItemsSource = lines;
        rows.SizeChanged += (_, e) =>
        {
            if (e.NewSize.Width <= 0 || external || !Active) return;
            if (e.WidthChanged) ResizeGrid(e.NewSize.Width);
            QueueNextPage();
        };
        rows.AddHandler(ScrollViewer.ScrollChangedEvent, (_, _) => QueueNextPage());
        pageAction = ActionButton(Ui.L("重试"), LoadNext);
        pageAction.HorizontalAlignment = HorizontalAlignment.Center;
        pageAction.MinWidth = 152;
        pageAction.IsVisible = false;
        var icon = Roundel(Glyph.VideoClip,54);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        empty.HorizontalAlignment = HorizontalAlignment.Center;
        retry = ActionButton(Ui.L("重新加载"), () =>
        {
            if (session.AppendFailed) LoadNext();
            else if (Filtered && session.Error.Length == 0) ClearFilters();
            else Refresh();
        });
        retry.HorizontalAlignment = HorizontalAlignment.Center;
        var message = Column(icon,empty,retry);
        message.HorizontalAlignment = HorizontalAlignment.Center;
        message.Spacing = 15;
        skeleton = new LoadingSurface { Feed = true, Show = show, IsVisible = false };
        board = Rows("*,Auto", new Grid { Children = { rows,skeleton,message } },pageAction);
        board.RowSpacing = 1;
        Content = Rows("Auto,*",top,content);
        live.Changed += Paint;
        history.Changed += Paint;
        followed.IsCheckedChanged += (_, _) =>
        {
            if (binding) return;
            if (session.Appending && followed.IsChecked == true) session.Stop();
            ScrollTop();
            Paint();
        };
        searchTimer.Tick += (_, _) => { searchTimer.Stop(); ScrollTop(); Paint(); };
        search.TextChanged += (_, _) =>
        {
            searchTimer.Stop();
            if (!binding && lifetime != null && !external)
            {
                if (session.Appending) session.Stop();
                searchTimer.Start();
            }
        };
        groups.SelectionChanged += (_, _) =>
        {
            if (binding) return;
            ScrollTop();
            if (shows) { population++; Refresh(); }
            else if (replay)
            {
                binding = true;
                member!.SelectedIndex = 0;
                binding = false;
                Populate();
                Refresh();
            }
            else Paint();
        };
        timer.Tick += (_, _) =>
        {
            if (!AutoRefreshAllowed) timer.Stop();
            else if (!live.Busy) Refresh();
        };
        AttachedToVisualTree += (_, _) => SetPageActive(true);
        DetachedFromVisualTree += (_, _) => SetPageActive(false);
        Mode(false,false,true);
    }

    internal bool CanPark => !external;
    internal bool Active => lifetime != null;
    private bool AutoRefreshAllowed => Active && !replay && !external && AppState.Settings.AutoRefresh &&
        hostWindow is { IsActive: true } && live.Entries.Count <= 100 && !(shows && live.Paged);

    private void WindowActivated(object? sender, EventArgs e)
    {
        idle?.Clock(true);
        timer.IsEnabled = AutoRefreshAllowed;
        // Catch up once after a long background period. Failed loads retry on the
        // normal interval, so rapid focus changes never create a retry loop.
        if (timer.IsEnabled && !live.Busy && live.Error.Length == 0 &&
            DateTime.Now - live.Updated >= timer.Interval) Refresh();
    }

    private void WindowDeactivated(object? sender, EventArgs e)
    {
        timer.Stop();
        idle?.Clock(false);
    }

    internal void SetPageActive(bool active)
    {
        if (active == Active) return;
        if (active)
        {
            lifetime = new();
            MemberFlags.Changed += Paint;
            hostWindow = TopLevel.GetTopLevel(this) as Window;
            if (hostWindow != null)
            {
                hostWindow.Activated += WindowActivated;
                hostWindow.Deactivated += WindowDeactivated;
            }
            if (rows.Bounds.Width > 0) columns = Columns(rows.Bounds.Width,shows);
            if (!shows) SyncFlags(lifetime.Token);
            Resume();
        }
        else
        {
            KeepPosition();
            CancelNavigation();
            timer.Stop();
            CloseIdle();
            if (hostWindow != null)
            {
                hostWindow.Activated -= WindowActivated;
                hostWindow.Deactivated -= WindowDeactivated;
                hostWindow = null;
            }
            searchTimer.Stop();
            MemberFlags.Changed -= Paint;
            population++;
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            session.Stop();
            skeleton.IsVisible = false;
        }
    }

    private void FitFilters(double width)
    {
        bool history = replay && !shows;
        bool twoRows = width > 0 && !external && width < (history ? (Appearance.English ? 1430 : 1310) :
            shows ? (Appearance.English ? 1080 : 980) : idle!=null ? (Appearance.English ? 1390 : 1240) : (Appearance.English ? 1270 : 1170));
        Grid.SetRow(filters,twoRows ? 1 : 0);
        Grid.SetColumn(filters,twoRows ? 0 : 2);
        Grid.SetColumnSpan(filters,twoRows ? 3 : 1);
        filters.HorizontalAlignment = twoRows ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        filters.Margin = new Thickness(0,twoRows ? 7 : 0,0,0);
        status.IsVisible = !external && idle == null;
        status.MaxWidth = history ? 124 : 200;
        search.Width = twoRows ? Math.Clamp(width-(history ? 615 : 440),240,420) : Math.Clamp(width*.17,190,336);
        search.PlaceholderText = shows ? Ui.L("搜索已加载的公演") : Ui.L("搜索成员或标题");
        if (member != null) member.Width = 151;
        if (day != null) day.Width = 144;
        groups.Width = 123;
        filters.Spacing = 9;
        tabs.SetPadding(width < 1450 ? 10 : 15);
    }

    // Convert the usable grid width back to the viewport used by the original
    // stylesheet. Page padding on either side is clamp(12px, 1vw, 32px).
    private static double PageWidth(double width) => width + 2 * Math.Clamp(width / 98, 12, 32);

    internal static double CardGap(double width, bool shows) => shows
        ? Math.Clamp(PageWidth(width) * .0143, 15, 20)
        : Math.Clamp(PageWidth(width) * .0115, 12, 16);

    internal static int Columns(double width, bool shows)
    {
        double gap = CardGap(width, shows);
        double four = (width - 3 * gap) / 4;
        double min = shows
            ? Math.Min(300, Math.Max(Math.Clamp(PageWidth(width) * .186, 230, 260), four))
            : Math.Min(Math.Clamp(PageWidth(width) * .161, 200, 225), four);
        // Preserve the separate explicit compact preference in this client.
        if (AppState.Settings.Compact) min = Math.Min(min, shows ? 232 : 170);
        return Math.Max(shows ? 3 : 4, (int)Math.Floor((width + gap) / (min + gap) + 1e-6));
    }

    private void ResizeGrid(double width)
    {
        int next = Columns(width,shows);
        if (next==columns) return;
        var scroll = Scroller;
        double oldRow = scroll is { Offset.Y: > 0, Extent.Height: > 0 }
            ? scroll.Offset.Y * lines.Count / scroll.Extent.Height : 0;
        int first = (int)oldRow * columns;
        columns = next;
        // Bind one regrouped collection. Updating every existing virtual row in
        // turn leaves transient holes when the last rows collapse during a resize.
        lines = [];
        Paint();
        rows.ItemsSource = lines;
        if (oldRow <= 0 || lines.Count == 0 || scroll == null) return;
        var source = lines;
        var version = navigation;
        Dispatcher.UIThread.Post(() =>
        {
            if (Active && version == navigation && source == lines && lines.Count > 0)
            {
                double row = first / columns + oldRow - (int)oldRow;
                scroll.Offset = new Vector(0, row * scroll.Extent.Height / lines.Count);
            }
        }, DispatcherPriority.Loaded);
    }

    internal int HoveredTab => tabs.Hovered;
    internal void PreviewTabHover(int index) => tabs.Hover(index);

    private bool Filtered => groups.SelectedIndex > 0 || followed.IsChecked == true || !string.IsNullOrWhiteSpace(search.Text) ||
        (replay && !shows && (member?.SelectedIndex > 0 || day?.SelectedDate != null));

    private void ClearFilters()
    {
        binding = true;
        groups.SelectedIndex = 0;
        followed.IsChecked = false;
        if (member != null) member.SelectedIndex = 0;
        if (day != null) day.SelectedDate = null;
        search.Clear();
        binding = false;
        ScrollTop();
        if ((shows || replay) && (replay ? lastReplay : lastLive) == Query()) Paint();
        else if (replay || shows) { Populate(); Refresh(); }
        else Paint();
    }

    internal void FocusSearch()
    {
        if (external) other?.FocusRoom();
        else { search.Focus(); search.SelectAll(); }
    }

    internal void ScrollTop()
    {
        if (external) { other?.ScrollTop(); return; }
        bool checkViewport = pagingQueued;
        CancelNavigation();
        idle?.Scroll.ScrollToHome();
        offsets[replay ? 1 : 0] = default;
        Scroller?.ScrollToHome();
        // A short page may already be at the top and emit no ScrollChanged.
        if (checkViewport) QueueNextPage();
    }

    private void KeepPosition()
    {
        if (!external && Scroller is { } viewer) offsets[replay ? 1 : 0] = deferredOffset ?? viewer.Offset;
    }

    private void CancelNavigation()
    {
        navigation++;
        pagingQueued = false;
        deferredOffset = null;
    }

    private async void SyncFlags(CancellationToken ct)
    {
        try { await MemberFlags.RefreshAsync(ct); }
        catch (Exception e) when (e is not OutOfMemoryException) { /* Public listings remain available offline. */ }
    }

    private void EnsureSelectors()
    {
        if (shows || member != null) return;
        member = new ComboBox { Width = 160, PlaceholderText = Ui.L("全部成员"), ItemsSource = new[] { Any }, SelectedIndex = 0,
            ItemsPanel = new FuncTemplate<Panel?>(() => new VirtualizingStackPanel()), MaxDropDownHeight = 348 };
        day = new CalendarDatePicker { DisplayDateStart = new DateTime(2016,11,1), DisplayDateEnd = DateTime.Today };
        ToolTip.SetTip(member, Ui.L("筛选队伍或成员"));
        ToolTip.SetTip(day, Ui.L("选择回放日期，或输入日期  yyyy-MM-dd"));
        filters.Children.Insert(2, member);
        filters.Children.Insert(3, day);
        member.SelectionChanged += (_, _) => { if (!binding && replay) { ScrollTop(); Refresh(); } };
        day.SelectedDateChanged += (_, _) => { if (!binding && replay) { ScrollTop(); Refresh(); } };
    }

    public void OpenReplays(string id, string name)
    {
        EnsureSelectors();
        binding = true;
        groups.SelectedIndex = 0;
        followed.IsChecked = false;
        day!.SelectedDate = null;
        search.Clear();
        member!.ItemsSource = new[] { Any,new Choice(name,id) };
        member.SelectedIndex = 1;
        binding = false;
        Mode(true,false,true);
        ScrollTop();
    }

    internal void Mode(bool record, bool bilibili, bool force = false)
    {
        if (!force && replay == record && external == bilibili) return;
        KeepPosition();
        CancelNavigation();
        CloseIdle();
        searchTimer.Stop();
        session.Stop();
        population++;
        replay = record;
        external = bilibili;
        tabs.Select(external ? 4 : (shows ? 2 : 0) + (replay ? 1 : 0));
        if (record) EnsureSelectors();
        if (member != null) day!.IsVisible = member.IsVisible = replay;
        filters.IsVisible = !external;
        FitFilters(Bounds.Width);
        content.Content = external ? other ??= new BiliView(BiliSession) : board;
        Resume();
    }

    private void Resume()
    {
        timer.IsEnabled = AutoRefreshAllowed;
        if (lifetime == null || external) return;
        if (replay) Populate();
        bool changed = (replay ? lastReplay : lastLive) != Query();
        if (changed) offsets[replay ? 1 : 0] = default;
        var target = offsets[replay ? 1 : 0];
        if (changed || session.Updated == default || (!session.Paged && !session.AppendFailed &&
            (DateTime.Now-session.Updated).TotalSeconds > (replay ? 300 : 45)))
            Refresh();
        else Paint();
        // A parked page already has a measured viewport. Restore before the
        // next paint. Only defer if the old tab's shorter extent clamps it.
        if (Scroller is { } current)
        {
            if (current.Offset != target) current.Offset = target;
            if (current.Offset == target) return;
        }
        else if (target == default) return;
        deferredOffset = target;
        int version = navigation;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != navigation) return;
            deferredOffset = null;
            if (Active && Scroller is { } scroll) scroll.Offset = target;
        }, DispatcherPriority.Loaded);
    }

    private async void Populate()
    {
        if (lifetime == null || shows || !replay || StartupProbe.Active && selectorFixture == null) return;
        var ct = lifetime.Token;
        int version = ++population;
        try
        {
            var members = selectorFixture ?? await MemberDirectory.GetAsync(ct);
            if (ct.IsCancellationRequested || !replay || version != population) return;
            int group = FeedQuery.GroupIds[Math.Max(0,groups.SelectedIndex)];
            if (choiceGroup == group && ReferenceEquals(member!.ItemsSource, choices) &&
                choiceDirectory != null && choiceDirectory.TryGetTarget(out var snapshot) &&
                ReferenceEquals(snapshot, members)) return;
            var list = new List<Choice> { Any };
            string groupId = group.ToString();
            var filtered = members.Where(m => group == 0 || m.GroupId == groupId).ToList();
            list.AddRange(filtered.Where(m => m.TeamId.Length > 0 && m.Team.Length > 0).DistinctBy(m => m.TeamId)
                .Select(m => new Choice(m.Group+" / "+m.Team,"0",m.TeamId)));
            list.AddRange(filtered.Where(m => m.HasAccount).OrderBy(m => m.Status).ThenBy(m => m.Name).Select(m => new Choice(m.Name,m.UserId)));
            var previous = member!.SelectedItem as Choice ?? Any;
            var selected = list.FirstOrDefault(m => m.Id == previous.Id && m.Team == previous.Team);
            if (selected == null) list.Insert(1,previous);
            bool wasBinding = binding;
            binding = true;
            try
            {
                member.ItemsSource = list;
                member.SelectedItem = selected ?? previous;
                choices = list;
                choiceGroup = group;
                choiceDirectory = new(members);
            }
            finally { binding = wasBinding; }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        { if (!ct.IsCancellationRequested && version == population) Status(Ui.L("未能加载成员筛选，可到成员页刷新。")); }
    }

    private FeedQuery Query()
    {
        var choice = replay ? member?.SelectedItem as Choice ?? Any : Any;
        return new(shows,replay,shows || replay ? FeedQuery.GroupIds[Math.Max(0,groups.SelectedIndex)] : 0,
            choice.Id,replay ? day?.SelectedDate : null,choice.Team);
    }

    public void Refresh()
    {
        if (lifetime == null) return;
        if (external) { other?.RefreshPage(); return; }
        var query = Query();
        if (session.Busy && !session.Appending && (replay ? lastReplay : lastLive) == query) return;
        CancelNavigation();
        if (replay) lastReplay = query; else lastLive = query;
        _ = session.LoadAsync(query);
    }

    private void LoadNext()
    {
        if (Active && !external) _ = session.LoadAsync(Query(), true);
    }

    // Search is local to the loaded cards. A query with no matches must never
    // auto-fetch the entire archive. Group, team, member and date use server
    // cursors, so they can page normally. Local follow filters cannot.
    private bool CanAutoAppend => (shows || replay) && Active && !external && !binding &&
        session.CanAppend && !session.Busy && session.Error.Length == 0 && !searchTimer.IsEnabled &&
        followed.IsChecked != true && string.IsNullOrWhiteSpace(search.Text);

    private void QueueNextPage()
    {
        if (pagingQueued || !CanAutoAppend) return;
        pagingQueued = true;
        int version = navigation;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != navigation) return;
            // Append and resize both change the scroll extent. Inspect it after
            // layout, coalescing the scroll/size notifications for this frame.
            pagingQueued = false;
            if (!CanAutoAppend || !rows.IsEffectivelyVisible || rows.Bounds.Height <= 0) return;
            rows.UpdateLayout();
            if (version != navigation || !CanAutoAppend || Scroller is not { } scroll) return;
            double height = scroll.Viewport.Height;
            double remaining = scroll.Extent.Height - height - scroll.Offset.Y;
            if (lines.Count == 0 || (height > 0 && remaining <= Math.Clamp(height * .25, 72, 220)))
                LoadNext();
        }, DispatcherPriority.Background);
    }

    private void Status(string value)
    {
        if (idle != null) { idle.Report(value); return; }
        status.Text = value;
        ToolTip.SetTip(status,value);
    }

    private void Paint()
    {
        if (external || lifetime == null) return;
        bool waiting = UpdateLiveIdle();
        timer.IsEnabled = AutoRefreshAllowed;
        var items = session.Filter(search.Text ?? "",followed.IsChecked == true,!shows && !replay ? groups.SelectedIndex : 0);
        // Only replace rows whose content or follow badge changed. Appending a page keeps existing controls alive.
        int n = (items.Length+columns-1)/columns;
        while (lines.Count > n) lines.RemoveAt(lines.Count-1);
        for (int i=0; i<n; i++)
        {
            var part = items.AsSpan(i*columns,Math.Min(columns,items.Length-i*columns));
            if (i < lines.Count && Same(lines[i],part)) continue;
            var data = part.ToArray();
            var line = new Line(data,columns,Array.ConvertAll(data,x => MemberFlags.IsFollowed(x.HostId)));
            if (i == lines.Count) lines.Add(line); else lines[i] = line;
        }
        if (empty.Parent is StackPanel panel) panel.IsVisible = !waiting && items.Length == 0 && !session.Busy;
        retry.IsVisible = !session.Busy;
        retry.Content = session.Error.Length > 0 ? Ui.L("重试") : Filtered ? Ui.L("清除筛选") : Ui.L("重新加载");
        empty.Text = session.Busy ? Ui.L("正在加载…") : session.Error.Length != 0 ? session.Error :
            Filtered ? Ui.L("没有符合条件的场次") : Ui.L("暂时没有内容");
        skeleton.IsVisible = !waiting && session.Busy && items.Length == 0;
        reload.IsEnabled = !session.Busy;
        pageAction.IsVisible = session.AppendFailed && items.Length > 0;
        pageAction.IsEnabled = !session.Busy;
        if (!waiting) Status(session.Appending ? (Appearance.English ? "Loading next page…" : "正在加载下一页…") :
            session.Busy ? Ui.L("正在更新…") : session.Error.Length > 0 ? session.Error :
            Appearance.English ? $"{items.Length}  ·  {session.Updated:HH:mm}" : $"{items.Length} 场   ·   {session.Updated:HH:mm} 更新");
        QueueNextPage();
    }

    private bool Same(Line line, ReadOnlySpan<Broadcast> items)
    {
        if (line.Columns != columns || line.Data.Length != items.Length) return false;
        for (int j=0;j<items.Length;j++)
            if (line.Data[j] != items[j] || line.Following[j] != MemberFlags.IsFollowed(items[j].HostId)) return false;
        return true;
    }

    private Control BuildLine(Line line)
    {
        // Reserve the hover lift inside the viewport without changing the row stride.
        var grid = new CardRow(line.Columns, shows, inList: true);
        foreach (var item in line.Data)
            grid.Children.Add(new FeedCard(item,Resolve,ShowMenu));
        return grid;
    }

    // Round the column boundaries, never the individual widths. With fractional
    // scaling a row of independently rounded cards can clip the last action button.
    private sealed class CardRow(int count, bool show, bool inList = false) : Panel
    {
        protected override void OnSizeChanged(SizeChangedEventArgs e)
        {
            base.OnSizeChanged(e);
            if (!e.WidthChanged || e.NewSize.Width <= 0) return;
            // On first realization the virtualizing panel may measure with a temporary
            // width. Correct a single shared row height once its final width is known.
            double gap = CardGap(e.NewSize.Width, show);
            // VirtualList supplies the other eight pixels of row spacing.
            if (inList) Margin = new Thickness(0, 2, 0, gap - 10);
            double column = (e.NewSize.Width + gap) / count - gap;
            Height = FeedCard.CoverHeight(column,show) + (show ? FeedCard.ShowDetails : FeedCard.LiveDetails);
        }

        private double Edge(int i, double width, double scale, double gap) =>
            Math.Round(i * (width + gap) / count * scale) / scale;

        protected override Size MeasureOverride(Size available)
        {
            double w = double.IsFinite(available.Width) ? available.Width : count * (show ? 315 : 228);
            double gap = CardGap(w, show);
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            double h = 0;
            for (int i=0; i<Children.Count; i++)
            {
                double column = Edge(i+1,w,scale,gap) - Edge(i,w,scale,gap) - gap;
                Children[i].Measure(new Size(Math.Max(0,column), double.PositiveInfinity));
                h = Math.Max(h,Children[i].DesiredSize.Height);
            }
            return new Size(w,h);
        }

        protected override Size ArrangeOverride(Size final)
        {
            double gap = CardGap(final.Width, show);
            double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            for (int i=0; i<Children.Count; i++)
            {
                double left = Edge(i,final.Width,scale,gap);
                double right = i+1==count ? final.Width : Edge(i+1,final.Width,scale,gap)-gap;
                Children[i].Arrange(new Rect(left,0,Math.Max(0,right-left),final.Height));
            }
            return final;
        }
    }

    private void ShowMenu(Button anchor,Broadcast item)
    {
        var menu = new MenuFlyout();
        var follow = new MenuItem { Header = MemberFlags.IsLocalFollowed(item.HostId) ? Ui.L("取消本地关注") : Ui.L("本地关注") };
        follow.Click += (_, _) =>
        {
            try { MemberFlags.ToggleLocalFollow(item.HostId); }
            catch (Exception ex) { Status(ex.Message); }
        };
        var remote = new MenuItem { Header = MemberFlags.IsPocketFollowed(item.HostId) ? Ui.L("取消口袋关注") : Ui.L("口袋关注") };
        remote.Click += async (_, _) =>
        {
            if (Social.Account.Token.Length == 0) { AppState.SignIn(); return; }
            try { await MemberFlags.TogglePocketFollowAsync(item.HostId); }
            catch (Exception ex) { Status(ex.Message); }
        };
        var room = new MenuItem { Header = Ui.L("进入房间") };
        room.Click += (_, _) => AppState.OpenRoom(item.HostId);
        var recordsItem = new MenuItem { Header = Ui.L("查看成员回放") };
        recordsItem.Click += (_, _) => OpenReplays(item.HostId,item.Host);
        menu.Items.Add(recordsItem);
        menu.Items.Add(room);
        menu.Items.Add(follow);
        menu.Items.Add(remote);
        menu.ShowAt(anchor);
    }

    private readonly HashSet<string> resolving = [];
    private async void Resolve(Broadcast item,bool download)
    {
        if (download && item.IsLive && MediaHub.Recording(item.RecordingKey) is { } recording)
        {
            if(recording.CanAct) recording.Pause();
            return;
        }
        if (lifetime == null || !resolving.Add(item.Id)) return;
        var ct = idle?.Token ?? lifetime.Token;
        var login = !download ? new WeakReference<string>(Social.Account.Token) : null;
        Status(Ui.L("正在获取播放地址…"));
        try
        {
            bool preferBili=item.IsShow && item.IsLive && AppState.Settings.PreferBiliStage;
            if (preferBili && await BiliPlayback.TryStageAsync(item,BiliSession,ct) is { } stage)
            {
                ct.ThrowIfCancellationRequested();
                if (download) MediaHub.Download(stage);
                else MediaHub.OpenPlayer(stage);
                Status("Bilibili  ·  "+item.FullTitle);
                return;
            }
            ct.ThrowIfCancellationRequested();
            var (url, comments) = await FeedQuery.StreamAsync(item,ct);
            if (ct.IsCancellationRequested) return;
            if (download)
            {
                if (StreamSource.FromNetwork(item.FullTitle,url,null,item.IsLive) is { } source)
                    MediaHub.Download(source with { BroadcastKey=item.RecordingKey, PreferHighQuality=item.IsShow, Comments=item.IsLive ? null : ReplayComments.TrustedAddress(comments) });
            }
            else if (item.IsLive && item.Personal) LivePlayback.Play(item,url,LivePlayback.RefreshAddress(item,login!));
            else MediaHub.Play(item.FullTitle,url,Images.Normalize(item.Cover),live:item.IsLive,comments:comments,
                photoMember:item.Personal ? item.Host : null, preferHighQuality:item.IsShow, show:item.IsShow ? item : null, broadcastKey:item.RecordingKey, renew:LivePlayback.RefreshAddress(item,login!));
            if (preferBili) Status((Appearance.English ? "Using Pocket 48" : "已回落至口袋 48")+"  ·  "+item.FullTitle);
            else if (idle == null) Status(item.FullTitle); else idle.Header();
        }
        catch (Exception ex) { if (!ct.IsCancellationRequested) Status(ex.Message); }
        finally { resolving.Remove(item.Id); }
    }
}
