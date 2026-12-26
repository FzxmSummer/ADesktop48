using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Avalonia;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

/// <summary>Only the rounded selection clip and hover tint animate. Neither
/// changes the measured text, the interactive hit targets or the feed query.</summary>
internal sealed class FeedTabs : Grid
{
    private static readonly StyledProperty<double> PositionProperty =
        AvaloniaProperty.Register<FeedTabs, double>("Position");
    private static readonly CubicEaseOut Ease = new();
    // This shared brush tracks both themes. Plain Accent over the 11% wash is only 4.43:1 in light mode.
    private readonly IBrush hoverInk = Application.Current?.Resources["SelectedInk"] as IBrush ?? Skin.Ink;
    private static readonly IBrush BiliBlue=Brush.Parse("#00A1D6");
    private readonly StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = 3 };
    private readonly StackPanel selected = new() { Orientation = Orientation.Horizontal, Spacing = 3, IsHitTestVisible = false };
    private readonly RectangleGeometry pill = new() { RadiusX = 18, RadiusY = 18 };
    private readonly List<(Button Button, Border Tint, StackPanel Text)> items = [];
    private int active = -1, pointer = -1;
    private int padding;

    internal FeedTabs(Action<int> choose) : this(
        [(Ui.L("直播"), Glyph.Live), (Ui.L("回放"), Glyph.VideoClip), (Ui.L("公演日程"),Glyph.Mic),
         (Appearance.English ? "Show replays" : "公演回放",Glyph.Play), (Ui.L("B 站"), Glyph.Tv)], choose) { }

    internal FeedTabs((string Title, Glyph Icon)[] options, Action<int> choose)
    {
        Height = 36;
        selected.Clip = pill;
        selected.Background = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.25, 1, RelativeUnit.Relative),
            GradientStops = new GradientStops { new(Color.Parse("#7957ED"), 0), new(Color.Parse("#6048DB"), 1) }
        };
        Children.Add(row);
        Children.Add(selected);
        bool animate = !StartupProbe.Active && MainWindow.MotionAllowed();
        if (animate) Transitions = [Tween(PositionProperty)];
        foreach (var (label, glyph) in options) Add(label, glyph);
        SetPadding(Appearance.English ? 13 : 15);
        DetachedFromVisualTree += (_, _) => Hover(-1);

        void Add(string title, Glyph glyph)
        {
            int index = items.Count;
            var tint = new Border { Background = Skin.Accent, CornerRadius = new CornerRadius(18), Opacity = 0 };
            if (animate) tint.Transitions = [Tween(OpacityProperty)];
            StackPanel Caption(IBrush ink) => new()
            {
                Orientation = Orientation.Horizontal, Spacing = 7, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    glyph==Glyph.Tv ? AboutIcons.BiliMark(18,ink) : new FluentIcon { Icon = glyph, FontSize = 18, Foreground = ink, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = title, FontSize = 14, Foreground = ink, FontWeight = FontWeight.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center }
                }
            };
            var text = Caption(Skin.Muted);
            var button = new Button
            {
                Classes = { "feedTab" }, HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch, CornerRadius = new CornerRadius(18),
                Template = new FuncControlTemplate<Button>((_, _) => new Border { Background = Brushes.Transparent })
            };
            AutomationProperties.SetName(button, title);
            button.Click += (_, _) => choose(index);
            button.PointerEntered += (_, _) => Hover(index);
            button.PointerExited += (_, _) => { if (pointer == index) Hover(-1); };
            button.GotFocus += (_, e) => { if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) Hover(index); };
            button.LostFocus += (_, _) => { if (pointer == index && !button.IsPointerOver) Hover(-1); };
            items.Add((button, tint, text));
            row.Children.Add(new Grid { Children = { tint, text, button } });
            // Clip an identical, opaque white-on-purple caption above the base label.
            // At every point in the slide the glyph and its background change together.
            selected.Children.Add(Caption(Brushes.White));
        }
    }

    private static DoubleTransition Tween(AvaloniaProperty property) => new()
    {
        Property = property, Duration = TimeSpan.FromMilliseconds(200), Easing = Ease
    };

    internal void SetPadding(int pixels)
    {
        if (padding == pixels) return;
        padding = pixels;
        for (int i = 0; i < items.Count; i++)
            items[i].Text.Margin = selected.Children[i].Margin = new Thickness(pixels, 0);
    }

    internal int Hovered => pointer == active ? -1 : pointer;
    internal void Hover(int index)
    {
        int next = index >= 0 && index < items.Count ? index : -1;
        if (pointer == next) return;
        pointer = next;
        UpdateTint();
    }

    internal void Select(int index)
    {
        if (active == index || index < 0 || index >= items.Count) return;
        active = index;
        for (int i = 0; i < items.Count; i++) items[i].Button.Classes.Set("active", i == index);
        UpdateTint();
        SetValue(PositionProperty, (double)index);
    }

    private void UpdateTint()
    {
        for (int i = 0; i < items.Count; ++i)
        {
            var (_, tint, text) = items[i];
            bool hover = i == Hovered;
            tint.Opacity = hover ? .11 : 0;
            var ink=hover ? hoverInk : Skin.Muted;
            ((TextBlock)text.Children[1]).Foreground=ink;
            if (text.Children[0] is FluentIcon symbol) symbol.Foreground=ink;
            else if (text.Children[0] is Avalonia.Controls.Shapes.Path mark) mark.Fill=hover ? hoverInk : BiliBlue;
        }
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var size = base.ArrangeOverride(finalSize);
        PlacePill();
        return size;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PositionProperty) PlacePill();
    }

    private void PlacePill()
    {
        if (row.Children.Count == 0) return;
        double position = Math.Clamp(GetValue(PositionProperty), 0, row.Children.Count - 1);
        int from = (int)position;
        var a = row.Children[from].Bounds;
        var b = row.Children[Math.Min(from + 1, row.Children.Count - 1)].Bounds;
        double t = position - from;
        var bounds = new Rect(a.X + (b.X - a.X) * t, 0, a.Width + (b.Width - a.Width) * t, Height);
        if (pill.Rect == bounds) return;
        pill.Rect = bounds;
        selected.InvalidateVisual();
    }
}
