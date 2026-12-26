using System.ComponentModel;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Desktop48.Media;

// --check-player only. Exercise the real Win32 NativeControlHost attachment, including
// Avalonia's intermediate HWNDs. No player, media source or account is needed here.
internal static class NativeClipChecks
{
    internal static void Run(StreamWriter log)
    {
        if (!StartupProbe.Active || StartupProbe.Preview || !OperatingSystem.IsWindows())
            throw new InvalidOperationException("The native host check requires the offline Windows probe.");

        var video = new VideoHost
        {
            Width = 640, Height = 360,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var window = new Window
        {
            ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Width = 720, Height = 560, Content = new Grid { Children = { video } }
        };
        nint root = 0, output = 0;
        try
        {
            root = ShowOffscreen(window);
            if (!video.Ready.IsCompletedSuccessfully)
                throw new InvalidOperationException($"Native host did not initialize: root {Read(root)}, ready {video.Ready.Status}, layout {video.Bounds}, child {video.Child?.Bounds}.", video.Ready.Exception);
            output = video.Ready.Result;
            var parents = new List<nint>();
            for (var parent = GetParent(output); parent != root; parent = GetParent(parent))
            {
                if (parent == 0 || parents.Contains(parent))
                    throw new InvalidOperationException("The video output is detached from its Avalonia window.");
                parents.Add(parent);
            }
            if (parents.Count < 2)
                throw new InvalidOperationException("Missing native viewport or Avalonia attachment.");

            CheckSize(640, 360);
            CheckSize(288, 512);

            void CheckSize(int width, int height)
            {
                video.Width = width;
                video.Height = height;
                Flush(window);
                var picture = Read(output);
                if (Math.Abs(picture.Width - width * window.RenderScaling) > 1 ||
                    Math.Abs(picture.Height - height * window.RenderScaling) > 1)
                    throw new InvalidOperationException($"Expected {width}x{height} at {window.RenderScaling}x, got {picture}.");
                var initial = parents.Select(Read).ToArray();
                for (int i = 0; i < 8; i++)
                {
                    CheckInset(i % 2 == 0 ? 60 : 73);
                    CheckInset(0);
                }
                log.WriteLine($"PASS Off-screen {picture.Width}x{picture.Height} output stays fixed while all " +
                    $"{parents.Count} parent HWNDs reserve and restore the toolbar area over eight cycles");

                void CheckInset(int inset)
                {
                    video.InsetPixels = inset;
                    Flush(window);
                    if (Read(output) != picture || !IsWindowVisible(output) || GetParent(output) != parents[0])
                        throw new InvalidOperationException($"Video output moved, resized or detached at inset {inset}.");
                    for (int i = 0; i < parents.Count; i++)
                    {
                        var bounds = Read(parents[i]);
                        var expected = picture.WithHeight(picture.Height - inset);
                        // Win32 truncates fractional DIP conversions. Allow one pixel less at
                        // the bottom, never an extra pixel covering the first row of controls.
                        if (GetParent(parents[i]) != (i + 1 == parents.Count ? root : parents[i + 1]) ||
                            bounds.Position != expected.Position || bounds.Width != initial[i].Width ||
                            Math.Abs(bounds.Width - picture.Width) > 1 ||
                            expected.Height - bounds.Height is < 0 or > 1 ||
                            (inset == 0 && bounds != initial[i]))
                            throw new InvalidOperationException($"Native viewport {i} at inset {inset}: expected {expected}, got {bounds}.");
                    }
                }
            }
        }
        finally
        {
            window.Content = null;
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
        if (IsWindow(root) || IsWindow(output))
            throw new InvalidOperationException("The off-screen window or video output survived disposal.");
    }

    // Show is required to exercise ShowInBounds instead of HideWithSize. Cloak before
    // the first layout and keep the fixture beyond every monitor, including at high DPI.
    internal static nint ShowOffscreen(Window window)
    {
        int left = window.Screens.All.Min(s => s.Bounds.X);
        nint root = window.TryGetPlatformHandle()?.Handle ?? 0;
        int cloak = 1;
        if (root == 0 || DwmSetWindowAttribute(root, 13, ref cloak, sizeof(int)) != 0)
            throw new InvalidOperationException("Could not cloak the video test window.");
        window.Position = new PixelPoint(left - 8192, 0);
        window.Show();
        VideoLayer.SetWindowPos(root, 0, left - 8192, 0, 0, 0, 0x0015);
        Flush(window);
        if (Read(root).Right >= left) throw new InvalidOperationException("Expected an off-screen host.");
        return root;
    }

    internal static void Flush(Window window)
    {
        // NativeControlHost posts the Win32 moves at DispatcherPriority.AfterRender.
        for (int pass = 0; pass < 3; pass++)
        {
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }
    }

    internal static PixelRect Read(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var bounds)) throw new Win32Exception();
        return new PixelRect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { internal int Left, Top, Right, Bottom; }
    [DllImport("dwmapi")] private static extern int DwmSetWindowAttribute(nint handle, int key, ref int value, int length);
    [DllImport("user32")] internal static extern nint GetParent(nint hwnd);
    [DllImport("user32")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32", SetLastError = true)] private static extern bool GetWindowRect(nint hwnd, out Bounds rect);
}
