using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    // Exercise the actual PlayerWindow template and NativeControlHost in the same hidden
    // Win32 scene. No media is opened. The only pixels read are our own off-screen render.
    private static void CheckNativeBar(StreamWriter log, bool live)
    {
        if (!StartupProbe.Active || StartupProbe.Preview) throw new InvalidOperationException();
        var source = new StreamSource("离线画质检查", new Uri("https://example.invalid/show.m3u8"), live,
            PreferHighQuality:true);
        var player = new PlayerWindow(source)
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual, Width = 1280, Height = 720
        };
        try
        {
            var root = NativeClipChecks.ShowOffscreen(player);
            player.CheckBar(log, root);
        }
        finally
        {
            player.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private void CheckBar(StreamWriter log, nint root)
    {
        void Require(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
        }
        Require(Video.Ready.IsCompletedSuccessfully && _player == null && !_busy,
            "Control strip fixture created a decoder or has no native viewport.");
        Require(NeedsAdaptiveFallback(VLCState.Error, 1) && NeedsAdaptiveFallback(VLCState.Opening, 15001),
            "Quality priority must fall back on a decoder error or startup timeout.");
        _adaptive = true;
        ShowQualityMode();
        Require(!NeedsAdaptiveFallback(VLCState.Error, 30000), "Automatic quality must not restart itself.");
        _adaptive = false;
        ShowQualityMode();

        // Use full-screen presentation and proportions without changing the user's monitor state.
        SetPresentation(WindowState.FullScreen);
        SetResolution(1920, 1080);
        ReadyForPlayback(false, 16d / 9, canResize:false);
        NativeClipChecks.Flush(this);
        Require(Resolution.IsVisible && Resolution.Text == "1920×1080" && Quality.IsVisible &&
            TransportLeft.Bounds.Right < TransportRight.Bounds.Left,
            "Decoded size and quality switch must fit the real wide control bar.");
        SetResolution(1280, 720);
        Require(Resolution.Text == "1280×720", "Adaptive stream size must update from the decoder.");
        var surface = Video.Ready.Result;
        var picture = NativeClipChecks.Read(surface);
        for (int cycle=0; cycle<4; cycle++)
        {
            ShowTransport(false);
            NativeClipChecks.Flush(this);
            Require(Video.InsetPixels == 0 && NativeClipChecks.Read(surface) == picture,
                "Hiding full-screen controls moved or clipped the output surface.");
            ShowTransport(true);
            NativeClipChecks.Flush(this);
            var top = ControlsBar.PointToScreen(default);
            var bottom = ControlsBar.PointToScreen(new Point(ControlsBar.Bounds.Width, ControlsBar.Bounds.Height));
            var window = NativeClipChecks.Read(root);
            Require(ControlsBar.IsEffectivelyVisible && !_barPaintPending && Video.InsetPixels > 0 &&
                NativeClipChecks.Read(surface) == picture && Math.Abs(window.Bottom - bottom.Y) <= 1 &&
                Math.Abs(window.X - top.X) <= 1 && Math.Abs(window.Right - bottom.X) <= 1,
                $"Control bar must span the entire bottom edge. Bounds {window}, strip {top} to {bottom}, surface {picture}.");
            int parents = 0;
            for (var parent = NativeClipChecks.GetParent(surface); parent != root; parent = NativeClipChecks.GetParent(parent))
            {
                Require(parent != 0 && ++parents < 8, "Detached viewport in control strip test.");
                var frame = NativeClipChecks.Read(parent);
                Require(frame.Bottom <= top.Y + 1, $"Viewport {frame} overlaps bar starting at {top}.");
            }
            Require(parents >= 2, "Native holder was missing from control strip test.");
            CheckBarPixels();
        }
        SetPresentation(WindowState.Normal);
        NativeClipChecks.Flush(this);
        Require(TopBar.IsVisible && ControlsBar.IsVisible && !_barPaintPending, "Native bar did not restore.");
        CheckBarPixels();
        log.WriteLine($"PASS {(Source.Live ? "Live" : "Replay")} native holder, viewport and full-width opaque toolbar " +
            "survive four full-screen wake cycles and restoration. Decoded dimensions and adaptive fallback verified.");
    }

    private void CheckBarPixels()
    {
        int width = (int)Math.Floor(ControlsBar.Bounds.Width);
        int height = (int)Math.Floor(ControlsBar.Bounds.Height);
        if (width < 600 || height < 30) throw new InvalidOperationException("Missing control bar.");
        using var image = new RenderTargetBitmap(new PixelSize(width,height));
        image.Render(ControlsBar);
        int stride = width * 4;
        var address = Marshal.AllocHGlobal(stride * height);
        try
        {
            image.CopyPixels(new PixelRect(0,0,width,height), address, stride * height, stride);
            // Check the themed gradient endpoint. The light theme deliberately ends at opaque white.
            if (Application.Current?.Resources["PlayerBarEnd"] is not Avalonia.Media.Color expected)
                throw new InvalidOperationException("Missing transport theme endpoint.");
            for (int y=0; y<height; y++)
            for (int x=0; x<width; x++)
            {
                int pixel = Marshal.ReadInt32(address, y * stride + x * 4);
                if ((pixel >>> 24) != 255 || y == height-2 &&
                    (Math.Abs((pixel & 255)-expected.B)>3 || Math.Abs(((pixel>>8)&255)-expected.G)>3 ||
                     Math.Abs(((pixel>>16)&255)-expected.R)>3))
                    throw new InvalidOperationException($"Transparent or unpainted transport pixel at {x},{y}: {pixel:X8}.");
            }
        }
        finally { Marshal.FreeHGlobal(address); }
    }
}
