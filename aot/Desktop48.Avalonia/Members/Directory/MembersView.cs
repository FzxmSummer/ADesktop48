using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using System.Text.Json;
using Desktop48.Social;
using Glyph = FluentIcons.Common.Icon;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48.Members;

public sealed partial class MembersView : UserControl
{
    private readonly ComboBox group = Picker([Ui.L("全部团体")]);
    private readonly ComboBox team = Picker([Ui.L("全部队伍")]);
    private const int LocalScope = 3, PocketScope = 4;
    private readonly ComboBox scope = Picker([Ui.L("在团成员"), Ui.L("成员库"), Ui.L("全部关注"),
        Appearance.English ? "Local" : Ui.L("本地关注"), Appearance.English ? "Pocket48" : Ui.L("口袋关注"),
        Ui.L("已屏蔽"), Ui.L("本月生日"), Ui.L("暂休"), Ui.L("离团")]);
    private readonly ComboBox sort = Picker(MemberFilter.Sorts.Select(text => Ui.L(text)).ToArray());
    private readonly TextBox search = SearchField(Text("搜索姓名 / 昵称 / 拼音缩写", "Search name, nickname, pinyin or ID"));
    private readonly TextBlock count = Label(Ui.L("正在读取成员资料…"), 13, Muted);
    private readonly TextBlock update = Label("", 12, Muted);
    private readonly ContentControl empty = new() { HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center };
    private readonly SheetPage sheet = new();
    private readonly DispatcherTimer dateChange = new();
    private readonly DispatcherTimer debounce = new() { Interval = TimeSpan.FromMilliseconds(125) };
    private readonly ListBox cards;
    private readonly Button sync, statistics;
    private IReadOnlyList<Member> members = [];
    private MemberCard[] catalog = [], visible = [];
    private int currentSort = -1;
    private bool allGroups;
    private int columns;
    private bool configuring, dirty;
    private DateTime lastDate;
    private HashSet<string> flagged = [];
    private CancellationTokenSource? lifetime;

    private readonly Action<RecordYear?> showRanks;
    private long pendingProfile;
    internal MembersView(Action<RecordYear?> showRanks)
    {
        this.showRanks = showRanks;
        sync = RefreshButton();
        filterButton = Tool(Glyph.Filter, Text("高级筛选", "More filters"),
            () => { filters.IsVisible = !filters.IsVisible; RefreshToolbar(); });
        statistics = Segment(Ui.L("数据看板"), Stats);
        statistics.IsEnabled = false;
        cards = VirtualList<MemberRow>(CreateRow, 0);
        cards.Classes.Add("feed");
        empty.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        empty.VerticalContentAlignment = VerticalAlignment.Stretch;
        empty.Content = new LoadingSurface { Members = true };
        var page = Rows("Auto,Auto,*", Heading(), birthdayHost, new Grid { Children = { cards, empty } });
        page.RowSpacing = 10;
        Content = sheet.WithContent(page);
        cards.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && visible.Length > 0 && ColumnsFor(cards.Bounds.Width, columns, compact) != columns)
                RenderRows(reflow: true);
        };
        group.SelectionChanged += (_, _) => { if (!configuring) SelectGroup(group.SelectedIndex); };
        foreach (var box in new[] { team, scope, sort }) box.SelectionChanged += (_, _) => Filter();
        search.TextChanged += (_, _) =>
        {
            if (configuring) return;
            debounce.Stop();
            dirty = true;
            if (lifetime == null) return;
            if (string.IsNullOrWhiteSpace(search.Text)) Filter(); else debounce.Start();
        };
        debounce.Tick += (_, _) => { debounce.Stop(); Filter(); };
        KeyDown += (_, e) =>
        {
            if (sheet.IsOpen) return;
            if (e.Key == Key.Escape) search.Clear();
            else if (e.Key == Key.F5 && sync.IsEnabled) Refresh(true);
            else if ((e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control)) ||
                (e.Key == Key.OemQuestion && !search.IsKeyboardFocusWithin && e.KeyModifiers == KeyModifiers.None))
            { e.Handled = true; search.Focus(); search.SelectAll(); }
        };
        void ScheduleDateCheck()
        {
            var now=DateTime.Now;
            dateChange.Interval=now.Date.AddDays(1).AddSeconds(1)-now;
            dateChange.Start();
        }
        dateChange.Tick+=(_,_) =>
        {
            dateChange.Stop();
            if(lifetime==null) return;
            if(lastDate!=DateTime.Today) Filter(true);
            ScheduleDateCheck();
        };
        AttachedToVisualTree += (_, _) =>
        {
            lifetime = new();
            ScheduleDateCheck();
            MemberFlags.Changed += OnFlagsChanged;
            Refresh(false);
        };
        DetachedFromVisualTree += (_, _) =>
        {
            debounce.Stop();
            dateChange.Stop();
            MemberFlags.Changed -= OnFlagsChanged;
            lifetime?.Cancel();
            lifetime?.Dispose();
            lifetime = null;
            pendingProfile = 0;
        };
    }

    private void Reset()
    {
        configuring = true;
        search.Clear();
        group.SelectedIndex = 1;
        scope.SelectedIndex = sort.SelectedIndex = 0;
        team.SelectedIndex = 0;
        ConfigureTeams();
        Filter();
    }

    private static ComboBox Picker(string[] items) => new()
    {
        ItemsSource = items, SelectedIndex = 0,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Center
    };

    private void OnFlagsChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(OnFlagsChanged); return; }
        if (lifetime != null) Filter(true);
    }

    private async void Refresh(bool force)
    {
        if (lifetime == null) return;
        var ct = lifetime.Token;
        sync.IsEnabled = false;
        update.Text = force ? Ui.L("正在同步…") : Ui.L("正在读取…");
        update.IsVisible = true;
        try
        {
            var result = force ? await MemberDirectory.LoadAsync(true, ct) : await MemberDirectory.GetAsync(ct);
            if (ct.IsCancellationRequested) return;
            if (!ReferenceEquals(result, members)) Populate(result);
            else
            {
                update.Text = UpdatedText();
                if (lastDate != DateTime.Today || dirty || !flagged.SetEquals(CurrentFlags())) Filter(!dirty);
            }
            if (!force && MemberDirectory.Stale && MemberDirectory.Note == "")
            {
                update.Text = Ui.L("正在同步…");
                result = await MemberDirectory.LoadAsync(true, ct);
                if (ct.IsCancellationRequested) return;
                Populate(result);
            }
            try { await MemberFlags.RefreshAsync(ct); }
            catch (Exception) when (!ct.IsCancellationRequested) { update.Text = Ui.L("关注信息同步失败，请检查登录状态"); }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            update.Text = Ui.L("同步失败");
            if (members.Count == 0)
            {
                count.Text = Ui.L("暂无成员数据");
                empty.HorizontalContentAlignment = HorizontalAlignment.Center;
                empty.VerticalContentAlignment = VerticalAlignment.Center;
                empty.Content = EmptyState(Glyph.CloudOff, Ui.L(ex.Message), Ui.L("重试"), () => Refresh(true));
                empty.IsVisible = true;
            }
            else ToolTip.SetTip(update, Ui.L(ex.Message));
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                sync.IsEnabled = true;
                update.IsVisible = update.Text != UpdatedText() || MemberDirectory.Note.Length > 0;
                ToolTip.SetTip(sync, Ui.L("同步成员  F5") + "   ·   " + update.Text);
            }
        }
    }

    private void Populate(IReadOnlyList<Member> result)
    {
        bool initial = catalog.Length == 0;
        members = result;
        catalog = MemberFilter.Cards(result);
        birthdayGroup = null;
        configuring = true;
        ResetPicker(group, MemberFilter.Groups(catalog));
        if (initial) group.SelectedIndex = 1;
        ConfigureTeams();
        update.Text = UpdatedText();
        Filter(true);
        if (pendingProfile > 0) ShowProfile(pendingProfile);
    }

    internal void ShowProfile(long userId)
    {
        pendingProfile = userId;
        if (members.Count == 0) return;
        pendingProfile = 0;
        var person = members.FirstOrDefault(m=>m.UserId == userId.ToString());
        if (person != null) Detail(person);
        else AppState.Notify(Text("当前名录没有这位成员的资料。","This profile is missing from the directory."));
    }

    private static string UpdatedText() => MemberDirectory.Note.Length > 0
        ? Ui.L(MemberDirectory.Note) : Appearance.English
            ? $"Updated {MemberDirectory.UpdatedAt:MM-dd HH:mm}" : $"更新于 {MemberDirectory.UpdatedAt:MM-dd HH:mm}";

    private IEnumerable<string> CurrentFlags()
    {
        foreach (var member in members)
        {
            if (MemberFlags.IsLocalFollowed(member.UserId)) yield return "+" + member.UserId;
            if (MemberFlags.IsPocketFollowed(member.UserId)) yield return member.UserId;
            if (MemberFlags.IsBlocked(member.UserId)) yield return "-" + member.UserId;
        }
    }

    private static void ResetPicker(ComboBox picker, string[] items)
    {
        var previous = picker.SelectedItem as string;
        if (items.Length > 0) items[0] = Ui.L(items[0]); // Only the "all" entry is a UI label.
        picker.ItemsSource = items;
        picker.SelectedIndex = Math.Max(0, Array.IndexOf(items, previous));
    }

    private string Group => group.SelectedIndex > 0 ? group.SelectedItem as string ?? "" : "";

    private void ConfigureTeams()
    {
        configuring = true;
        ResetPicker(team, MemberFilter.Teams(catalog, Group));
        configuring = false;
    }

    private void Filter(bool preserveOffset = false)
    {
        if (configuring || members.Count == 0) return;
        debounce.Stop();
        dirty = false;
        var selection = scope.SelectedIndex;
        var searching = !string.IsNullOrWhiteSpace(search.Text);
        var wideSearch = searching && team.SelectedIndex <= 0 && selection is 0 or 1;
        var whole = wideSearch || Group.Length == 0;
        var result = MemberFilter.Apply(catalog, search.Text, wideSearch ? "" : Group,
            team.SelectedIndex > 0 ? team.SelectedItem as string ?? "" : "", wideSearch ? 1 : selection);
        RefreshToolbar();
        RefreshBirthdays();
        var marks = CurrentFlags().ToHashSet();
        int active = result.Count(c => c.Status == 1);
        count.Text = searching ? Text($"命中 {result.Length} 人", $"{result.Length} matches")
            : active == result.Length ? Text($"在团 {active} 人", $"{active} active")
            : Text($"在团 {active} 人 · 非在团 {result.Length - active} 人", $"{active} active · {result.Length - active} inactive");
        statistics.IsEnabled = members.Count > 0;
        if (result.Length > 0 && allGroups == whole && currentSort == sort.SelectedIndex &&
            visible.SequenceEqual(result) && lastDate == DateTime.Today && flagged.SetEquals(marks)) return;
        currentSort = sort.SelectedIndex;
        allGroups = whole;
        visible = result;
        lastDate = DateTime.Today;
        flagged = marks;
        sections = Sections(visible, allGroups, currentSort);
        empty.HorizontalContentAlignment = HorizontalAlignment.Center;
        empty.VerticalContentAlignment = VerticalAlignment.Center;
        empty.IsVisible = visible.Length == 0;
        empty.Content = !empty.IsVisible ? null : selection == PocketScope && Account.Token.Length == 0
            ? EmptyState(Glyph.PersonCircle, Ui.L("登录后可查看口袋关注"), Ui.L("登录口袋48"), AppState.SignIn)
            : EmptyState(Glyph.PeopleSearch, selection is 2 or LocalScope or PocketScope
                ? Ui.L("没有符合条件的关注或收藏") : Ui.L("没有符合筛选条件的成员"), Ui.L("重置筛选"), Reset);
        RenderRows();
        if (!preserveOffset && visible.Length > 0) cards.ScrollIntoView(0);
    }

    private Control ProfileActions(Member member)
    {
        var panel = new StackPanel { Spacing = 9 };
        var note = Paragraph("", Muted);
        var local = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6) };
        var pocket = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6) };
        var block = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(6) };
        var room = Tool(Glyph.ChatMultiple,Ui.L("房间"), () => { sheet.Close(); AppState.OpenRoom(member.UserId); },true);
        var replay = Tool(Glyph.Play,Ui.L("回放"), () => { sheet.Close(); AppState.OpenReplays(member.UserId, member.Name); },true,true);
        note.FontSize = 12; note.LineHeight = 19;
        var actions = Column(Row("*,*,*", replay, room, block), Row("*,*", local, pocket));
        actions.Spacing = 8;
        actions.IsEnabled = member.HasAccount;
        void SetActions()
        {
            var guest = Account.Token.Length == 0;
            local.Content = MemberFlags.IsLocalFollowed(member.UserId) ? Ui.L("取消本地关注") : Ui.L("关注到本地");
            pocket.Content = guest ? Ui.L("登录口袋48") : !MemberFlags.PocketReady ? Ui.L("同步口袋关注")
                : MemberFlags.IsPocketFollowed(member.UserId) ? Ui.L("取消口袋关注") : Ui.L("在口袋关注");
            block.Content = MemberFlags.IsBlocked(member.UserId) ? Ui.L("取消屏蔽") : Ui.L("屏蔽");
            note.Text = !member.HasAccount ? Ui.L("官网档案暂无口袋账号。") :
                MemberFlags.IsBlocked(member.UserId) ? Ui.L("已在本地屏蔽，取消屏蔽后将恢复显示。") :
                guest ? Ui.L("本地关注仅保存在此电脑，登录后仍会保留。") : Ui.L("本地关注仅保存在此电脑，口袋关注会同步至当前账号。");
        }
        SetActions();
        panel.AttachedToVisualTree += (_, _) => MemberFlags.Changed += SetActions;
        panel.DetachedFromVisualTree += (_, _) => MemberFlags.Changed -= SetActions;
        local.Click += (_, _) =>
        {
            try { MemberFlags.ToggleLocalFollow(member.UserId); }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        pocket.Click += async (_, _) =>
        {
            if (lifetime is null) return;
            if (Account.Token.Length == 0) { AppState.SignIn(); return; }
            pocket.IsEnabled = false;
            try
            {
                if (!MemberFlags.PocketReady) await MemberFlags.RefreshAsync(lifetime.Token);
                else await MemberFlags.TogglePocketFollowAsync(member.UserId, lifetime.Token);
                SetActions();
            }
            catch (Exception ex) { note.Text = ex.Message; }
            finally { pocket.IsEnabled = true; }
        };
        block.Click += (_, _) =>
        {
            try { MemberFlags.ToggleBlock(member.UserId); SetActions(); }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        panel.Children.Add(actions);
        panel.Children.Add(note);
        if (long.TryParse(member.Weibo, out var uid) && uid > 0)
        {
            panel.Children.Add(ActionButton(Ui.L("打开微博"), () =>
            {
                try { Process.Start(new ProcessStartInfo("https://weibo.com/u/" + uid) { UseShellExecute = true }); }
                catch (Exception) { note.Text = Ui.L("无法打开浏览器"); }
            }));
        }
        return panel;
    }

    private void LocalLists()
    {
        // Keep orphaned IDs manageable even when the member directory is incomplete.
        var byId = members.Concat(MemberDirectory.RoomAccounts.Where(m=>m.Official)).Where(m => m.HasAccount).DistinctBy(m => m.UserId).ToDictionary(m => m.UserId);
        var state = Paragraph(Ui.L("仅合并本地关注和屏蔽，不会更改口袋账号。"), Muted);
        var mode = Picker([Appearance.English ? "Local follows" : Ui.L("本地关注"), Ui.L("已屏蔽")]);
        var query = SearchField(Ui.L("姓名 / 拼音 / ID"));
        var summary = Label("", 13, Muted);
        var list = VirtualList<string>(id =>
        {
            var member = byId.GetValueOrDefault(id);
            var blocked = mode.SelectedIndex == 1;
            var remove = Tool(Glyph.Dismiss, blocked ? Ui.L("取消屏蔽") : Ui.L("取消本地关注"), () =>
            {
                try
                {
                    if (blocked && MemberFlags.IsBlocked(id)) MemberFlags.ToggleBlock(id);
                    if (!blocked && MemberFlags.IsLocalFollowed(id)) MemberFlags.ToggleLocalFollow(id);
                }
                catch (Exception ex) { state.Text = ex.Message; }
            });
            return Row("Auto,*,Auto", Portrait(member?.Avatar ?? "", member?.Initial ?? "·", 38),
                Column(Label(member?.Name ?? id, 14, Ink, true), Label(member?.TeamLine ?? "", 12, Muted)), remove);
        });
        list.Height = 254;
        void Update()
        {
            var ids = mode.SelectedIndex == 1 ? MemberFlags.BlockedIds : MemberFlags.LocalFollowIds;
            var term = query.Text?.Trim() ?? "";
            var matches = ids.Where(id => (byId.GetValueOrDefault(id)?.Search ?? id)
                .Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
            summary.Text = matches.Length == 0 ? Ui.L("没有符合筛选条件的成员") : $"{matches.Length} / {ids.Length}";
            list.ItemsSource = matches;
        }
        query.TextChanged += (_, _) => Update();
        mode.SelectionChanged += (_, _) => Update();
        list.AttachedToVisualTree += (_, _) => MemberFlags.Changed += Update;
        list.DetachedFromVisualTree += (_, _) => MemberFlags.Changed -= Update;
        var import = Tool(Glyph.ArrowImport, Ui.L("导入本地名单"), () => ImportLocal(state), true);
        var content = Column(Row("*,Auto", mode, import), state, query, summary, list);
        content.VerticalAlignment = VerticalAlignment.Top;
        content.Spacing = 10;
        Update();
        sheet.Show(Ui.L("本地名单"), content);
    }

    private async void ImportLocal(TextBlock status)
    {
        if (TopLevel.GetTopLevel(this) is not { } top || lifetime is null) return;
        var ct = lifetime.Token;
        try
        {
            var chosen = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Ui.L("导入本地名单"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType("JSON") { Patterns = ["*.json"] }]
            });
            if (chosen.Count == 0) return;
            using var file = chosen[0];
            await using var stream = await file.OpenReadAsync();
            var incoming = await MemberFlags.ReadImportAsync(stream, ct);
            if (ct.IsCancellationRequested || !status.IsAttachedToVisualTree()) return;
            bool changed = await MemberFlags.MergeLocalAsync(incoming, ct);
            if (ct.IsCancellationRequested || !status.IsAttachedToVisualTree()) return;
            status.Text = changed ? Ui.L("导入成功") : Ui.L("没有新增的本地名单记录");
        }
        catch (OperationCanceledException) { }
        catch (JsonException) { status.Text = Ui.L("名单文件格式不正确。"); }
        catch (Exception ex) { status.Text = ex.Message; }
    }

    private void Stats()
    {
        if (members.Count == 0) return;
        var statsScope = Picker([Text("全部团体", "All groups"), Text("当前筛选", "Current filters"), .. MemberFilter.Groups(catalog).Skip(1)]);
        var labels = new[] { Ui.L("团体分布"), Ui.L("队伍分布"), Ui.L("成员状态"), Ui.L("生日月份"), Ui.L("期数分布") };
        var selector = Picker(labels);
        var summary = Label(Text("兼任成员只计入主队", "Each member is counted in their primary team."), 12, Muted);
        var body = new StackPanel { Spacing = 12 };
        var content = Column(Row("*,*", statsScope, selector), summary, body);
        content.VerticalAlignment = VerticalAlignment.Top;
        content.Spacing = 12;
        bool wide = false;
        content.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || (e.NewSize.Width >= 750) == wide) return;
            wide = !wide;
            Draw();
        };
        statsScope.SelectionChanged += (_, _) => Draw();
        selector.SelectionChanged += (_, _) => Draw();
        Draw();
        sheet.Show(Ui.L("数据看板"), content, wide: true);

        void Draw()
        {
            IReadOnlyList<Member> snapshot = statsScope.SelectedIndex switch
            {
                0 => members,
                1 => visible.Select(c => c.Person).Distinct().ToArray(),
                _ => members.Where(m => m.Group == statsScope.SelectedItem as string).ToArray()
            };
            body.Children.Clear();
            if (snapshot.Count == 0)
            {
                body.Children.Add(Label(Ui.L("没有符合筛选条件的成员"), 14, Muted));
                return;
            }
            static Control Total(string name, int count) => new Border
            {
                Background = Skin.Hover, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 10),
                Child = Column(Label(name, 12, Muted), Label(count.ToString("N0"), 20, Ink, true))
            };
            body.Children.Add(Row("*,*,*,*", Total(Text("共计", "Total"), snapshot.Count),
                Total(Ui.L("在团"), snapshot.Count(m => m.Status == 1)),
                Total(Ui.L("暂休"), snapshot.Count(m => m.Status == 2)),
                Total(Ui.L("离团"), snapshot.Count(m => m.Status == 3))));

            var selected = Math.Max(0, selector.SelectedIndex);
            if (!wide)
            {
                body.Children.Add(Chart(selected));
                return;
            }
            // Keep the chosen dimension at the top left while displaying the
            // other breakdowns together on wider screens.
            var order = new[] { selected, 0, 1, 3, 4 }.Distinct().Take(4).ToArray();
            var left = new StackPanel { Spacing = 12, Children = { Chart(order[0]), Chart(order[2]) } };
            var right = new StackPanel { Spacing = 12, Children = { Chart(order[1]), Chart(order[3]) } };
            body.Children.Add(Row("*,*", left, right));

            Control Chart(int mode)
            {
                Func<Member, string> key = mode switch
                {
                    1 => m => m.TeamLine,
                    2 => m => Ui.L(m.State),
                    3 => m => m.Birthday.Length < 2 ? "" : Appearance.English
                        ? $"Month {m.Birthday[..2]}" : m.Birthday[..2] + " 月",
                    4 => m => m.Period,
                    _ => m => m.Group
                };
                var grouped = snapshot.GroupBy(key).Select(g => (Title: g.Key, Count: g.Count(),
                    Color: mode == 1 ? TeamColor(g.First().TeamColor) : Skin.Accent)).ToArray();
                var maximum = grouped.Max(g => g.Count);
                var chart = new StackPanel { Classes = { "memberChart" }, Spacing = 11 };
                chart.Children.Add(Label(labels[mode], 15, Ink, true));
                var sorted = mode == 3 ? grouped.OrderBy(g => g.Title.Length == 0).ThenBy(g => g.Title)
                    : grouped.OrderByDescending(g => g.Count);
                foreach (var entry in sorted)
                {
                    var name = Label(entry.Title.Length == 0 ? Ui.L("未填写") : entry.Title);
                    ToolTip.SetTip(name, name.Text);
                    var bar = new Grid
                    {
                        ColumnDefinitions = new ColumnDefinitions($"{entry.Count}*,{maximum - entry.Count}*"),
                        Height = 8, VerticalAlignment = VerticalAlignment.Center
                    };
                    bar.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = entry.Color });
                    var track = new Border { Background = Soft, CornerRadius = new CornerRadius(4), Child = bar,
                        VerticalAlignment = VerticalAlignment.Center };
                    var value = Label(entry.Count.ToString(), 13, Ink, true);
                    value.TextAlignment = TextAlignment.Right;
                    chart.Children.Add(Row("138,*,36", name, track, value));
                }
                return PanelCard(chart);
            }
        }
    }
}
