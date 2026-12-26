using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using LibVLCSharp.Shared;
using VlcMedia = LibVLCSharp.Shared.Media;

namespace Desktop48.Media;

// --check-player only. The outer window is never shown. A separate child is the
// playback target so the renderer cannot make the outer window visible.
internal static class NativeVideoChecks
{
    private const uint Visible = 0x10000000, Child = 0x40000000, ClipChildren = 0x02000000;
    private const uint NoActivate = 0x0010, NoMove = 0x0002, NoSize = 0x0001, NoZOrder = 0x0004;

    internal static void Run(string dir, StreamWriter log)
    {
        RunClip(dir, log, 320, 192);
        RunClip(dir, log, 180, 320);
        log.WriteLine("PASS Native player, overlay and test HWNDs released");
    }

    private static void RunClip(string dir, StreamWriter log, int width, int height)
    {
        var path = Path.Combine(dir, $"native-{Guid.NewGuid():N}.y4m");
        var root = VideoLayer.CreateWindowExW(0x08000080, "STATIC", "", 0x80000000 | ClipChildren,
            32, 32, 960, 720, 0, 0, 0, 0); // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, WS_POPUP
        if (root == 0) throw new Win32Exception();
        try
        {
            // PlayerWindow.Fit parks the native control at 2x2 behind the loading screen.
            var viewport = VideoLayer.CreateWindowExW(0, "STATIC", "", Child | Visible | ClipChildren,
                20, 20, 2, 2, root, 0, 0, 0);
            if (viewport == 0) throw new Win32Exception();
            var host = VideoHost.CreateSurface(viewport, 2, 2);
            if (host == 0) throw new Win32Exception();
            Require(!IsWindowVisible(host), "The video test host must stay hidden.");
            WriteClip(path, width, height);
            Play(host, path, log, width, height);
            Require(!IsWindowVisible(root), "The video test escaped its hidden parent.");
            Require(VideoLayer.DestroyWindow(viewport) && !IsWindow(host), "Video host was not released.");
        }
        finally
        {
            VideoLayer.DestroyWindow(root);
            File.Delete(path);
        }
        Require(!IsWindow(root), "Hidden parent was not released.");
    }

    internal static void WriteClip(string path, int width, int height)
    {
        // Six seconds of moving grayscale bars, square pixels, 15 fps, planar 4:2:0. No audio track.
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        var header = FormattableString.Invariant($"YUV4MPEG2 W{width} H{height} F15:1 Ip A1:1 C420jpeg\n");
        file.Write(System.Text.Encoding.ASCII.GetBytes(header));
        var frame = new byte[width * height * 3 / 2];
        frame.AsSpan(width * height).Fill(128);
        for (int i = 0; i < 90; i++)
        {
            for (int x = 0; x < width; x++) frame[x] = (byte)(24 + (x + i * 5) % 208);
            for (int row = 1; row < height; row++) frame.AsSpan(0, width).CopyTo(frame.AsSpan(row * width));
            file.Write("FRAME\n"u8);
            file.Write(frame);
        }
    }

    private static void Play(nint host, string path, StreamWriter log, int width, int height)
    {
        var engine = MediaHub.GetEngineAsync().WaitAsync(TimeSpan.FromSeconds(8)).GetAwaiter().GetResult();
        var source = new StreamSource("离线视频检查", new Uri(Path.GetFullPath(path)), false);
        var player = new MediaPlayer(engine) { EnableHardwareDecoding = true, Hwnd = host };
        VlcMedia? media = null;
        Task probe = Task.CompletedTask;
        try
        {
            media = source.Open(engine);
            player.Media = media;
            var first = Task.Run(() => FirstFrame(player, media, width, height));
            probe = first;
            Pump(first, 10000, "opening the local clip");
            log.WriteLine(first.GetAwaiter().GetResult());
            var video = GetWindow(host, 5); // GW_CHILD, before installing the overlay
            Require(video != 0 && IsWindow(video), "LibVLC did not attach a video HWND.");
            Require(GetWindowRect(host, out var initial) && initial.Right - initial.Left == 2 &&
                initial.Bottom - initial.Top == 2, "Video host did not stay at 2x2 until the first frame.");
            bool portrait = width < height;
            var (targetWidth, targetHeight) = portrait ? (360, 640) : (640, 400);
            if (!VideoLayer.SetWindowPos(GetParent(host), 0, 0, 0, targetWidth, targetHeight, NoActivate | NoMove | NoZOrder) ||
                !VideoLayer.SetWindowPos(host, 0, 0, 0, targetWidth, targetHeight, NoActivate | NoMove | NoZOrder))
                throw new Win32Exception();
            log.WriteLine($"PASS First frame reached on the 2x2 loading host before expanding to {targetWidth}x{targetHeight}");
            // LibVLC consumes the resize on its own event thread.
            // Observe the actual expanded picture before measuring toolbar changes.
            var watch = Stopwatch.StartNew();
            int stable = 0;
            Bounds previous = default;
            while (stable < 4 && watch.ElapsedMilliseconds < 2200)
            {
                Pump(Task.Delay(20), 500, "expanding the decoder surface");
                Require(GetWindowRect(video,out var current),"Decoder window closed while expanding");
                bool expanded = portrait
                    ? current.Right-current.Left == targetWidth && current.Bottom-current.Top == targetHeight
                    : current.Right-current.Left >= 320 && current.Bottom-current.Top >= 180;
                stable = expanded && previous.Equals(current) ? stable+1 : 0;
                previous = current;
            }
            Require(stable==4,$"Decoder did not settle at playback size, last observed {previous.Right-previous.Left}x{previous.Bottom-previous.Top}");
            log.WriteLine($"PASS Expanded decoder child stable at {previous.Right-previous.Left}x{previous.Bottom-previous.Top}");
            if (portrait)
            {
                var before = media.Statistics.DisplayedPictures;
                watch.Restart();
                while (media.Statistics.DisplayedPictures == before && watch.ElapsedMilliseconds < 1500)
                    Pump(Task.Delay(20), 500, "displaying a portrait frame after resizing");
                Require(media.Statistics.DisplayedPictures > before && !IsWindowVisible(video) &&
                    GetClientRect(host, out var bounds) && bounds.Right == targetWidth && bounds.Bottom == targetHeight,
                    "Portrait playback did not advance on the hidden narrow host.");
                log.WriteLine($"PASS Portrait video continued displaying frames on the hidden {targetWidth}x{targetHeight} host");
            }
            else CheckOverlay(host, video, log);
        }
        finally
        {
            // Stop can block on synchronous Win32 messages. Never issue Stop concurrently
            // with an unfinished probe or unload LibVLC while a late stop is pending.
            var stop = probe.ContinueWith(_ =>
            {
                using (media)
                using (player)
                {
                    player.Hwnd = 0;
                    player.Stop();
                }
            }, TaskScheduler.Default);
            PlayerWindow.Disposals.Add(stop);
            try { Pump(stop, 6000, "stopping the local clip"); }
            finally { if (stop.IsCompleted) PlayerWindow.Disposals.Remove(stop); }
        }
        Require(GetWindow(host, 5) == 0, "LibVLC left a video child attached after disposal.");
    }

    private static string FirstFrame(MediaPlayer player, VlcMedia media, int expectedWidth, int expectedHeight)
    {
        var elapsed = Stopwatch.StartNew();
        Require(player.Play(), "LibVLC rejected the local Y4M clip.");
        uint width = 0, height = 0;
        do
        {
            Thread.Sleep(15);
            if (player.State is VLCState.Error or VLCState.Ended) break;
            if (player.VoutCount == 0) continue;
            player.Size(0, ref width, ref height);
            var displayed = media.Statistics.DisplayedPictures;
            if (width == expectedWidth && height == expectedHeight && displayed > 0)
            {
                double expected = (double)expectedWidth / expectedHeight;
                double ratio = PlayerWindow.DisplayRatio(player, media);
                Require(Math.Abs(ratio - expected) < .0001,
                    $"Unexpected display ratio for {width}x{height}: expected {expected:F6}, got {ratio:F6}.");
                return $"PASS Hidden LibVLC video {width}x{height}, displayed={displayed}, first observed at {elapsed.ElapsedMilliseconds} ms, ratio={ratio:F6}";
            }
        } while (elapsed.ElapsedMilliseconds < 8000);
        throw new InvalidOperationException($"Expected first displayed frame at {expectedWidth}x{expectedHeight}. State={player.State}, " +
            $"vout={player.VoutCount}, size={width}x{height}, displayed={media.Statistics.DisplayedPictures}");
    }

    internal static bool IsTopBand(nint host,nint layer) =>
        GetWindowRect(host,out var video) && GetWindowRect(layer,out var band) &&
        band.Left==video.Left && band.Right==video.Right && band.Top==video.Top &&
        band.Bottom>band.Top && (band.Bottom-band.Top)*3<=video.Bottom-video.Top;

    private static void CheckOverlay(nint host, nint video, StreamWriter log)
    {
        var now = Environment.TickCount64;
        var feed = new BulletFeed();
        feed.Add("测试成员", "隐藏窗口叠层检查", false, now - 500);
        feed.Add("观众", "送出鲜花 × 1", true, now - 600);
        nint handle;
        using (var layer = new VideoLayer(host))
        {
            handle = layer.Handle;
            void Draw(double scale, int width, int height, int inset = 0)
            {
                layer.Render(scale, (context, size) => feed.Draw(context, size, now), inset);
                Require(IsWindow(handle) && GetParent(handle) == host && layer.OnTop,
                    "Overlay must be the top child of the video host.");
                Require((GetWindowLongW(handle, -16) & Visible) != 0 && !IsWindowVisible(handle),
                    "Overlay should be shown inside its hidden host only.");
                if (!GetWindowRect(host, out var parent) || !GetWindowRect(handle, out var bounds))
                    throw new Win32Exception();
                Require(bounds.Left == parent.Left && bounds.Bottom == parent.Bottom - inset &&
                    bounds.Right - bounds.Left == width && bounds.Bottom - bounds.Top == height,
                    $"Overlay at scale {scale} expected {width}x{height} aligned bottom left, got " +
                    $"{bounds.Right - bounds.Left}x{bounds.Bottom - bounds.Top} at offsets " +
                    $"{bounds.Left - parent.Left},{bounds.Bottom - parent.Bottom}.");
            }
            Draw(1, 430, 196);
            Require(GetWindowRect(host, out var hostBounds), "Missing video host bounds.");
            Require(GetWindowRect(video, out var videoBounds), "Missing decoder child bounds.");
            for (int i=0; i<16; i++)
            {
                int inset = i % 2 == 0 ? 60 : 0;
                Require(VideoLayer.SetWindowPos(GetParent(host), 0, 0, 0, 640, 400 - inset, NoActivate | NoMove | NoZOrder)
                    && GetClientRect(GetParent(host), out var frame) && frame.Bottom == 400 - inset,
                    "Native viewport still covers the toolbar.");
                Draw(1, 430, inset == 0 ? 196 : 166, inset);
                Pump(Task.Delay(18), 500, "processing toolbar visibility");
                Require(GetClientRect(host, out var client) && client.Right == 640 && client.Bottom == 400 &&
                    GetWindowRect(host, out var hostNow) && hostBounds.Equals(hostNow) &&
                    GetWindowRect(video, out var videoNow) && videoBounds.Equals(videoNow),
                    "An overlay transition moved or resized the native video host or decoder child.");
            }
            log.WriteLine("PASS Eight show/hide cycles retain the native host and decoder bounds while moving comments");
            layer.Render(1, (dc, _) => dc.DrawRectangle(Avalonia.Media.Brushes.Red, null, new Avalonia.Rect(4,4,10,10)));
            Require(layer.ReadPixel(6,6) == unchecked((int)0xffff0000) && layer.ReadPixel(20,176) == 0,
                "The native layer must use BGRA and clear transparent pixels on each frame.");
            log.WriteLine("PASS Native DIB colors and transparent clearing");
            var timer = Stopwatch.StartNew();
            for (int i=0; i<40; i++) layer.Render(1, (context,size) => feed.Draw(context,size,now+i*10));
            log.WriteLine($"40 overlay redraws at 430x196 on hidden host including upload {timer.Elapsed.TotalMilliseconds:F1} ms");
            // Simulate a decoder replacing its child window over the overlay.
            if (!VideoLayer.SetWindowPos(handle, 1, 0, 0, 0, 0, NoActivate | NoMove | NoSize))
                throw new Win32Exception();
            Require(!layer.OnTop, "Could not move the overlay behind the video.");
            Draw(1, 430, 196);
            layer.Hide();
            Require((GetWindowLongW(handle, -16) & Visible) == 0, "Overlay did not hide.");
            if (!VideoLayer.SetWindowPos(host, 0, 0, 0, 300, 200, NoActivate | NoMove | NoZOrder))
                throw new Win32Exception();
            Draw(1, 300, 98);
            if (!VideoLayer.SetWindowPos(host, 0, 0, 0, 840, 680, NoActivate | NoMove | NoZOrder))
                throw new Win32Exception();
            Draw(1.5, 645, 333);
        }
        Require(!IsWindow(handle), "Layered overlay HWND survived disposal.");
        log.WriteLine("PASS Live video overlay z-order recovery, hide, bottom-left alignment, resize, 150% scale and disposal");
    }

    internal static void Pump(Task task, int timeoutMs, string phase)
    {
        var watch = Stopwatch.StartNew();
        while (!task.IsCompleted)
        {
            if (watch.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"Timeout while {phase}.");
            for (int i = 0; i < 32 && PeekMessageW(out var message, 0, 0, 0, 1); i++)
            {
                if (message.Id == 0x0012) { PostQuitMessage((int)message.WParam); break; }
                DispatchMessageW(ref message);
            }
            Thread.Sleep(4);
        }
        task.GetAwaiter().GetResult();
    }

    private static void Require(bool ok, string details)
    {
        if (!ok) throw new InvalidOperationException(details);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        internal nint Window;
        internal uint Id;
        internal nuint WParam;
        internal nint LParam;
        internal uint Time;
        internal int X, Y;
        internal uint Private;
    }

    [DllImport("user32")] internal static extern bool IsWindow(nint hwnd);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32")] private static extern nint GetParent(nint hwnd);
    [DllImport("user32", SetLastError = true)] private static extern bool GetWindowRect(nint hwnd, out Bounds rect);
    [DllImport("user32")] private static extern bool GetClientRect(nint hwnd, out Bounds rect);
    [DllImport("user32", ExactSpelling = true)] private static extern uint GetWindowLongW(nint hwnd, int index);
    [DllImport("user32", ExactSpelling = true)] private static extern bool PeekMessageW(out Message message, nint hwnd, uint min, uint max, uint flags);
    [DllImport("user32", ExactSpelling = true)] private static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32")] private static extern void PostQuitMessage(int exitCode);
}
