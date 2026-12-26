using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace Desktop48;

internal static class Program
{
    internal static EventWaitHandle? RestoreSignal { get; private set; }
    internal static string AccelerationFile => Path.Combine(AppState.DataFolder,"ui-gpu.enabled");
    internal static AppBuilder Configure()
    {
        var app = AppBuilder.Configure<App>().UsePlatformDetect();
        return File.Exists(AccelerationFile) ? app :
            app.With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.Software] });
    }

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && DiagnosticCommands.TryRun(args) is int result) return result;

        // The event can retain a second launch even while the first window is still opening.
        using var restore = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\Desktop48.Avalonia.Show-" + Environment.UserName);
        using var instance = new Mutex(true, @"Local\Desktop48.Avalonia-" + Environment.UserName, out var first);
        if (!first) { restore.Set(); return 0; }
        RestoreSignal = restore;
        _ = Task.Run(Desktop48.Members.MemberFlags.Preload);
        return Configure().StartWithClassicDesktopLifetime(args, ShutdownMode.OnMainWindowClose);
    }
}
