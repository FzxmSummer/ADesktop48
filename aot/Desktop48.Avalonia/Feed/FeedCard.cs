using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Rendering;
using Avalonia.VisualTree;
using Desktop48.Members;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

// One drawing surface per card. Only actionable elements have button templates and focus stops.
internal sealed class FeedCard : Control, ICustomHitTest
{
    private readonly List<Button> Children = [];
    private static readonly Typeface Regular = new("Microsoft YaHei UI");
    private static readonly Typeface Bold = new("Microsoft YaHei UI", weight: FontWeight.SemiBold);
    private static readonly Pen Edge = new(Skin.CardLine);
    private static readonly Pen HoverPen = new(Accent, 1.5);
    private static readonly Pen FocusPen = new(Accent, 2);
    private static readonly Pen Star = new(Brush.Parse("#FFBB42"), 2);
    private static readonly IBrush StarFill = Brush.Parse("#FBA825");
    private static readonly IBrush Overlay = Brush.Parse("#940E0E25");
    private static readonly IBrush Glow = Brush.Parse("#50FFFFFF");
    private static readonly IBrush PlaceholderInk = Brush.Parse("#B0A4ED");
    private static readonly LinearGradientBrush Fade = new()
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0,1,RelativeUnit.Relative),
        GradientStops = [new(Colors.Transparent, 0), new(Color.Parse("#C40D1023"), 1)]
    };
    private static readonly LinearGradientBrush Placeholder = new()
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
        GradientStops = [new(Color.Parse("#E9E3FF"), 0), new(Color.Parse("#E2E8FA"), 1)]
    };
    private static readonly LinearGradientBrush NightPlaceholder = new()
    {
        StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
        GradientStops = [new(Color.Parse("#403659"), 0), new(Color.Parse("#252941"), 1)]
    };
    private static readonly IBrush NightGlow = Brush.Parse("#0DFFFFFF");
    private static readonly FormattedText Mark = Text("48", 43, PlaceholderInk, true);
    private static readonly FormattedText Followed = Text(Ui.L("★ 已关注"), 11, Brushes.White, true);
    private static readonly StreamGeometry Play = StreamGeometry.Parse("M -5 -8 L 8 0 L -5 8 Z");
    internal static readonly StyledProperty<double> HoverProgressProperty =
        AvaloniaProperty.Register<FeedCard, double>(nameof(HoverProgress));
    internal double HoverProgress
    {
        get => GetValue(HoverProgressProperty);
        private set => SetValue(HoverProgressProperty, value);
    }
    static FeedCard() => AffectsRender<FeedCard>(HoverProgressProperty);
    private readonly Broadcast data;
    private readonly Button play;
    private Button? keyboardFocus;
    private readonly IBrush badgeFill;
    private readonly FormattedText badge, caption, host, title, date;
    private Bitmap? cover;
    private int requestSize;
    private bool motion;
    private double Lift => motion ? -2 * HoverProgress : 0;
    bool ICustomHitTest.HitTest(Point point) => new Rect(Bounds.Size).Contains(point);

    internal FeedCard(Broadcast item, Action<Broadcast,bool> resolve, Action<Button,Broadcast> menu)
    {
        data = item;
        AttachedToVisualTree += (_, _) => { Appearance.Changed += UpdateFace; UpdateFace(); };
        DetachedFromVisualTree += (_, _) =>
        {
            Appearance.Changed -= UpdateFace;
            SetKeyboardFocus(null);
            Transitions = null;
            ClearValue(HoverProgressProperty);
        };
        badgeFill = Brush.Parse(item.Color);
        badge = Text(Ui.L(item.Badge), 11.5, Brushes.White, true);
        title = Text(item.Title, item.IsShow ? 16 : 15, Ink, true);
        host = item.IsShow ? Text(item.Host.Length > 0 && item.Host != item.Title ? item.Host : item.Group, 13, Muted)
            : Text(item.Host, 13, Brushes.White, true);
        caption = Text(Appearance.English ? item.Caption.Replace(" 人气", " popularity") : item.Caption, 11.5,
            item.IsShow ? Muted : Brushes.White);
        date = Text(item.Date, item.IsShow ? 13 : 12, item.IsShow ? Accent : Muted, item.IsShow);
        play = new CardButton(null);
        play.Click += (_, _) => resolve(item, false);
        play.IsEnabled = item.CanPlay;
        if (!item.CanPlay) play.Cursor = Cursor.Default;
        play.VerticalAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetName(play, (item.CanPlay ? Ui.L("播放 ") : Ui.L("未开始 ")) + item.FullTitle);
        ToolTip.SetTip(play, item.FullTitle);
        Children.Add(play);
        if (item.Personal)
        {
            var more = CardAction(Glyph.MoreHorizontal, Ui.L("更多成员操作"), () => { });
            more.Click += (_, _) => menu(more, item);
            Children.Add(more);
        }
        if (item.CanPlay)
        {
            var action=CardAction(item.IsLive ? Glyph.Record : Glyph.ArrowDownload, Ui.L(item.Action), () => resolve(item,true));
            if(item.IsLive)
                action.Signal=new RecordSignal(action,()=>Media.MediaHub.Recording(item.RecordingKey),action.InvalidateVisual);
            Children.Add(action);
        }
        foreach (var button in Children)
        {
            LogicalChildren.Add(button);
            VisualChildren.Add(button);
        }
    }

    // A click also focuses a Button. Keep its keyboard behavior without pinning
    // the play overlay or the action tint after the pointer leaves.
    private void SetKeyboardFocus(Button? button)
    {
        if (keyboardFocus == button) return;
        keyboardFocus?.InvalidateVisual();
        keyboardFocus = button;
        keyboardFocus?.InvalidateVisual();
        InvalidateVisual();
    }

    // Keep one hover target across the poster and its nested action buttons. A transition
    // starts at the current interpolated value even when the pointer reverses mid-flight.
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsPointerOverProperty && !StartupProbe.Active &&
            this.IsAttachedToVisualTree() && data.CanPlay)
        {
            motion = MainWindow.MotionAllowed();
            if (motion)
                Transitions ??= [new DoubleTransition { Property = HoverProgressProperty,
                    Duration = TimeSpan.FromMilliseconds(200), Easing = new CubicEaseOut() }];
            else Transitions = null;
            HoverProgress = IsPointerOver ? 1 : 0;
        }
        else if (change.Property == HoverProgressProperty)
        {
            for (int i = 1; i < Children.Count; i++) Children[i].InvalidateVisual();
        }
    }

    internal void PreviewHover(bool active)
    {
        if (!StartupProbe.Active) return;
        motion = true;
        HoverProgress = active && data.CanPlay ? 1 : 0;
    }

    private FontFamily currentFamily = Regular.FontFamily;
    private void UpdateFace()
    {
        var family = Appearance.Font;
        if (family != currentFamily)
        {
            currentFamily = family;
            badge.SetFontFamily(family);
            caption.SetFontFamily(family);
            host.SetFontFamily(family);
            title.SetFontFamily(family);
            date.SetFontFamily(family);
            InvalidateArrange();
        }
        InvalidateVisual();
    }

    private static CardButton CardAction(Glyph icon, string name, Action invoke)
    {
        var button = new CardButton(icon);
        button.Click += (_, _) => invoke();
        ToolTip.SetTip(button, name);
        AutomationProperties.SetName(button, name);
        return button;
    }

    // Real buttons keep keyboard, click capture and accessibility behavior. Painting these
    // small glyphs directly avoids three Fluent visual trees per card on each page switch.
    private sealed class CardButton(Glyph? icon) : Button
    {
        private static readonly Cursor Hand = new(StandardCursorType.Hand);
        private static readonly Pen Normal = new(Muted, 1.5, lineCap: PenLineCap.Round);
        private static readonly Pen Active = new(Accent, 1.5, lineCap: PenLineCap.Round);
        internal RecordSignal? Signal;
        protected override Type StyleKeyOverride => typeof(CardButton);
        static CardButton()
        {
            CursorProperty.OverrideDefaultValue<CardButton>(Hand);
            AffectsRender<CardButton>(IsPointerOverProperty, IsPressedProperty);
        }
        protected override void OnGotFocus(FocusChangedEventArgs e)
        {
            base.OnGotFocus(e);
            if (Parent is FeedCard card)
                card.SetKeyboardFocus(e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional ? this : null);
        }
        protected override void OnLostFocus(FocusChangedEventArgs e)
        {
            base.OnLostFocus(e);
            if (Parent is FeedCard card && card.keyboardFocus == this) card.SetKeyboardFocus(null);
        }
        protected override void OnPointerPressed(PointerPressedEventArgs e)
        {
            // A click on an already tab-focused button does not raise GotFocus again.
            if (Parent is FeedCard card) card.SetKeyboardFocus(null);
            base.OnPointerPressed(e);
        }
        public override void Render(DrawingContext dc)
        {
            var card = Parent as FeedCard;
            bool active = IsPointerOver || IsPressed || card?.keyboardFocus == this;
            IBrush fill = active && icon.HasValue ? Soft : Brushes.Transparent;
            dc.DrawRectangle(fill, null, new Rect(Bounds.Size), 10, 10);
            if (!icon.HasValue) return;
            var p = active ? Active : Normal;
            var color = active ? Accent : Muted;
            double lift = card?.Lift ?? 0;
            using var translate = dc.PushTransform(Matrix.CreateTranslation(14.5, 14 + lift));
            switch (icon.Value)
            {
                case Glyph.MoreHorizontal:
                    for (int i=-1; i<=1; i++) dc.DrawEllipse(color,null,new Point(5*i,0),1.25,1.25);
                    break;
                case Glyph.Record:
                    Signal?.Draw(dc,active);
                    break;
                default:
                    dc.DrawLine(p,new Point(0,-6),new Point(0,3));
                    dc.DrawLine(p,new Point(-4,-1),new Point(0,3));
                    dc.DrawLine(p,new Point(4,-1),new Point(0,3));
                    dc.DrawLine(p,new Point(-6,6),new Point(6,6));
                    break;
            }
        }
    }

    private static FormattedText Text(string value, double size, IBrush brush, bool bold = false) =>
        new(value.ReplaceLineEndings(" "), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, bold ? Bold : Regular, size, brush)
        { MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };

    internal const int ShowDetails = 89, LiveDetails = 67;
    internal static double CoverHeight(double width, bool show) =>
        Math.Round(show ? width * 9 / 16 : width);
    internal string EntryId => data.Id;
    private int DetailsHeight => data.IsShow ? ShowDetails : LiveDetails;
    private double CardHeight(double width) => CoverHeight(width, data.IsShow) + DetailsHeight;
    protected override Size MeasureOverride(Size available)
    {
        var width = double.IsFinite(available.Width) ? available.Width : 228;
        var height = CardHeight(width);
        play.Measure(new Size(width, height));
        for (int i = 1; i < Children.Count; i++) Children[i].Measure(new Size(29,28));
        return new Size(width, height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        play.Arrange(new Rect(size));
        for (int i = 1; i < Children.Count; i++) Children[i].Arrange(new Rect(size.Width - 6 - 29*i, size.Height-35, 29,28));
        if (data.Cover.Length != 0)
        {
            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
            var target = size.Width * scale;
            int width = target <= 275 ? 288 : target <= 405 ? 400 : target <= 530 ? 544 : 720;
            if (requestSize != width)
            {
                requestSize = width;
                Images.Bind(this, data.Cover, width, Updated);
            }
        }
        title.MaxTextWidth = Math.Max(1,size.Width-26);
        caption.MaxTextWidth = Math.Max(1,size.Width*.44);
        host.MaxTextWidth = Math.Max(1, data.IsShow ? size.Width-26 : size.Width-32-caption.Width);
        if (data.IsShow) caption.MaxTextWidth = Math.Max(1,size.Width-151-(Children.Count-1)*29);
        date.MaxTextWidth = Math.Max(1,size.Width-20-(Children.Count-1)*29);
        return size;
    }

    private void Updated(Bitmap? image) { cover = image; InvalidateVisual(); }

    public override void Render(DrawingContext dc)
    {
        var w = Bounds.Width;
        var h = Bounds.Height-DetailsHeight;
        if (w <= 1 || h <= 1) return;
        double hover = HoverProgress;
        double playHint = keyboardFocus == play ? 1 : hover;
        double zoom = motion ? 1 + .05 * hover : 1;
        var follows = data.Personal && MemberFlags.IsFollowed(data.HostId);
        var bounds = new RoundedRect(new Rect(Bounds.Size).Deflate(1), 15);
        var picture = new Rect(0,0,w,h);
        // Only move the paint. Layout and the full-size play button stay still.
        using var lift = dc.PushTransform(Matrix.CreateTranslation(0, Lift));
        using (dc.PushClip(bounds))
        {
            dc.FillRectangle(Skin.Surface, new Rect(Bounds.Size));
            if (cover != null)
            {
                var image = cover.Size;
                double k = Math.Min(image.Width/w, image.Height/h) / zoom;
                dc.DrawImage(cover, new Rect((image.Width-w*k)/2,(image.Height-h*k)/2,w*k,h*k),picture);
            }
            else
            {
                using var crop = dc.PushClip(picture);
                var glow = Appearance.Dark ? NightGlow : Glow;
                dc.FillRectangle(Appearance.Dark ? NightPlaceholder : Placeholder,picture);
                dc.DrawEllipse(glow,null,new Point(.1*w,.02*h),w*.63*zoom,h*.65*zoom);
                dc.DrawEllipse(glow,null,new Point(w,h*.9),w*.5*zoom,h*.6*zoom);
                if (playHint < 1)
                {
                    using var fade = dc.PushOpacity(1-playHint);
                    dc.DrawText(Mark,new Point((w-Mark.Width)/2,(h-Mark.Height)/2));
                }
            }
            if (data.IsShow)
            {
                // A landscape poster often already contains dates and credits. Keep the
                // entire lower part of it clear and put the schedule on the solid surface.
                dc.DrawText(host,new Point(13,h+34));
                if (w > 190 && data.Caption.Length > 0)
                    dc.DrawText(caption,new Point(w-14-(Children.Count-1)*29-caption.Width,h+62));
            }
            else
            {
                dc.FillRectangle(Fade,new Rect(0,h-68,w,68));
                dc.DrawText(host,new Point(13,h-30));
                dc.DrawText(caption,new Point(w-13-caption.Width,h-28));
            }
            double badgeX = data.IsShow ? w - 30 - badge.Width : 11;
            dc.DrawRectangle(badgeFill,null,new Rect(badgeX,11,badge.Width+17,23),7,7);
            dc.DrawText(badge,new Point(badgeX+8.5,11+(23-badge.Height)/2));
            if (follows)
            {
                dc.DrawRectangle(StarFill,null,new Rect(w-27-Followed.Width,11,16+Followed.Width,23),12,12);
                dc.DrawText(Followed,new Point(w-19-Followed.Width,11+(23-Followed.Height)/2));
            }
            if (playHint > 0)
            {
                using var fade = dc.PushOpacity(playHint);
                using var center = dc.PushTransform(Matrix.CreateTranslation(w/2,h/2));
                double size = .85 + .15 * playHint;
                using var scale = dc.PushTransform(Matrix.CreateScale(size,size));
                dc.DrawEllipse(Overlay,null,default(Point),22,22);
                dc.DrawGeometry(Brushes.White,null,Play);
            }
            dc.DrawText(title,new Point(13,h+9));
            dc.DrawText(date,new Point(13,h+(data.IsShow ? 59 : 37)));
        }
        dc.DrawRectangle(null, keyboardFocus != null ? FocusPen : follows ? Star : Edge, bounds);
        if (hover > 0 && keyboardFocus == null && !follows)
        {
            using var highlight = dc.PushOpacity(.62 * hover);
            dc.DrawRectangle(null, HoverPen, bounds);
        }
    }
}


