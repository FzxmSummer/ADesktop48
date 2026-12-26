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
    private void CheckTimeline(string dir, StreamWriter log)
    {
        if (!StartupProbe.Active || StartupProbe.Preview || Source.Live || _player != null)
            throw new InvalidOperationException("The offline replay layout is required.");
        var original = (_timelineLength, _dragLength, _dragStart, _seeking, _jump, Seek.Value, Seek.IsEnabled,
            ClockText: Clock.Text, StatusText: Status.Text);
        var stage = Stage.Bounds;
        var bar = ControlsBar.Bounds;
        var slider = Seek.Bounds;
        var inset = Video.InsetPixels;
        int width = (int)Layout.Bounds.Width;
        void Check(string expected, TimelineMode mode)
        {
            Layout.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            Layout.UpdateLayout();
            var origin = TimelineHint.TranslatePoint(default, ControlsBar);
            if (!TimelineLayer.IsEffectivelyVisible || TimelineLayer.IsHitTestVisible ||
                _timelineMode != mode || TimelineTime.Text != expected || origin == null ||
                origin.Value.X < 0 || origin.Value.X + TimelineHint.Bounds.Width > bar.Width + .5 ||
                origin.Value.Y < 0 || origin.Value.Y + TimelineHint.Bounds.Height > slider.Height ||
                Stage.Bounds != stage || ControlsBar.Bounds != bar || Seek.Bounds != slider || Video.InsetPixels != inset)
                throw new InvalidOperationException($"Replay {width}: {mode} expected {expected}, got {TimelineTime.Text} at {origin}, {TimelineHint.Bounds} on {ControlsBar.Bounds}; inset {inset} to {Video.InsetPixels}.");
        }
        void SaveHint()
        {
            using var bitmap = new RenderTargetBitmap(new PixelSize(width, (int)Layout.Bounds.Height));
            bitmap.Render(Layout);
            bitmap.Save(Path.Combine(dir, $"Timeline-{width}.png"), PngBitmapEncoderOptions.Default);
        }
        try
        {
            _timelineLength = 5_968_000;
            ShowClock((long)(Seek.Value * _timelineLength), _timelineLength);
            var beforeHover = Clock.Text;
            HoverTimeline(0);
            Check("00:00", TimelineMode.Hover);
            HoverTimeline(slider.Width);
            Check("1:39:28", TimelineMode.Hover);
            HoverTimeline(slider.Width / 2);
            Check("49:44", TimelineMode.Hover);
            if (Seek.Value != original.Value || Clock.Text != beforeHover || _jump != null || _seeking)
                throw new InvalidOperationException("Hover modified replay playback.");
            if (width == 1600) SaveHint();
            BeginSeek();
            Seek.Value = .75;
            Check("1:14:36", TimelineMode.Drag);
            if (width == 960) SaveHint();
            EndSeek();
            _jump = new ReplayJump(_timelineLength - 1000, _timelineLength, false);
            Seek.Value = (double)_jump.Target / _jump.Length;
            ShowClock(_jump.Target, _jump.Length);
            ShowJumpStatus();
            RefreshTimeline();
            Check("1:39:27", TimelineMode.Pending);
            if (!TimelineState.IsEffectivelyVisible || string.IsNullOrEmpty(TimelineState.Text))
                throw new InvalidOperationException("Missing pending replay label.");
            if (width == 610) SaveHint();
            _jump.Started -= 2000;
            RefreshTimeline();
            Check("1:39:27", TimelineMode.Waiting);
            _jump = _jump.Reopen();
            Seek.IsEnabled = false;
            Check("1:39:27", TimelineMode.Reconnecting);
            _jump = null;
            HoverTimeline(null);
            if (TimelineLayer.IsVisible || Status.Opacity != 1) throw new InvalidOperationException("Stale timeline preview.");
            log.WriteLine($"PASS Replay {width}: both endpoints, midpoint, drag and pending timestamp fit the unchanged native video inset.");
        }
        finally
        {
            (_timelineLength, _dragLength, _dragStart, _seeking, _jump, Seek.Value, Seek.IsEnabled, Clock.Text, Status.Text) = original;
            HoverTimeline(null);
            Layout.UpdateLayout();
        }
    }
}
