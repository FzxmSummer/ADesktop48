using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Glyph = FluentIcons.Common.Icon;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48.Members;

public sealed partial class MembersView
{
    private static string Text(string zh, string en) => Appearance.English ? en : zh;
    private static readonly IBrush Purple = new SolidColorBrush(Color.Parse("#7661E9"));
    private static readonly IBrush DarkInk = new SolidColorBrush(Color.Parse("#242337"));
    private static readonly BoxShadows StripShadow = BoxShadows.Parse("0 4 12 0 #167053E7");
    private readonly List<Button> groups = [];
    private readonly Dictionary<int, Button> sorts = [];
    private readonly List<Button> densities = [];
    private readonly Border filters = new() { IsVisible = false };
    private readonly Button filterButton;
    private static string DensityFile => Path.Combine(AppState.DataFolder, "members.compact");
    private bool compact = File.Exists(DensityFile);

    private static Button Segment(string title, Action action, int size = 14, int height = 33)
    {
        var button = ActionButton("", action);
        button.Classes.Add("cover");
        button.Height = height;
        var text = Label(title, size, Muted);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Content = new Border { CornerRadius = new CornerRadius(22), Padding = new Thickness(6, 0),
            Height = height, Child = text };
        button.PointerEntered += (_, _) =>
        {
            if (button.Content is Border { Background: null } b) b.Background = Skin.Hover;
        };
        button.PointerExited += (_, _) =>
        {
            if (button.Content is Border b && b.Background == Skin.Hover) b.Background = null;
        };
        AutomationProperties.SetName(button, title);
        return button;
    }

    private static void Highlight(Button button, bool selected, IBrush? fill = null, IBrush? foreground = null)
    {
        var pill = (Border)button.Content!;
        pill.Background = selected ? fill ?? Purple : null;
        var ink = selected ? foreground ?? Brushes.White : Muted;
        if (pill.Child is TextBlock text)
        {
            text.Foreground = ink;
            text.FontWeight = selected ? FontWeight.Bold : FontWeight.Normal;
        }
        if (pill.Child is Grid dots)
            foreach (Border dot in dots.Children) dot.Background = ink;
    }

    private static Border Pill(Control child, double inset = 3) => new()
    {
        Child = child, Background = Skin.Surface, BorderBrush = DividerBrush, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(28), Padding = new Thickness(inset), BoxShadow = StripShadow,
        VerticalAlignment = VerticalAlignment.Center
    };

    private Button RefreshButton() => Tool(Glyph.ArrowClockwise,Ui.L("同步成员  F5"),() => Refresh(true));

    private Control Heading()
    {
        var tabs = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*,*,*,*,*"), ColumnSpacing = 2 };
        for (int index = 1; index <= MemberFilter.PrimaryGroups.Length; index++)
        {
            int key = index;
            var button = Segment(MemberFilter.PrimaryGroups[index - 1], () => SelectGroup(key));
            groups.Add(button);
        }
        groups.Add(Segment(Ui.L("成员库"), () => SelectGroup(0)));
        for (int i = 0; i <= groups.Count; i++)
        {
            var tab = i < groups.Count ? groups[i] : statistics;
            Grid.SetColumn(tab, i);
            tabs.Children.Add(tab);
        }
        var strip = Pill(tabs);
        var mode = MemberSwitch(false,() => showRanks(null));
        strip.MaxWidth = 860;
        strip.HorizontalAlignment = HorizontalAlignment.Left;
        update.TextAlignment = TextAlignment.Right;
        update.IsVisible = false;
        var toolbar = Toolbar();
        var row = Row("Auto,Auto,*,Auto",mode,strip,toolbar,sync);
        row.RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto");
        Grid.SetRow(filters,2);
        Grid.SetRow(update,3);
        Grid.SetColumnSpan(filters,4);
        Grid.SetColumnSpan(update,4);
        row.Children.Add(filters);
        row.Children.Add(update);
        strip.Width=640;
        void FitHeader(double width)
        {
            bool inline=width >= (Appearance.English ? 2030 : 1920);
            strip.Width=inline ? Math.Clamp((width-1400)*.6+365,690,860)
                : Math.Clamp(width-Math.Max(mode.Bounds.Width,225)-71,560,860);
            Grid.SetColumn(toolbar,inline ? 2 : 0);
            Grid.SetColumnSpan(toolbar,inline ? 1 : 4);
            Grid.SetRow(toolbar,inline ? 0 : 1);
            toolbar.Margin = new Thickness(0,inline ? 0 : 8,0,0);
        }
        row.SizeChanged += (_,e) => { if (e.WidthChanged) FitHeader(e.NewSize.Width); };
        return row;
    }

    private void SelectGroup(int index)
    {
        if (index < 0 || index >= group.ItemCount) return;
        int previous = group.SelectedIndex;
        configuring = true;
        group.SelectedIndex = index;
        team.SelectedIndex = 0;
        scope.SelectedIndex = index == 0 ? 1 : 0;
        search.Clear();
        ConfigureTeams();
        Filter();
        if (previous!=index && memberMotion && cards.ItemCount>0)
        {
            Entrance.Settle(cards);
            Entrance.Animate(cards, index>previous ? 22 : -22,0,0,210,.52f);
        }
    }

    private Control Toolbar()
    {
        search.MaxWidth = 344;
        search.FontSize = 13;
        var order = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, title) in new[] { (0, Text("默认", "Default")), (4, Text("排名", "Rank")), (1, Text("姓名", "Name")) })
        {
            var button = Segment(title, () => sort.SelectedIndex = key, 12, 26);
            button.MinWidth = 50;
            sorts.Add(key, button);
            order.Children.Add(button);
        }
        var density = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (bool dense in new[] { false, true })
        {
            var hint = dense ? Text("紧凑排列", "Compact grid") : Text("舒适排列", "Comfortable grid");
            var button = Segment(hint, () => SetDensity(dense), 12, 26);
            ToolTip.SetTip(button, hint);
            var face = (Border)button.Content!;
            face.Width = 30;
            face.Padding = default;
            var dots = new Grid { Width = 12, Height = 12, ColumnSpacing = 1, RowSpacing = 1,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            int n = dense ? 3 : 2;
            for (int i = 0; i < n; ++i)
            {
                dots.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
                dots.RowDefinitions.Add(new RowDefinition(GridLength.Star));
            }
            for (int i = 0; i < n * n; i++)
            {
                var dot = new Border { CornerRadius = new CornerRadius(.7), Background = Muted };
                Grid.SetColumn(dot, i % n);
                Grid.SetRow(dot, i / n);
                dots.Children.Add(dot);
            }
            face.Child = dots;
            density.Children.Add(button);
            densities.Add(button);
        }
        filters.Child = Row("*,*,*,*,Auto", group, team, scope, sort, Tool(Glyph.Filter, Ui.L("重置筛选"), Reset));
        filters.Margin = new Thickness(0, 8, 0, 0);
        var local = Tool(Glyph.Star, Ui.L("本地名单"), LocalLists);
        var filterTitle = Label(Text("高级筛选", "More filters"));
        var listTitle = Label(Ui.L("本地名单"));
        filterButton.Content = Row("Auto,Auto", Symbol(Glyph.Filter), filterTitle);
        local.Content = Row("Auto,Auto", Symbol(Glyph.Star), listTitle);
        local.HorizontalContentAlignment = filterButton.HorizontalContentAlignment = HorizontalAlignment.Center;
        filterButton.CornerRadius = local.CornerRadius = new CornerRadius(18);
        count.TextAlignment = TextAlignment.Right;
        count.FontSize = 12;
        var row = Row("2*,Auto,Auto,Auto,Auto,*", search, Pill(order), Pill(density), filterButton, local, count);
        row.ColumnDefinitions[0].MaxWidth = 344;
        void FitToolbar(bool expanded)
        {
            filterTitle.IsVisible = listTitle.IsVisible = expanded;
            ((Grid)filterButton.Content!).ColumnSpacing = ((Grid)local.Content!).ColumnSpacing = expanded ? 7 : 0;
            row.ColumnDefinitions[0].MaxWidth = search.MaxWidth = expanded ? 500 : 344;
            foreach (var button in sorts.Values) button.MinWidth = expanded ? 70 : 50;
        }
        FitToolbar(false);
        row.SizeChanged += (_, e) =>
        {
            if (e.WidthChanged && (e.NewSize.Width >= 1140) != filterTitle.IsVisible)
                FitToolbar(e.NewSize.Width >= 1140);
        };
        return row;
    }

    private void SetDensity(bool dense)
    {
        if (compact == dense) return;
        compact = dense;
        RefreshToolbar();
        RenderRows(reflow: true);
        try
        {
            if (compact) File.WriteAllText(DensityFile, "1");
            else File.Delete(DensityFile);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void RefreshToolbar()
    {
        string[] colors = ["#8FD3F6", "#ABCA14", "#FE2472", "#FFBA07", "#D21217", "#7661E9"];
        for (int i = 0; i < groups.Count; ++i)
        {
            var index = i == groups.Count - 1 ? 0 : i + 1;
            bool selected = group.SelectedIndex == index;
            Highlight(groups[i], selected, selected ? new SolidColorBrush(Color.Parse(colors[i])) : null,
                i is 0 or 1 or 3 ? DarkInk : Brushes.White);
        }
        foreach (var pair in sorts) Highlight(pair.Value, sort.SelectedIndex == pair.Key);
        Highlight(densities[0], !compact);
        Highlight(densities[1], compact);
        filterButton.Background = filters.IsVisible || team.SelectedIndex > 0 || !sorts.ContainsKey(sort.SelectedIndex) ||
            scope.SelectedIndex != (Group.Length == 0 ? 1 : 0) ? Soft : Skin.Surface;
    }
}
