using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Glyph = FluentIcons.Common.Icon;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48.Members;

public sealed partial class MembersView
{
    private sealed record TeamSection(string Title, string Badge, SolidColorBrush Color, MemberCard[] Entries);
    private sealed record MemberRow(TeamSection Section, int Start, int Columns, bool Compact, bool Wide, bool Expanded)
    {
        internal bool First => Start == 0;
        internal bool Last => Start + Columns >= Section.Entries.Length;
    }
    private readonly bool memberMotion = !StartupProbe.Active && MainWindow.MotionAllowed();
    private TeamSection[] sections = [];

    internal static int ColumnsFor(double width, int current = 0, bool compact = false)
    {
        // Original member grid uses 118px cards / 6px gaps or 88px / 4px.
        // Account for both borders, the right scroll allowance and row inset.
        int gap = compact ? 4 : 6;
        int pitch = (compact ? 88 : 118) + gap;
        int target = Math.Max(3, (int)((width - 26 + gap) / pitch));
        int threshold = current * pitch + 26 - gap;
        return target == current - 1 && width + 10 >= threshold ? current : target;
    }

    // Keep the same number of virtual rows, but avoid a single member marooned
    // on the last row of a wide team. Reserve a minimum number of slots so a
    // one-person search result doesn't turn into a page-wide button.
    private static int TeamColumns(int count, int capacity, bool compact)
    {
        if (capacity < (compact ? 15 : 11)) return capacity;
        int rows = (count + capacity - 1) / capacity;
        return Math.Clamp((count + rows - 1) / rows, compact ? 12 : 8, capacity);
    }

    private static SolidColorBrush TeamColor(string hex) =>
        Color.TryParse("#" + hex, out var color) ? new SolidColorBrush(color) : Skin.Accent;

    private static TeamSection[] Sections(MemberCard[] filtered, bool showGroup, int sort)
    {
        var result = new List<TeamSection>();
        foreach (var section in filtered.GroupBy(c => c.Status == 1
            ? (c.Status, c.Role.Group, c.Role.Team) : (c.Status, Group: "", Team: "")))
        {
            var key = section.Key;
            var active = key.Status == 1;
            var title = active ? string.Join("  ·  ", new[] { showGroup ? key.Group : "", key.Team.ToUpperInvariant() }
                .Where(value => value.Length > 0)) : Ui.L(section.First().Person.State);
            var badge = active ? section.Select(c => c.Role.Badge).FirstOrDefault(s => s.Length > 0) ?? "" : "";
            var color = active ? TeamColor(section.Select(c => c.Role.Color).FirstOrDefault(s => s.Length > 0) ?? "") : Skin.Muted;
            result.Add(new(title.Length == 0 ? Ui.L("未填写") : title, badge, color, MemberFilter.Sort(section, sort)));
        }
        return result.ToArray();
    }

    private void RenderRows(bool reflow = false)
    {
        double width = cards.Bounds.Width;
        if (width <= 0) return;
        // Anchor to a real member. Team headings and partially filled rows make
        // offset / average-row-height inaccurate after a density or width change.
        var scroll = reflow && cards.ItemCount > 0
            ? cards.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault() : null;
        var anchor = scroll is { Offset.Y: > 0 }
            ? cards.GetRealizedContainers().OfType<ListBoxItem>()
                .Where(item => item.TranslatePoint(default, cards) is { } p && p.Y + item.Bounds.Height > 0)
                .OrderBy(item => item.Bounds.Y).FirstOrDefault() : null;
        var old = anchor?.Content as MemberRow;
        double previousTop = anchor?.TranslatePoint(default, cards)?.Y ?? 0;
        columns = ColumnsFor(width, columns, compact);
        var rows = new List<MemberRow>();
        foreach (var section in sections)
        {
            int slots = TeamColumns(section.Entries.Length, columns, compact);
            for (int i = 0; i < section.Entries.Length; i += slots)
                rows.Add(new(section, i, slots, compact, columns >= (compact ? 15 : 11),
                    compact ? columns >= 22 : columns >= 18 && slots <= 15));
        }
        cards.ItemsSource = rows;
        if (rows.Count > 0 && Entrance.Count(cards) == 0) Entrance.Once(cards, tiles: true);
        if (scroll == null || old == null) return;
        int index = rows.FindIndex(r => r.Section == old.Section && r.Start <= old.Start && r.Start + r.Columns > old.Start);
        if (index < 0) return;
        cards.ScrollIntoView(index);
        Dispatcher.UIThread.Post(() =>
        {
            if (lifetime != null && ReferenceEquals(cards.ItemsSource, rows) &&
                cards.ContainerFromIndex(index)?.TranslatePoint(default, cards) is { } p)
                scroll.Offset = new Vector(0, scroll.Offset.Y + p.Y - Math.Max(-90, previousTop));
        }, DispatcherPriority.Loaded);
    }

    private static SolidColorBrush Tint(SolidColorBrush brush, byte alpha)
    {
        var c = brush.Color;
        return new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
    }

    private Control CreateRow(MemberRow row)
    {
        var section = row.Section;
        var grid = new Grid
        {
            Margin = new Thickness(10, 0),
            ColumnSpacing = row.Compact ? 4 : 6,
            // Bound the distance between portraits even on short teams. Larger
            // teams still use the entire available width in every virtual row.
            MaxWidth = row.Columns * (row.Compact ? 204 : 302),
            Height = row.Compact ? (row.Expanded ? 146 : row.Wide ? 138 : 128)
                : (row.Expanded ? 206 : row.Wide ? 196 : 176)
        };
        for (int i = 0; i < row.Columns; ++i)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            if (row.Start + i >= section.Entries.Length) continue;
            var tile = MemberButton(section.Entries[row.Start + i], row.Compact, section.Color, row.Wide, row.Expanded);
            Grid.SetColumn(tile, i);
            grid.Children.Add(tile);
        }
        int top = row.First ? 16 : 0, bottom = row.Last ? 16 : 0;
        var radius = new CornerRadius(top, top, bottom, bottom);
        Control content = grid;
        var stroke = Tint(section.Color, 42);
        if (row.First)
        {
            var header = TeamHeading(section, row.Compact, row.Expanded);
            var pair = Rows("Auto,Auto", header, grid);
            pair.RowSpacing = 0;
            content = pair;
        }
        var thickness = new Thickness(1, row.First ? 1 : 0, 1, row.Last ? 1 : 0);
        return new Border
        {
            Background = Skin.Surface, CornerRadius = radius,
            Margin = new Thickness(0, 0, 4, row.Last ? 14 : 0),
            Child = new Border
            {
                BorderThickness = thickness, BorderBrush = stroke, Background = Tint(section.Color, 13),
                CornerRadius = radius, Padding = new Thickness(0, 0, 0, row.Last ? 6 : 0), Child = content
            }
        };
    }

    private static Control TeamHeading(TeamSection section, bool dense, bool expanded)
    {
        var fallback = Symbol(Glyph.People, dense ? 22 : 28, section.Color, true);
        var badge = new Image { Stretch = Stretch.Uniform, Width = dense ? 32 : 40, Height = dense ? 26 : 32 };
        if (section.Badge.Length > 0)
            Images.Bind(badge, section.Badge, 96, photo => { badge.Source = photo; fallback.IsVisible = photo == null; });
        var title = Label(section.Title, dense ? 14 : 15, Ink, true);
        title.Classes.Add("memberTeam");
        var stripe = new Border { Width = 3, Height = 15, CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center, Background = section.Color };
        var amount = new Border { Child = Label(section.Entries.Length.ToString(), 11, Muted, true),
            Background = Tint(section.Color, 32), Padding = new Thickness(8, 2), CornerRadius = new CornerRadius(14),
            VerticalAlignment = VerticalAlignment.Center };
        var details = Row("Auto,Auto,Auto,Auto", new Grid { Children = { fallback, badge } }, stripe, title, amount);
        details.HorizontalAlignment = HorizontalAlignment.Left;
        return new Border
        {
            Child = details, Background = Tint(section.Color, 20), CornerRadius = new CornerRadius(15, 15, 0, 0),
            Padding = new Thickness(16, 0), Height = dense ? 48 : expanded ? 52 : 64, BorderBrush = Tint(section.Color, 38),
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
    }

    private Button MemberButton(MemberCard card, bool dense, SolidColorBrush teamColor, bool wide = false, bool expanded = false)
    {
        var m = card.Person;
        int size = dense ? (expanded ? 78 : wide ? 70 : 62) : (expanded ? 128 : wide ? 108 : 98);
        bool blocked = MemberFlags.IsBlocked(m.UserId);
        var color = m.TeamColor.Length > 0 && (card.Adjunct || card.Status != 1) ? TeamColor(m.TeamColor) : teamColor;
        var ring = new Border
        {
            Width = size, Height = size, BorderBrush = color, BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(size / 2.0), Background = Skin.Surface,
            Child = Portrait(m.Avatar, m.Initial, size - 4), Opacity = blocked ? .5 : 1
        };
        var portrait = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, Children = { ring } };
        var (rank, year) = ElectionArchive.Result(m);
        if (!blocked && rank is > 0 and < int.MaxValue)
            portrait.Children.Add(RankBadge(rank, dense, color));
        bool local = MemberFlags.IsLocalFollowed(m.UserId), pocket = MemberFlags.IsPocketFollowed(m.UserId);
        if (local || pocket || blocked)
        {
            var flags = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
            void AddFlag(Glyph glyph, IBrush brush) => flags.Children.Add(new Border
            {
                Child = Symbol(glyph, dense ? 13 : 15, brush, true), Background = Skin.Surface,
                CornerRadius = new CornerRadius(14), Padding = new Thickness(3)
            });
            if (blocked) AddFlag(Glyph.Dismiss, Skin.Risk);
            else
            {
                if (local) AddFlag(Glyph.Star, new SolidColorBrush(Color.Parse("#DD8C10")));
                if (pocket) AddFlag(Glyph.PersonHeart, Accent);
            }
            portrait.Children.Add(flags);
        }
        var name = Label(m.Name, (dense ? 12 : 14) + (expanded ? 2 : wide ? 1 : 0), Ink, true);
        name.TextAlignment = TextAlignment.Center;
        name.Margin = new Thickness(0, dense ? 6 : 11, 0, 0);
        var sub = Label(m.Pinyin.Length > 0 ? m.Pinyin : m.Abbr, (dense ? 10 : 11) + (wide ? 1 : 0), Muted);
        sub.TextAlignment = TextAlignment.Center;
        sub.Height = dense ? 15 : 17;
        var body = Column(portrait, name, sub);
        body.Spacing = 2;
        body.Margin = new Thickness(3, 0);
        var tile = ActionButton("", () => Detail(m));
        tile.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        tile.Padding = default;
        tile.Margin = new Thickness(1, 5);
        tile.VerticalAlignment = VerticalAlignment.Stretch;
        tile.Classes.Add("memberTile");
        var extra = m.Nickname.Length>0 ? m.Nickname : m.Birthday;
        body.VerticalAlignment = VerticalAlignment.Center;
        _ = new MemberSpotlight(tile,body,portrait,sub,extra,color,memberMotion);
        string tip = string.Join("   ·   ", new[] { m.Title, m.Nickname, m.Birthday,
            m.Status == 1 ? "" : Ui.L(m.State), blocked ? Ui.L("已屏蔽") : "",
            rank == int.MaxValue ? "" : year > 0 ? $"{year}   #{rank}" : $"#{rank}" }.Where(t => t.Length > 0));
        ToolTip.SetTip(tile, tip);
        AutomationProperties.SetName(tile, tip);
        return tile;
    }

    private static Geometry? crown;
    private static Control RankBadge(int rank, bool dense, IBrush color)
    {
        int width = dense ? 22 : 28;
        var icon = new Avalonia.Controls.Shapes.Path
        {
            Data = crown ??= Geometry.Parse("M 1,5 L 8,9 L 14,1 L 20,9 L 27,5 L 24,18 L 14,25 L 4,18 Z"),
            Stretch = Stretch.Uniform,
            Fill = rank <= 3 ? new SolidColorBrush(Color.Parse("#F0A020")) : color
        };
        var text = Label(rank.ToString(), dense ? 10 : 11, Brushes.White, true);
        text.FontWeight = FontWeight.ExtraBold;
        text.TextAlignment = TextAlignment.Center;
        text.Margin = new Thickness(0, 3, 0, 0);
        return new Grid
        {
            Classes = { "electionRank" }, Width = width, Height = width, Children = { icon, text },
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
        };
    }
}
