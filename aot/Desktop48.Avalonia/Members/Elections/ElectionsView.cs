using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Glyph = FluentIcons.Common.Icon;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48.Members;

public sealed class ElectionsView : UserControl
{
    private readonly Election[] years = ElectionArchive.Years.Reverse().ToArray();
    private readonly ComboBox year = new() { MinWidth = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly TextBlock title = Label("", 22, Ink, true);
    private readonly TextBlock caption = Label("", 13, Muted);
    private readonly TextBlock info = Label("", 13, Muted);
    private readonly TextBox search = SearchField(Ui.L("搜索姓名 / 团体"));
    private readonly SheetPage sheet = new();
    private readonly ContentControl podium = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private readonly Button older, newer, main, newcomer;
    private readonly ListBox rankings;
    private readonly StackPanel empty;
    private readonly ContentControl legends = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private Entry[] results = [];
    private int columns = 1;
    private bool newcomers;
    private int highlightedRank;
    private (int Year, bool Newcomers, string Term)? lastFilter;
    private Election Current => years[Math.Max(0, year.SelectedIndex)];

    private readonly Action<long> showDirectory;
    internal ElectionsView(Action<long> showDirectory)
    {
        this.showDirectory = showDirectory;
        year.ItemsSource = years.Select(y => y.Year.ToString()).ToArray();
        older = Tool(Glyph.ChevronLeft, Ui.L("上一届"), () => year.SelectedIndex++);
        newer = Tool(Glyph.ChevronRight, Ui.L("下一届"), () => year.SelectedIndex--);
        main = ActionButton(Ui.L("总选排名"), () => { newcomers = false; Filter(); });
        newcomer = ActionButton(Ui.L("新人榜"), () => { newcomers = true; Filter(); });
        var header = Row("Auto,*,Auto,Auto,Auto", MemberSwitch(true,()=>showDirectory(0)), Column(title, caption), older, year, newer);
        var tabs = Row("Auto,Auto,2*,*", main, newcomer, info, search);
        tabs.ColumnDefinitions[3].MinWidth = 225;
        tabs.ColumnDefinitions[3].MaxWidth = 420;
        rankings = VirtualList<Entry[]>(entries => columns == 1 ? Ranking(entries[0]) :
            Row("*,*", Ranking(entries[0]), entries.Length == 2 ? Ranking(entries[1]) : new Border()));
        bool queued = false;
        rankings.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || queued) return;
            queued = true;
            // ScrollIntoView can synchronously run layout. Finish applying the new
            // window insets before switching between the one- and two-column lists.
            Dispatcher.UIThread.Post(() =>
            {
                queued = false;
                if (rankings.IsAttachedToVisualTree()) ArrangeRankings();
            }, DispatcherPriority.Loaded);
        };
        empty = EmptyState(Glyph.PeopleSearch, Ui.L("本届榜单中没有匹配的成员"), Ui.L("清除搜索"), () => search.Clear());
        var table = Rows("Auto,*", legends, new Grid { Children = { rankings, empty } });
        table.RowSpacing = 7;
        var page = Rows("Auto,Auto,Auto,*", header, podium, tabs, table);
        Content = sheet.WithContent(page);
        year.SelectionChanged += (_, _) => ShowEdition();
        search.TextChanged += (_, _) =>
        {
            delay.Stop();
            if (string.IsNullOrWhiteSpace(search.Text)) Filter(); else delay.Start();
        };
        delay.Tick += (_, _) => Filter();
        DetachedFromVisualTree += (_, _) => delay.Stop();
        AttachedToVisualTree += (_, _) => Filter();
        year.SelectedIndex = 0;
        KeyDown += (_, e) =>
        {
            if (sheet.IsOpen) return;
            if (e.Key == Key.Escape) search.Clear();
            else if (e.Key == Key.F && e.KeyModifiers.HasFlag(KeyModifiers.Control)) { search.Focus(); search.SelectAll(); }
        };
    }

    private void ShowEdition()
    {
        if (year.SelectedIndex < 0) return;
        older.IsEnabled = year.SelectedIndex < years.Length - 1;
        newer.IsEnabled = year.SelectedIndex > 0;
        title.Text = Current.Theme;
        newcomer.IsVisible = Current.Newcomers.Length != 0;
        if (!newcomer.IsVisible) newcomers = false;
        Filter();
    }

    private void Filter()
    {
        delay.Stop();
        var term = search.Text?.Trim() ?? "";
        var key = (Current.Year, newcomers, term);
        if (lastFilter == key) return;
        highlightedRank=0;
        var list = newcomers ? Current.Newcomers : Current.Members;
        var showTop = term.Length == 0 && list.Length >= 3;
        bool editionChanged = lastFilter?.Year != Current.Year || lastFilter?.Newcomers != newcomers;
        if (editionChanged)
        {
            caption.Text = Appearance.English
                ? $"Edition {Current.Ordinal}    ·    {Current.Date.Replace('-', '.')}    ·    {list.Length} members"
                : newcomers ? $"第 {Current.Ordinal} 届    ·    {Current.Date.Replace('-', '.')}    ·    新人榜 {list.Length} 人"
                    : Current.Caption;
        }
        if (showTop && (editionChanged || podium.Content == null))
            podium.Content = Row("*,*,*", Medal(list[1]), Medal(list[0]), Medal(list[2]));
        if (!showTop) podium.Content = null;
        podium.IsVisible = showTop;
        lastFilter = key;
        main.Classes.Set("primary", !newcomers);
        newcomer.Classes.Set("primary", newcomers);
        results = showTop ? list[3..] : list.Where(m => m.Name.Contains(term) ||
            m.Group.Contains(term, StringComparison.OrdinalIgnoreCase)).ToArray();
        ArrangeRankings(filtered: true, editionChanged);
        var count = showTop ? list.Length : results.Length;
        info.Text = Appearance.English ? $"  {count} members   ·   Select a member for past results" : $"  {count} 人   ·   点击成员查看历届名次";
        empty.IsVisible = count == 0;
    }

    private static string VoteCount(string text) => Appearance.English && text.EndsWith(" 票", StringComparison.Ordinal)
        ? text[..^2] + " votes" : Ui.L(text);

    // The cached page and its virtualized rows share these brushes. Theme changes
    // update existing medals without holding references to any control or page.
    private static readonly (IBrush Label, IBrush Fill, IBrush Line)[] Medals =
    [
        (Tone("#94600A","#FFD579"), Tone("#FFF9E9","#382D22"), Tone("#F6D585","#765933")),
        (Tone("#486491","#B7D2FF"), Tone("#F0F5FF","#222E46"), Tone("#D3E2FB","#435E88")),
        (Tone("#A44920","#FFB590"), Tone("#FFF2EB","#39272A"), Tone("#F5D5C3","#75483A"))
    ];
    private static readonly IBrush Rising = Tone("#147254","#77E1BF");

    private static SolidColorBrush Tone(string day, string night)
    {
        var light = Color.Parse(day);
        var dark = Color.Parse(night);
        var brush = new SolidColorBrush(Appearance.Dark ? dark : light);
        Appearance.Changed += () => brush.Color = Appearance.Dark ? dark : light;
        return brush;
    }

    private Button Medal(Entry member)
    {
        var (color, fill, line) = Medals[member.Rank switch { 1 => 0, 2 => 1, _ => 2 }];
        var label = Row("Auto,*", Symbol(member.Rank == 1 ? Glyph.Crown : Glyph.Medal, 18, color, true),
            Label(Ui.L(member.MedalLabel) + "   " + member.Group, 12, color, true));
        var votes = Label(VoteCount(member.VoteText), 12, Muted);
        var details = Rows("Auto,Auto,Auto", label, Label(member.Name, 19, Ink, true), votes);
        details.VerticalAlignment = VerticalAlignment.Center;
        details.ColumnDefinitions = new ColumnDefinitions("*,Auto");
        details.RowSpacing = 3;
        // Compact cards stack the count. When there's room, line up the three
        // counts on the right without replacing the portrait or the button.
        bool wide = false;
        details.SizeChanged += (_, e) =>
        {
            bool next = e.NewSize.Width >= 300;
            if (wide == next) return;
            wide = next;
            Grid.SetColumn(votes, wide ? 1 : 0);
            Grid.SetRow(votes, wide ? 0 : 2);
            Grid.SetRowSpan(votes, wide ? 3 : 1);
            details.ColumnSpacing = wide ? 12 : 0;
            votes.FontSize = wide ? 14 : 12;
            votes.Foreground = wide ? color : Muted;
        };
        var portrait = new Border { Child = Portrait(member.Avatar, member.Initial, 64), BorderBrush = color,
            BorderThickness = new Thickness(1.5), Padding = new Thickness(3), CornerRadius = new CornerRadius(42) };
        var body = Row("Auto,*", portrait, details);
        body.ColumnSpacing = 13;
        var button = Tile(body, () => History(member));
        button.Padding = new Thickness(18, 14);
        button.Background = fill;
        button.BorderBrush = line;
        Mark(button,member);
        return button;
    }

    private Grid Legend()
    {
        var legend = RankingLine(Label(Ui.L("名次"), 12, Muted), new Border(), Label(Ui.L("成员"), 12, Muted),
            Label(Ui.L("团体"), 12, Muted), Ui.L("分组"), Ui.L("较上届"), Muted, Label(Ui.L("公布票数"), 12, Muted), 12);
        legend.Margin = new Thickness(17, 0);
        return legend;
    }

    private void ArrangeRankings(bool filtered = false, bool editionChanged = false)
    {
        int next = rankings.Bounds.Width >= 1580 && results.Length > 1 ? 2 : 1;
        if (!filtered && next == columns) return;
        if (next != columns || editionChanged)
            legends.Content = next == 1 ? Legend() : Row("*,*", Legend(), Legend());
        // Preserve the first visible member when resizing between one and two columns.
        int anchor = 0;
        if (!filtered && rankings.GetRealizedContainers().OfType<ListBoxItem>()
            .Where(item => item.TranslatePoint(default, rankings) is { } p && p.Y + item.Bounds.Height > 0)
            .MinBy(item => item.Bounds.Y)?.Content is Entry[] { Length: > 0 } visible)
            anchor = Math.Max(0, Array.IndexOf(results, visible[0]));
        columns = next;
        rankings.ItemsSource = results.Chunk(columns).ToArray();
        if (results.Length != 0) rankings.ScrollIntoView(anchor / columns);
    }

    // Compose the header and realized items from the same columns. Rookies have
    // no tier or movement, and the first election has no previous result.
    private Grid RankingLine(Control rank, Control avatar, Control name, TextBlock group, string tier,
        string change, IBrush trend, TextBlock votes, int fontSize)
    {
        votes.TextAlignment = TextAlignment.Right;
        if (newcomers)
        {
            group.TextAlignment = TextAlignment.Center;
            return Row("45,45,*,*,*", rank, avatar, name, group, votes);
        }
        var section = Label(tier, fontSize, Muted);
        if (Current.Ordinal == 1)
            return Row("45,45,1.2*,*,*,*", rank, avatar, name, group, section, votes);
        var movement = Label(change, fontSize, trend);
        movement.TextAlignment = TextAlignment.Center;
        var row = Row("45,45,1.2*,*,*,*,0.8*", rank, avatar, name, group, section, movement, votes);
        row.ColumnDefinitions[6].MinWidth = 145;
        return row;
    }

    private Control Ranking(Entry member)
    {
        var votes = Label(VoteCount(member.VoteText), 14, member.Votes == null ? Muted : Ink);
        var change = member.Change;
        var trend = change.StartsWith('↑') ? Rising : change.StartsWith('↓') ? Skin.Risk :
            change == "持平" ? Muted : Accent;
        var row = RankingLine(Label(member.RankText, 17, Accent, true),
            Portrait(member.Avatar, member.Initial, 38), Label(member.Name, 15, Ink, true),
            Label(member.Group, 13, Muted), Ui.L(member.Section), Ui.L(change), trend, votes, 13);
        var button = Tile(row, () => History(member));
        button.Padding = new Thickness(16, 9);
        Mark(button,member);
        return button;
    }

    private void Mark(Button button,Entry member)
    {
        if (member.Rank!=highlightedRank) return;
        button.Name="RankTarget";
        button.Tag=member.UserId;
        button.Background=Skin.Soft;
        button.BorderBrush=Skin.Accent;
        button.BorderThickness=new Thickness(2);
    }

    internal void GoTo(RecordYear result)
    {
        newcomers = false;
        search.Clear();
        year.SelectedIndex = Array.FindIndex(years, y => y.Year == result.Year);
        Filter();
        highlightedRank=result.Rank;
        if (Current.Members is [var first,var second,var third,..])
            podium.Content=Row("*,*,*",Medal(second),Medal(first),Medal(third));
        ArrangeRankings(filtered:true);
        sheet.Close();
        Dispatcher.UIThread.Post(() =>
        {
            if (Current.Year != result.Year || !rankings.IsAttachedToVisualTree() || highlightedRank!=result.Rank) return;
            int index=Array.FindIndex(results,r=>r.Rank==result.Rank);
            if(results.Length==0) return;
            int row=Math.Max(0,index)/columns;
            rankings.ScrollIntoView(row);
            if(index>=0 && rankings.ContainerFromIndex(row) is Control item &&
                rankings.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() is { } viewport &&
                item.TranslatePoint(default,viewport) is { } point)
                viewport.Offset=new Vector(0,viewport.Offset.Y+point.Y-(viewport.Viewport.Height-item.Bounds.Height)/2);
        },DispatcherPriority.Loaded);
    }

    private void History(Entry member)
    {
        var records = ElectionArchive.History(member.UserId.ToString()).ToArray();
        var history = new StackPanel { Spacing = 9, Margin = new Thickness(0, 0, 6, 0) };
        var summary = records.Length == 0 ? Ui.L("暂未入选总选正榜") :
            Appearance.English ? $"{records.Length} appearances   ·   Best rank  #{records.Min(x => x.Rank)}" :
            $"入选 {records.Length} 次   ·   最佳名次  第 {records.Min(x => x.Rank)} 名";
        history.Children.Add(Row("Auto,*", Portrait(member.Avatar, member.Initial, 52),
            Column(Label(member.Name, 17, Ink, true), Label(summary, 13, Muted))));
        if (member.UserId>0)
        {
            var view=Tool(Glyph.Person,Appearance.English ? "View member profile" : "查看成员名片",
                () => { sheet.Close(); showDirectory(member.UserId); },true,true);
            view.Name="RankProfile";
            history.Children.Add(view);
        }
        foreach (var record in records)
        {
            var left = Column(Label(record.Year.ToString(), 16, Ink, true), Label(record.Theme, 12, Muted));
            var right = Column(Label(Appearance.English ? $"#{record.Rank}" : $"第 {record.Rank} 名", 16, Accent, true),
                Label(VoteCount(record.Votes), 12, Muted));
            history.Children.Add(Tile(Row("*,Auto,Auto", left, right, Symbol(Glyph.ChevronRight, 15, Muted)), () =>
            {
                GoTo(record);
            }));
        }
        sheet.Show(Ui.L("总选履历"), history);
    }
}
