using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

public partial class BiliView
{
    // Reserve the image area during the first measure, independently of image downloads.
    // Changing the window width does not require one SizeChanged/layout pass per tile.
    private sealed class Poster : Decorator
    {
        protected override Size MeasureOverride(Size availableSize)
        {
            var width = double.IsFinite(availableSize.Width) ? availableSize.Width : 256;
            var size = new Size(width, Math.Round(width * .48));
            Child?.Measure(size);
            return size;
        }
    }

    private sealed class RoomTile : Grid
    {
        private static readonly IBrush Live = Brush.Parse("#007CA9"), Loop = Brush.Parse("#6949C5"),
            Still = Brush.Parse("#CF26243D"), Gold = Brush.Parse("#F3A71E");
        private static readonly Cursor Hand = new(StandardCursorType.Hand);
        private static readonly bool Motion = MainWindow.MotionAllowed();
        private readonly TranslateTransform rise = new();
        private readonly ScaleTransform scale = new();
        private readonly Border hint, outline;
        private readonly TextBlock placeholder;
        private readonly Button star, watch;
        private bool? saved;
        internal readonly Room Data;

        internal RoomTile(Room data, bool favorite, Action<Room> open, Action<Room> web, Action<Room> save)
        {
            Data = data;
            DataContext = data;
            Margin = new Thickness(6);
            var cover = Images.Create(data.Cover,400);
            cover.Stretch = Stretch.UniformToFill;
            cover.RenderTransform = scale;
            var initials = StringInfo.GetNextTextElement(data.Group);
            placeholder = Label(data.Group,20,Accent,true);
            placeholder.HorizontalAlignment = HorizontalAlignment.Center;
            placeholder.Margin = new Thickness(14);
            var art = new Grid { Background = Soft, ClipToBounds = true, Children = { placeholder, cover } };
            var tag = data.Rerun ? Appearance.English ? "Rerun · Web" : "轮播 · 网页观看" : data.Status;
            art.Children.Add(new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
                Padding = new Thickness(9,4), CornerRadius = new CornerRadius(7), Margin = new Thickness(10),
                Background = data.Live ? Live : data.Rerun ? Loop : Still,
                Child = Label(tag,12,Brushes.White,true)
            });
            if (data.Online > 0)
                art.Children.Add(new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Padding = new Thickness(8,4), CornerRadius = new CornerRadius(7), Margin = new Thickness(10),
                    Background = Still, Child = Row("Auto,Auto", Symbol(Glyph.People,14,Brushes.White), Label(Viewers(data.Online),12,Brushes.White))
                });
            hint = new Border
            {
                Width = 42, Height = 42, CornerRadius = new CornerRadius(21), Background = Still,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Child = Symbol(data.Rerun ? Glyph.Open : data.Live ? Glyph.Play : Glyph.ArrowClockwise,21,Brushes.White,true), Opacity = 0
            };
            art.Children.Add(hint);
            var identity = Row("Auto,*", Portrait(data.Avatar, initials, 36),
                Column(Label(data.Title,14,Ink,true), Label(data.Meta,12,Muted)));
            identity.Margin = new Thickness(12,9,47,10);
            var contents = Rows("Auto,Auto", new Poster { Child = art }, identity);
            contents.RowSpacing = 0;
            outline = new Border
            {
                BorderThickness = new Thickness(1.5), BorderBrush = Accent,
                CornerRadius = new CornerRadius(16), Opacity = 0
            };
            var surface = new Border
            {
                Background = Skin.Surface, BorderBrush = Skin.CardLine, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(16), ClipToBounds = true, Child = contents
            };
            Children.Add(new Grid
            {
                IsHitTestVisible = false, RenderTransform = rise, Children = { surface, outline }
            });
            watch = new Button
            {
                Name = "BiliWatch", Cursor = Hand,
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
                Template = new FuncControlTemplate<Button>((_,_) => new Border { Background = Brushes.Transparent })
            };
            var verb = data.Live ? Ui.L("观看直播") : data.Rerun ? tag : Ui.L("刷新状态");
            Caption.Describe(watch, $"{verb}  ·  {data.Title}  ·  {RoomLabel(data.Id)}");
            watch.Click += (_,_) => open(data);
            Children.Add(watch);
            star = IconButton(Glyph.Star, "", () => save(data));
            star.Name = "BiliFavorite";
            star.VerticalAlignment = VerticalAlignment.Top;
            var browser = IconButton(Glyph.Open, Ui.L("网页") + "  ·  " + data.Link, () => web(data));
            browser.Name = "BiliWeb";
            browser.VerticalAlignment = VerticalAlignment.Bottom;
            browser.Margin = new Thickness(0,0,9,13);
            browser.Background = Brushes.Transparent;
            Children.Add(star);
            Children.Add(browser);
            Saved(favorite);
            if (!StartupProbe.Active && Motion)
            {
                rise.Transitions = [Tween(TranslateTransform.YProperty)];
                scale.Transitions = [Tween(ScaleTransform.ScaleXProperty), Tween(ScaleTransform.ScaleYProperty)];
                outline.Transitions = [Tween(OpacityProperty)];
                hint.Transitions = [Tween(OpacityProperty)];
            }
            PointerEntered += (_,_) => Hover(true);
            PointerExited += (_,_) => Hover(false);
            watch.GotFocus += (_,e) =>
            {
                if (e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional) Hover(true);
            };
            watch.LostFocus += (_,_) => Hover(IsPointerOver);
            DetachedFromVisualTree += (_,_) => Hover(false);
        }

        internal void Hover(bool value)
        {
            bool active = value && watch.IsEnabled;
            rise.Y = active && Motion ? -2 : 0;
            scale.ScaleX = scale.ScaleY = active && Motion ? 1.045 : 1;
            outline.Opacity = active ? .68 : 0;
            placeholder.Opacity = active ? 0 : 1;
            hint.Opacity = active ? 1 : 0;
        }

        private static DoubleTransition Tween(AvaloniaProperty property) => new()
        {
            Property = property, Duration = TimeSpan.FromMilliseconds(190), Easing = new CubicEaseOut()
        };

        private static Button IconButton(Glyph icon, string tip, System.Action clicked)
        {
            var button = new Button
            {
                Margin = new Thickness(0,9,9,0), Width = 32, Height = 32, Padding = new Thickness(0),
                Classes = { "biliAction" }, CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right, Content = Symbol(icon,17,Muted)
            };
            if (tip.Length > 0) Caption.Describe(button,tip);
            button.Click += (_,_) => clicked();
            return button;
        }

        internal void Saved(bool value)
        {
            if (saved == value) return;
            saved = value;
            star.Content = Symbol(Glyph.Star,18,value ? Gold : Muted,value);
            Caption.Describe(star,value ? Ui.L("取消收藏") : Ui.L("收藏"));
        }

        private static string Viewers(long n) => Appearance.English ? n switch
        {
            >= 1000000 => $"{n / 1000000d:0.#}M", >= 1000 => $"{n / 1000d:0.#}K", _ => n.ToString()
        } : n switch
        {
            >= 100000000 => $"{n / 100000000d:0.#}亿", >= 10000 => $"{n / 10000d:0.#}万", _ => n.ToString()
        };
    }
}
