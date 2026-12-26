using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Desktop48.Media;

namespace Desktop48;

internal static class FrameChecks
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint hwnd, uint attr, out RECT rect, int size);
    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    internal static void Run(Action<bool,string> check)
    {
        if (!StartupProbe.Active || !OperatingSystem.IsWindows()) return;
        var window = new MainWindow
        {
            ShowActivated=false, ShowInTaskbar=false, WindowStartupLocation=WindowStartupLocation.Manual
        };
        try
        {
            var hwnd=NativeClipChecks.ShowOffscreen(window);
            var root=(Control)window.Content!;
            var first=root.PointToScreen(default);
            if (DwmGetWindowAttribute(hwnd,9,out var rect,16)!=0)
                throw new InvalidOperationException("Cannot read the visible window frame.");
            int inset=first.Y-rect.Top;
            check(window.Title=="ADesktop48" && inset is >=0 and <=1,
                $"ADesktop48 title at Windows frame, top inset {inset}px, left {first.X-rect.Left}px, client {window.IsExtendedIntoWindowDecorations}");
        }
        finally { window.Close(); }
    }
}
