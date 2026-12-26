using Avalonia;
using Avalonia.Controls;
using SliderTrack = Avalonia.Controls.Primitives.Track;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private enum TimelineMode { Hover, Drag, Pending, Waiting, Reconnecting }
    private static readonly IBrush HoverFill = Brush.Parse("#4B456B"),
        DragFill = Brush.Parse("#7145DE"), PendingFill = Brush.Parse("#58419B");
    private SliderTrack? _timelineTrack;
    private double? _hoverX;
    private double _timelineX;
    private TimelineMode _timelineMode;
    private long _timelineSecond = -1;

    private void InstallTimeline()
    {
        if (Source.Live) return;
        TimelineHint.RenderTransform = new TranslateTransform();
        TimelineMarker.RenderTransform = new TranslateTransform();
        TimelineHint.SizeChanged += (_, e) => PositionTimelineHint(e.NewSize.Width);
        Seek.TemplateApplied += (_, _) => _timelineTrack = null;
        Seek.PointerEntered += (_, e) => HoverTimeline(e.GetPosition(Seek).X);
        Seek.AddHandler(PointerMovedEvent, (_, e) =>
        {
            var point = e.GetPosition(Seek);
            HoverTimeline(new Rect(Seek.Bounds.Size).Contains(point) ? point.X : null);
        }, RoutingStrategies.Tunnel, true);
        Seek.PointerExited += (_, _) => HoverTimeline(null);
        Seek.SizeChanged += (_, _) => HoverTimeline(null);
        Seek.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEnabledProperty || e.Property == IsVisibleProperty) HoverTimeline(null);
        };
        ControlsBar.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) HoverTimeline(null);
        };
        Deactivated += (_, _) => HoverTimeline(null);
    }

    private void HoverTimeline(double? x)
    {
        _hoverX = x;
        RefreshTimeline();
    }

    // The slider remains the only input surface. Its real thumb width determines
    // the usable range, including the half-thumb inset at each endpoint.
    private void RefreshTimeline()
    {
        if (Source.Live) return;
        bool dragging = _seeking && _dragLength > 0;
        bool pending = _jump is { Length: > 0 };
        // Keep the original status for accessibility and layout. Its duplicate
        // would otherwise be truncated between the transport buttons at 610px.
        double opacity = pending && ControlsBar.IsVisible && Seek.IsVisible ? 0 : 1;
        if (Status.Opacity != opacity) Status.Opacity = opacity;
        if (_closed || !ControlsBar.IsVisible || !Seek.IsVisible || Seek.Bounds.Width <= 0 ||
            !dragging && !pending && (!Seek.IsEnabled || _timelineLength <= 0 || _hoverX == null))
        {
            TimelineLayer.IsVisible = false;
            return;
        }

        _timelineTrack ??= Seek.GetVisualDescendants().OfType<SliderTrack>().FirstOrDefault();
        var track = _timelineTrack;
        double inset = (track?.Thumb?.Bounds.Width ?? 0) / 2;
        double left = (track?.TranslatePoint(default, Seek)?.X ?? 0) + inset;
        double travel = Math.Max(1, (track?.Bounds.Width ?? Seek.Bounds.Width) - 2 * inset);
        var mode = dragging ? TimelineMode.Drag : !pending ? TimelineMode.Hover : PendingMode();
        double fraction = mode switch
        {
            TimelineMode.Drag => Seek.Value,
            TimelineMode.Hover => Math.Clamp((_hoverX!.Value - left) / travel, 0, 1),
            _ => (double)_jump!.Target / _jump.Length
        };
        long time = pending && !dragging ? _jump!.Target :
            (long)Math.Round(fraction * (dragging ? _dragLength : _timelineLength));

        TimelineLayer.IsVisible = true;
        // Move the visual on every pointer event without repeatedly allocating
        // formatted labels or invalidating the layout of the control bar.
        if (_timelineMode != mode || _timelineSecond != time / 1000)
        {
            _timelineMode = mode;
            _timelineSecond = time / 1000;
            TimelineState.IsVisible = mode != TimelineMode.Hover;
            TimelineState.Text = mode switch
            {
                TimelineMode.Drag => Appearance.English ? "Jump to" : "跳至",
                TimelineMode.Pending => Appearance.English ? "Seeking" : "正在跳转",
                TimelineMode.Waiting => Appearance.English ? "Buffering" : "正在缓冲",
                TimelineMode.Reconnecting => Appearance.English ? "Reconnecting" : "重新连接",
                _ => ""
            };
            TimelineHint.Background = mode switch
            {
                TimelineMode.Drag => DragFill,
                TimelineMode.Pending or TimelineMode.Waiting or TimelineMode.Reconnecting => PendingFill,
                _ => HoverFill
            };
            TimelineTime.Text = Format(time);
        }
        _timelineX = left + fraction * travel;
        PositionTimelineHint(TimelineHint.Bounds.Width);
        TimelineMarker.IsVisible = mode == TimelineMode.Hover && Math.Abs(Seek.Value - fraction) * travel > inset;
        ((TranslateTransform)TimelineMarker.RenderTransform!).X = Math.Round(_timelineX - 1);
    }

    private TimelineMode PendingMode() => _jump is { Reopened:true, Sent:false }
        ? TimelineMode.Reconnecting : _jump != null && Environment.TickCount64 - _jump.Started >= 1400
            ? TimelineMode.Waiting : TimelineMode.Pending;

    private void PositionTimelineHint(double width) =>
        ((TranslateTransform)TimelineHint.RenderTransform!).X =
            Math.Round(Math.Clamp(_timelineX - width / 2, 0, Math.Max(0, Seek.Bounds.Width - width)));

}
