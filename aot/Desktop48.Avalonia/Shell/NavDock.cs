using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

// The pill always tracks the selected page. Hover and press affect only the art,
// never a button's size or the pointer hit region. Width follows the route count.
internal sealed class NavDock : Border
{
    private const int Step = 70, Cell = Step - 4;
    private readonly StackPanel row = new() { Orientation = Orientation.Horizontal, Spacing = 4 };
    private readonly TranslateTransform marker = new();
    private readonly Border focus;
    private readonly List<DockTile> tiles = [];
    // As in JamesnetGroup/navigationbar, one moving selection and separate
    // icon/caption transitions. Keep labels readable and movement within the pill.
    private static readonly SplineEasing Glide = new(.36, .04, .22, 1);
    private static readonly CubicEaseInOut SelectEase = new();
    private static readonly SplineEasing Lift = new(.24, 1.32, .48, 1);

    internal NavDock()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        Background = Skin.Surface;
        CornerRadius = new CornerRadius(23);
        Padding = new Thickness(6, 5);
        BorderBrush = Skin.Line;
        BorderThickness = new Thickness(1);
        BoxShadow = BoxShadows.Parse("0 4 16 0 #14645A9D");
        focus = new Border
        {
            Name = "DockMarker", Width = Cell, Height = 54, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(16),
            HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = marker,
            Background = Skin.Soft, IsHitTestVisible = false
        };
        Child = new Grid { Children = { focus, row } };
    }

    internal void Add(string label, Glyph glyph, Button button, Border? badge)
    {
        var tile = new DockTile(label, glyph, button);
        tiles.Add(tile);
        if (badge != null) tile.CellView.Children.Add(badge);
        row.Children.Add(tile.CellView);
    }

    internal int Selected { get; private set; } = -1;
    internal double MarkerPosition => marker.X / Step;
    internal void Select(int index)
    {
        if (Selected == index) return;
        if (Selected >= 0) tiles[Selected].Select(false);
        Selected = index;
        focus.IsVisible = index >= 0;
        if (index < 0) return;
        tiles[index].Select(true);
        marker.X = index * Step;
    }

    internal void EnableMotion()
    {
        marker.Transitions = [Tween(TranslateTransform.XProperty, 290, Glide)];
        foreach (var tile in tiles) tile.EnableMotion();
    }

    internal void PreviewHover(int index)
    {
        if (!StartupProbe.Active) return;
        for (int i = 0; i < tiles.Count; i++) tiles[i].Hover(i == index);
    }

    private static DoubleTransition Tween(AvaloniaProperty property, int ms, Easing? easing = null) =>
        new() { Property = property, Duration = TimeSpan.FromMilliseconds(ms), Easing = easing ?? new CubicEaseOut() };

    private sealed class DockTile
    {
        private readonly Button button;
        private readonly FluentIcon icon;
        private readonly Border tint = new()
        {
            CornerRadius = new CornerRadius(16), Opacity = 0, IsHitTestVisible = false, Background = Skin.Hover
        };
        private readonly ScaleTransform scale = new();
        private readonly TranslateTransform rise = new(), caption = new();
        private readonly SolidColorBrush ink = new(Skin.Muted.Color);
        private bool current, over;
        internal Grid CellView { get; }

        internal DockTile(string label, Glyph glyph, Button target)
        {
            button = target;
            icon = new FluentIcon
            {
                Icon = glyph, FontSize = 22, HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = ink, RenderTransformOrigin = new RelativePoint(.5, 1, RelativeUnit.Relative),
                RenderTransform = new TransformGroup { Children = { scale, rise } }
            };
            button.Content = new StackPanel
            {
                Spacing = 3, IsHitTestVisible = false, Children = { icon,
                    new TextBlock { Text = label, FontSize = 12, Foreground = ink, RenderTransform = caption,
                        HorizontalAlignment = HorizontalAlignment.Center } }
            };
            CellView = new Grid { Width = Cell, Height = 54, Children = { tint, button } };
            button.AttachedToVisualTree += (_, _) => { Appearance.Changed += UpdateColor; UpdateColor(); };
            button.DetachedFromVisualTree += (_, _) => Appearance.Changed -= UpdateColor;
            button.PointerEntered += (_, _) => Hover(true);
            button.PointerExited += (_, _) => Hover(false);
            button.PropertyChanged += (_, e) =>
            {
                if (e.Property == Button.IsPressedProperty) UpdateArt();
            };
        }

        internal void EnableMotion()
        {
            scale.Transitions = [Tween(ScaleTransform.ScaleXProperty, 210, Lift), Tween(ScaleTransform.ScaleYProperty, 210, Lift)];
            rise.Transitions = [Tween(TranslateTransform.YProperty, 245, SelectEase)];
            caption.Transitions = [Tween(TranslateTransform.YProperty, 230, SelectEase)];
            ink.Transitions = [new ColorTransition { Property = SolidColorBrush.ColorProperty,
                Duration = TimeSpan.FromMilliseconds(165), Easing = SelectEase }];
            tint.Transitions = [Tween(OpacityProperty, 145)];
        }

        internal void Select(bool active)
        {
            current = active;
            button.Classes.Set("active", active);
            icon.IconVariant = active ? IconVariant.Filled : IconVariant.Regular;
            UpdateArt();
        }

        internal void Hover(bool active)
        {
            if (over == active) return;
            over = active;
            UpdateArt();
        }

        private void UpdateColor() => ink.Color = (current ? Skin.SelectedInk : over ? Skin.Accent : Skin.Muted).Color;

        private void UpdateArt()
        {
            tint.Opacity = current ? 0 : over || button.IsPressed ? 1 : 0;
            UpdateColor();
            rise.Y = current ? -2 : 0;
            caption.Y = current ? -1 : 0;
            if (scale.Transitions != null || StartupProbe.Active)
                scale.ScaleX = scale.ScaleY = button.IsPressed ? .93 : over ? 1.14 : 1;
        }
    }
}
