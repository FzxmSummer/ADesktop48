using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace Desktop48.Media;

/// <summary>
/// LibVLC owns a child HWND. A normal Avalonia sibling would be behind it. Keep a small,
/// click-through layered child in the same HWND tree, reusing its DIB for each animation.
/// The decoded video never crosses the managed boundary.
/// </summary>
internal sealed class VideoLayer : IDisposable
{
    private readonly nint _parent;
    private nint _window, _dc, _bitmap, _previous, _pixels;
    private RenderTargetBitmap? _surface;
    private int _width, _height;
    private bool _visible;
    internal bool OnTop => _window != 0 && GetWindow(_parent, 5) == _window;
    internal nint Handle => _window;
    internal int ReadPixel(int x, int y)
    {
        if (!StartupProbe.Active || _pixels == 0 || (uint)x >= _width || (uint)y >= _height)
            throw new InvalidOperationException();
        return Marshal.ReadInt32(_pixels, 4 * (y * _width + x));
    }

    internal VideoLayer(nint parent)
    {
        _parent = parent;
        const uint layered = 0x80000, noActivate = 0x08000000, transparent = 0x20, child = 0x40000000;
        _window = CreateWindowExW(layered | noActivate | transparent, "STATIC", "", child, 0, 0, 1, 1, parent, 0, 0, 0);
        if (_window == 0) throw new Win32Exception();
        _dc = CreateCompatibleDC(0);
        if (_dc == 0) { Dispose(); throw new Win32Exception(); }
    }

    internal void Render(double scale, Action<DrawingContext, Size> draw, int bottomInset = 0, double topBand = 0)
    {
        if (!GetClientRect(_parent, out var rect) || rect.Right < 48 || rect.Bottom < 48) { Hide(); return; }
        if (topBand<=0) rect.Bottom -= Math.Clamp(bottomInset, 0, rect.Bottom);
        if (rect.Bottom < 48) { Hide(); return; }
        bool top=topBand>0;
        int w = top ? rect.Right : Math.Min(rect.Right, (int)Math.Ceiling(430 * scale));
        int h = top ? Math.Min((int)(rect.Bottom*.32),(int)Math.Ceiling(topBand*scale))
                    : Math.Min((int)(rect.Bottom * .49), (int)Math.Ceiling(285 * scale));
        if (_width != w || _height != h || _surface == null)
        {
            ReleaseBitmap();
            var info = new BitmapInfo { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
            _bitmap = CreateDIBSection(_dc, ref info, 0, out _pixels, 0, 0);
            if (_bitmap == 0) throw new Win32Exception();
            _previous = SelectObject(_dc, _bitmap);
            _surface = new RenderTargetBitmap(new PixelSize(w, h));
            _width = w;
            _height = h;
        }
        using (var context = _surface.CreateDrawingContext(true))
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
            draw(context, new Size(w / scale, h / scale));
        _surface.CopyPixels(new PixelRect(0, 0, w, h), _pixels, checked(w * h * 4), w * 4);
        var size = new Pair { X = w, Y = h };
        var origin = new Pair();
        // AC_SRC_OVER + 255 constant opacity + AC_SRC_ALPHA. Destination position is relative to the video host.
        uint blend = 0x01FF0000;
        if (!UpdateLayeredWindow(_window, 0, 0, ref size, _dc, ref origin, 0, ref blend, 2))
            throw new Win32Exception();
        int y = top ? 0 : rect.Bottom - h;
        if (!_visible || _y != y || !OnTop)
        {
            if (!SetWindowPos(_window, 0, 0, y, w, h, 0x0051)) throw new Win32Exception();
            _y = y;
            _visible = true;
        }
    }
    private int _y;
    internal bool Fade(double opacity)
    {
        if (!_visible || _pixels==0) return false;
        var size=new Pair { X=_width,Y=_height };
        var origin=new Pair();
        uint blend=0x01000000u | ((uint)(255*Math.Clamp(opacity,0,1))<<16);
        return UpdateLayeredWindow(_window,0,0,ref size,_dc,ref origin,0,ref blend,2);
    }
    internal void Hide()
    {
        if (_visible && _window != 0) ShowWindow(_window, 0);
        _visible = false;
    }
    private void ReleaseBitmap()
    {
        _surface?.Dispose();
        _surface = null;
        if (_previous != 0) SelectObject(_dc, _previous);
        if (_bitmap != 0) DeleteObject(_bitmap);
        _previous = _bitmap = _pixels = 0;
    }
    public void Dispose()
    {
        ReleaseBitmap();
        if (_dc != 0) DeleteDC(_dc);
        if (_window != 0 && GetParent(_window) == _parent) DestroyWindow(_window);
        _window = _dc = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Pair { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, Bits;
        internal uint Compression, Bytes;
        internal int DpiX, DpiY;
        internal uint Colors, Important;
    }
    [DllImport("user32", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    internal static extern nint CreateWindowExW(uint ex, string name, string text, uint style, int x, int y,
        int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32")] internal static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] private static extern nint GetWindow(nint hwnd, uint kind);
    [DllImport("user32")] private static extern nint GetParent(nint hwnd);
    [DllImport("user32")] internal static extern bool ShowWindow(nint hwnd, int show);
    [DllImport("user32")] private static extern bool GetClientRect(nint hwnd, out Bounds bounds);
    [DllImport("user32", SetLastError = true)] internal static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int w, int h, uint flags);
    [DllImport("user32", SetLastError = true)] private static extern bool UpdateLayeredWindow(nint hwnd, nint destDC,
        nint dest, ref Pair size, nint sourceDC, ref Pair source, uint color, ref uint blend, uint flags);
    [DllImport("gdi32", SetLastError = true)] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32", SetLastError = true)] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info, uint usage,
        out nint bits, nint section, uint offset);
    [DllImport("gdi32")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32")] private static extern bool DeleteDC(nint dc);
}
