using Avalonia;
using Avalonia.Controls;
using LibVLCSharp.Shared;
using VlcMedia = LibVLCSharp.Shared.Media;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private const double NarrowestLive = 248, SideWidth = 300;
    private bool _sizeChosen;
    private int _ratioChecks;
    private double _addedChatWidth;
    private uint _pixelWidth, _pixelHeight;

    private static double Aspect(uint w, uint h, uint numerator, uint denominator, VideoOrientation orientation)
    {
        if (w == 0 || h == 0) return 0;
        double ratio = w / (double)h;
        if (numerator > 0 && denominator > 0) ratio *= numerator / (double)denominator;
        if (orientation is VideoOrientation.LeftTop or VideoOrientation.LeftBottom
            or VideoOrientation.RightTop or VideoOrientation.RightBottom) ratio = 1 / ratio;
        return ratio is >= .2 and <= 5 ? ratio : 0;
    }

    // Read the selected track, not the size of the native host parked behind the spinner.
    // LibVLC reports coded track orientation and sample aspect separately.
    internal static double DisplayRatio(MediaPlayer player, VlcMedia? media)
    {
        uint w = 0, h = 0;
        player.Size(0, ref w, ref h);
        return DisplayRatio(player, media, w, h, out _);
    }

    private static double DisplayRatio(MediaPlayer player, VlcMedia? media, uint w, uint h, out bool known)
    {
        known = true;
        if (media != null)
        {
            var selected = player.VideoTrack;
            int count = 0;
            double single = 0;
            foreach (var track in media.Tracks)
            {
                if (track.TrackType != TrackType.Video) continue;
                var v = track.Data.Video;
                if (v.Width == 0 || v.Height == 0) continue;
                // A previously exposed track can linger through a live format change.
                var width = v.Width;
                var height = v.Height;
                if (w > 0 && h > 0)
                {
                    // Coded height may be padded to a macroblock (e.g. 1088 instead of 1080).
                    if (width == w && height >= h && height - h <= 15) height = h;
                    else if (height == h && width >= w && width - w <= 15) width = w;
                    else if (width != h || height != w) continue;
                }
                single = v.Projection == VideoProjection.Rectangular ?
                    Aspect(width, height, v.SarNum, v.SarDen, v.Orientation) : 0;
                if (track.Id == selected) return single;
                count++;
            }
            if (count == 1) return single;
        }
        known = false;
        return Aspect(w, h, 1, 1, VideoOrientation.TopLeft);
    }

    private void ObservePicture(MediaPlayer player, bool first)
    {
        uint width = 0, height = 0;
        player.Size(0, ref width, ref height);
        _nextPictureCheck = Environment.TickCount64 + 2000;
        if (!first && _ratioChecks == 0 && width == _pixelWidth && height == _pixelHeight) return;
        if (first || width != _pixelWidth || height != _pixelHeight) SetResolution(width, height);
        if (first) _ratioChecks = 3;
        else if (_ratioChecks > 0) _ratioChecks--;
        double ratio = DisplayRatio(player, _media, width, height, out bool known);
        // Render promptly. Wait a bounded time for orientation/SAR before committing
        // to the one automatic window resize. Manual resizing always wins.
        bool canResize = known || _ratioChecks == 0;
        if (first) ReadyForPlayback(false, ratio, canResize);
        else if (ratio > 0)
        {
            bool changed = Math.Abs(_ratio - ratio) > .0001;
            _ratio = ratio;
            if (canResize && !_sizeChosen) MatchFirstPicture();
            if (changed) Fit();
        }
    }

    private void InstallLiveSizing()
    {
        if (!Source.Live) return;
        MinWidth = NarrowestLive;
        MinHeight = 280;
        if (Screens.Primary is { } screen)
        {
            Width = Math.Max(MinWidth, Math.Min(Width, screen.WorkingArea.Width / screen.Scaling - 40));
            Height = Math.Max(MinHeight, Math.Min(Height, screen.WorkingArea.Height / screen.Scaling - 40));
        }
        Opened += (_, _) => Resized += (_, e) =>
        {
            if (e.Reason != WindowResizeReason.User) return;
            _sizeChosen = true;
            _addedChatWidth = 0;
        };
    }

    private static Size TargetClient(double ratio, Size room, double chrome, double sidebar)
    {
        double maxW = Math.Max(1, Math.Min(1088, room.Width - sidebar));
        double maxH = Math.Max(1, Math.Min(800, room.Height - chrome));
        double height = Math.Min(maxH, maxW / ratio);
        // Keep a full frame even when neither screen dimension divides exactly.
        return new Size(Math.Max(NarrowestLive, Math.Round(height * ratio)) + sidebar,
            Math.Max(280, Math.Round(height) + chrome));
    }

    private (PixelRect Area, Size Available, Size Trim, double Scale)? Placement()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen == null || ClientSize.Width <= 0 || ClientSize.Height <= 0) return null;
        var area = screen.WorkingArea;
        var scale = DesktopScaling;
        var frame = FrameSize ?? ClientSize;
        var trim = new Size(Math.Max(0,frame.Width-ClientSize.Width), Math.Max(0,frame.Height-ClientSize.Height));
        return (area, new Size(area.Width / scale - trim.Width - 32, area.Height / scale - trim.Height - 32), trim, scale);
    }

    private void PlaceClient(Size size, PixelRect area, Size trim, double scale, bool center)
    {
        var old = ClientSize;
        int Origin(int position, int low, int span, double margin, double before, double after)
        {
            int last = Math.Max(low, low + span - (int)Math.Ceiling((after + margin) * scale));
            return Math.Clamp(position + (center ? (int)Math.Round((before-after) * scale / 2) : 0), low, last);
        }
        var position = new PixelPoint(Origin(Position.X, area.X, area.Width, trim.Width, old.Width, size.Width),
            Origin(Position.Y, area.Y, area.Height, trim.Height, old.Height, size.Height));
        Width = size.Width;
        Height = size.Height;
        Position = position;
    }

    private void MatchFirstPicture()
    {
        if (!Source.Live || _audio || _sizeChosen || _ratio <= 0 || !IsVisible || WindowState != WindowState.Normal ||
            Placement() is not { } screen) return;
        _sizeChosen = true;
        var chrome = TopBar.Bounds.Height;
        var side = ChatHost.IsVisible ? SideWidth : 0;
        var size = TargetClient(_ratio, screen.Available, chrome, side);
        _addedChatWidth = side;
        PlaceClient(size, screen.Area, screen.Trim, screen.Scale, true);
    }

    private void AdjustSidebar(bool open)
    {
        if (_mini!=null) { MiniSidebar(open); return; }
        if (!Source.Live || _closed || !IsVisible || open == ChatHost.IsVisible) return;
        if (WindowState != WindowState.Normal || Placement() is not { } screen)
        {
            if (!open) { MinWidth = NarrowestLive; _addedChatWidth = 0; }
            return;
        }
        double old = ClientSize.Width;
        // Reserve the panel outside a narrow portrait picture. Only undo the width
        // actually added by us, never a subsequent manual resize.
        double width = open ? Math.Max(old, Math.Min(old + SideWidth, screen.Available.Width))
            : Math.Max(NarrowestLive, old - _addedChatWidth);
        MinWidth = open ? Math.Min(NarrowestLive + SideWidth, Math.Max(NarrowestLive, screen.Available.Width)) : NarrowestLive;
        width = Math.Max(MinWidth, width);
        _addedChatWidth = open ? width - old : 0;
        if (Math.Abs(old-width) > .5)
            PlaceClient(new Size(width, ClientSize.Height), screen.Area, screen.Trim, screen.Scale, false);
    }
}
