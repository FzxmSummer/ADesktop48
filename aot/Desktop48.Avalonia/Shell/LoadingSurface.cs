using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48;

/// <summary>One clipped drawing for a cold list. Hidden views allocate no placeholder rows or timers.</summary>
public sealed class LoadingSurface : Control
{
    public bool Messages { get; set; }
    internal bool Feed { get; init; }
    internal bool Members { get; init; }
    internal bool Show { get; init; }
    private DispatcherTimer? timer;

    public LoadingSurface()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        AttachedToVisualTree += (_, _) => Sync();
        DetachedFromVisualTree += (_, _) => timer?.Stop();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) Sync();
        };
    }

    private void Sync()
    {
        if (!IsEffectivelyVisible || !this.IsAttachedToVisualTree() || !MainWindow.MotionAllowed() || StartupProbe.Active)
        {
            timer?.Stop();
            return;
        }
        if (timer == null)
        {
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, _) => { if (IsEffectivelyVisible) InvalidateVisual(); else timer.Stop(); };
        }
        timer.Start();
    }

    public override void Render(DrawingContext dc)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w < 120 || h < 32) return;
        using var alpha = dc.PushOpacity(timer?.IsEnabled == true
            ? .66 + .15 * Math.Sin(Environment.TickCount64 * .005) : .7);
        void Box(double x, double y, double width, double height, double radius = 5)
            => dc.DrawRectangle(Skin.Line, null, new Rect(x,y,Math.Max(1,width),height), radius,radius);
        if (Feed || Members)
        {
            var n = Members ? Desktop48.Members.MembersView.ColumnsFor(w) : FeedView.Columns(w, Show);
            var gap = Members ? 12 : FeedView.CardGap(w, Show);
            var width = (w + gap) / n - gap;
            var details = Show ? FeedCard.ShowDetails : FeedCard.LiveDetails;
            var height = Members ? 92 : FeedCard.CoverHeight(width, Show) + details;
            for (double y=1; y<h; y+=height+gap)
            for (var i=0; i<n; ++i)
            {
                var x = i * (width+gap);
                dc.DrawRectangle(Skin.Surface,null,new Rect(x,y,width,height),14,14);
                if (Members)
                {
                    Box(x+14,y+16,56,56,28);
                    Box(x+83,y+23,width*.40,12);
                    Box(x+83,y+48,width*.48,9);
                }
                else
                {
                    Box(x,y,width,height-details,14);
                    if (Show) Box(x+14,y+height-74,width*.72,12);
                    Box(x+14,y+height-51,width*.58,13);
                    Box(x+14,y+height-26,width*.38,9);
                }
            }
            return;
        }
        for (int i=0; i<Math.Ceiling(h/(Messages ? 98 : 66)); i++)
        {
            double y = i*(Messages ? 98 : 66)+12;
            Box(12,y,42,42,21);
            Box(66,y+4,Math.Min(96,w*.32),12);
            Box(66,y+27,(w-82)*(.52+.11*(i*7%4)),Messages ? 39 : 10,Messages ? 13 : 5);
        }
    }
}
