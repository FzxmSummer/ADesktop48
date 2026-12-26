using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Desktop48.Media;

/// <summary>Bounded, UI-thread-only presentation state. No visual tree or bitmap per incoming message.</summary>
internal sealed partial class BulletFeed
{
    private sealed class Line(string sender, string text, long born)
    {
        internal readonly string Author = sender, Body = text;
        internal readonly long Born = born;
        internal FormattedText? Layout, Shadow;
        internal double Width, Font;
    }

    private static readonly Typeface Face = new("Microsoft YaHei UI", weight: FontWeight.Medium);
    private static readonly IBrush[] Names = new[] { "#ABD4FF", "#FFB1D7", "#E6C1FF", "#9FF1C7", "#FFD4A1", "#96EAF5" }.Select(Brush.Parse).ToArray();
    private static readonly IBrush Panel = Brush.Parse("#A30C0B1A"), StagePanel = Brush.Parse("#880C0B1A"),
        ShadowInk = Brush.Parse("#99040711");
    private readonly List<Line> _lines = new(6);
    private const int Dwell = 10000, GiftDwell = 3800;
    internal bool Animate { get; set; } = MainWindow.MotionAllowed();
    internal bool Stage { get; set; }
    internal bool Top { get; set; }
    internal bool Portrait { get; set; }
    internal bool Gifts { get; set; } = true;
    internal double Font { get; set; } = 15;
    internal int Rows { get; set; } = 4;
    internal double Opacity { get; set; } = 1;
    internal bool Empty => _lines.Count == 0 && _gift == null && _flight.Empty;
    internal int Count => Math.Min(5,_lines.Count);
    internal void Clear()
    {
        _lines.Clear();
        _flight.Clear();
        ClearGift();
    }

    private static string Shorten(string s, int max)
    {
        s = s.Trim().ReplaceLineEndings(" ");
        if (s.Length <= max) return s;
        return s[..(char.IsHighSurrogate(s[max-1]) ? max-1 : max)] + "…";
    }

    internal void Add(string sender, string body, bool gift, long now)
    {
        if (string.IsNullOrWhiteSpace(body) || gift && !Gifts) return;
        if (gift) { AddGift(sender,body,null,now); return; }
        if (Top) { _flight.Enqueue(Shorten(body,80),now); return; }
        // One extra slot for a message leaving a full stack.
        if (_lines.Count == 6) _lines.RemoveAt(0);
        _lines.Add(new Line(Shorten(sender,15),Shorten(body,110),now));
    }

    internal int Next(long now)
    {
        if (Top) return _flight.Next(now,Animate);
        int delay = int.MaxValue;
        while (_lines.Count > 0 && now - _lines[0].Born >= Dwell) _lines.RemoveAt(0);
        if (_gift != null && (!Gifts || now - _gift.Updated >= GiftDwell)) ClearGift();
        foreach (var line in _lines)
        {
            int age = (int)(now - line.Born);
            delay = Math.Min(delay, !Animate ? Dwell - age : age < 350 || age >= Dwell - 500 ? 16 : Dwell - age - 500);
        }
        if (_gift != null)
        {
            int age = (int)(now - _gift.Updated);
            delay = Math.Min(delay, !Animate ? GiftDwell - age : age < 650 || age >= GiftDwell - 360 ? 16 : GiftDwell - age - 360);
        }
        return Empty ? 0 : Math.Max(16, delay);
    }

    private static FormattedText Text(string value, double font, double width, int lines, IBrush color) =>
        new(value, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Face, font, color)
        { MaxTextWidth = Math.Max(1, width), MaxLineCount = lines, Trimming = TextTrimming.CharacterEllipsis };

    private static IBrush AuthorColor(string author)
    {
        uint hash=0;
        foreach (char c in author) hash=unchecked(hash*31+c);
        return Names[hash % Names.Length];
    }

    private static FormattedText Layout(Line row, double width, double font)
    {
        if (row.Layout != null && row.Width == width && row.Font == font) return row.Layout;
        var prefix = row.Author.Length > 0 ? row.Author + (Appearance.English ? ": " : "：") : "";
        var text = Text(prefix + row.Body, font, width, 2, Brushes.White);
        row.Shadow = Text(prefix + row.Body, font, width, 2, ShadowInk);
        if (prefix.Length > 0)
        {
            text.SetForegroundBrush(AuthorColor(row.Author), 0, prefix.Length);
            text.SetFontWeight(FontWeight.SemiBold, 0, prefix.Length);
            row.Shadow.SetFontWeight(FontWeight.SemiBold, 0, prefix.Length);
        }
        row.Width = width;
        row.Font = font;
        return row.Layout = text;
    }

    private static double Ease(double t) => 1 - Math.Pow(1-Math.Clamp(t,0,1),3);

    internal void Draw(DrawingContext dc, Size size, long now)
    {
        if (size.Width < 70 || size.Height < 28) return;
        using var fade = dc.PushOpacity(Opacity);
        using var font = dc.PushTextOptions(new TextOptions { TextRenderingMode = TextRenderingMode.Antialias, TextHintingMode = TextHintingMode.Light });
        if (Top) { _flight.Draw(dc,size,now,Font,Rows,Animate); return; }
        double x = size.Width < 320 ? 10 : 16, y = size.Height - 12;
        double width = size.Width - 2 * x;
        double em=Portrait ? Math.Max(12, Font*.94) : Font;
        var gift = width >= 145 && size.Height >= 106 && Gifts ? _gift : null;
        double reserved=gift==null ? 0 : 56;
        double newest=_lines.Count==0 ? 0 : now-_lines[^1].Born;
        // A burst enters as one stack. Move its common origin instead of moving
        // each row independently (that would paint simultaneous messages on top of one another).
        if (Animate)
            for (int i=_lines.Count-1;i>=Math.Max(0,_lines.Count-Rows);--i)
            {
                long age=now-_lines[i].Born;
                if (age>=240) break;
                var measured=Layout(_lines[i],width-24,em);
                y+=(1-Ease(age/240d))*(Math.Ceiling(measured.Height)+14);
            }
        double giftY=0;
        for (int i=_lines.Count-1, slot=0; i>=0 && slot<=Rows; --i,++slot)
        {
            bool leaving=slot==Rows;
            if (leaving && (!Animate || newest>=350)) break;
            var row=_lines[i];
            long age=now-row.Born;
            var text=Layout(row,width-24,em);
            double height=Math.Ceiling(text.Height)+8;
            double enter=Animate ? Ease(age/200d) : 1;
            double top=y-height;
            if (top < reserved) break;
            double exit=leaving ? newest/350d : 0;
            double opacity=Animate ? enter*(1-exit)*Math.Clamp((Dwell-age)/500d,0,1) : 1;
            // Keep the gift shelf still as the oldest row slides out underneath it.
            // The outgoing row may never paint through the translucent gift.
            if (leaving && gift!=null)
            {
                double advance=Ease(newest/240d);
                giftY=(height+6)*advance;
                opacity*=1-advance;
            }
            if (slot>0 && slot==Rows-1) opacity*=.86;
            using (dc.PushOpacity(opacity))
            {
                using var clip=dc.PushClip(new Rect(0,top+giftY-8,size.Width,height+9));
                top-=exit*8;
                double radius=Math.Min(18,height*.5);
                dc.DrawRectangle(Stage ? StagePanel : Panel,null,
                    new Rect(x,top,Math.Min(width,Math.Ceiling(text.Width)+24),height),radius,radius);
                dc.DrawText(row.Shadow!,new Point(x+12,top+5));
                dc.DrawText(text,new Point(x+12,top+4));
            }
            y-=height+6;
        }
        if (gift!=null) DrawGift(dc,gift,x,Math.Clamp(y+giftY-49,5,size.Height-48),width,now);
    }
}

internal sealed class BulletCanvas : Control
{
    internal BulletFeed? Feed;
    internal long? FixedTime;
    internal double Magnification { get; set; } = 1;
    public override void Render(DrawingContext context)
    {
        using var scale = context.PushTransform(Matrix.CreateScale(Magnification, Magnification));
        Feed?.Draw(context, new Size(Bounds.Width / Magnification, Bounds.Height / Magnification),
            FixedTime ?? Environment.TickCount64);
    }
}
