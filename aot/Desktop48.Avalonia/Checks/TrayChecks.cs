using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;

namespace Desktop48;

public sealed partial class MainWindow
{
    // Offline only. No visible shell icon, app window or second process.
    internal void CheckTray(Action<bool, string> check, Action layout)
    {
        if (!StartupProbe.Active || Application.Current is not { } app || TrayIcon.GetIcons(app) is { Count: > 0 })
            throw new InvalidOperationException("Tray checks require an isolated test application.");
        const WindowCloseReason click = WindowCloseReason.WindowClosing;
        check(new Preferences().TrayOnClose && DecideClose(click, false, true, true, true) == CloseAction.Hide &&
              DecideClose(click, false, true, true, false) == CloseAction.Hide &&
              DecideClose(click, false, true, false, false) == CloseAction.Exit &&
              DecideClose(click, false, false, true, false) == CloseAction.Exit &&
              DecideClose(WindowCloseReason.OSShutdown, false, true, true, false) == CloseAction.Exit &&
              DecideClose(WindowCloseReason.ApplicationShutdown, false, true, true, false) == CloseAction.Exit,
            "Default close hides only when a tray is available and enabled, never during shutdown");
        check(DecideClose(click, true, true, true, false) == CloseAction.Exit &&
              DecideClose(click, true, true, true, true) == CloseAction.Confirm &&
              DecideClose(click, false, true, false, true) == CloseAction.Confirm,
            "Explicit exit and disabled close-to-tray confirm pending tasks");

        using var icon = AssetLoader.Open(new Uri("avares://ADesktop48/Assets/icon.ico"));
        var empty = BuildTrayMenu([], () => { }, _ => { }, () => { });
        check(tray == null && empty.Items.Count == 5 &&
              empty.Items[0] is NativeMenuItem { HasClickHandlers: true } &&
              empty.Items[2] is NativeMenuItem { IsEnabled: false } &&
              empty.Items[^1] is NativeMenuItem { HasClickHandlers: true },
            "Tray icon loads and empty menu has restore, disabled unread summary and exit");
        var rows = Enumerable.Range(1, 6).Select(i => (i.ToString(), $"Room {i}", (long)i)).ToArray();
        var menu = BuildTrayMenu(rows, () => { }, _ => { }, () => { });
        check(menu.Items.Count == 10 && menu.Items[2] is NativeMenuItem { IsEnabled: false, Header: { } summary } &&
              summary.Contains("21") && menu.Items[6] is NativeMenuItem { Header: { } fourth, HasClickHandlers: true } &&
              fourth.StartsWith("Room 4", StringComparison.Ordinal) &&
              menu.Items[7] is NativeMenuItem { Menu: { } more } && more.Items.Count == 2 &&
              more.Items[1] is NativeMenuItem { Header: { } sixth, HasClickHandlers: true } &&
              sixth.StartsWith("Room 6", StringComparison.Ordinal),
            "Tray shows four rooms in order, counts all six and places two under More");

        // Set IsVisible before attachment. Avalonia creates the Win32 backend at
        // SetIcons time, even when no icon is added to the notification area.
        using var probe = new TrayIcon { IsVisible = false, Icon = new WindowIcon(icon), Menu = empty };
        var previous = TrayIcon.GetIcons(app);
        try
        {
            TrayIcon.SetIcons(app, new TrayIcons { probe });
            probe.Menu = menu;
            check(!probe.IsVisible && probe.NativeMenuExporter != null && probe.Menu == menu,
                "Hidden Win32 tray attaches a menu exporter and accepts unread menu updates");
        }
        finally { TrayIcon.SetIcons(app, previous ?? new TrayIcons()); }
        check(probe.NativeMenuExporter == null, "Removing the hidden tray detaches its native backend");

        var page = (FeedView)host.Current!;
        long budget = Images.MemoryBudget;
        SetBackground(true);
        SetBackground(true);
        check(!page.Active && Images.MemoryBudget < budget,
            "Minimizing or hiding suspends feed refresh and reduces idle image cache");
        SetBackground(false);
        SetBackground(false);
        layout();
        check(page.Active && host.Current == page && Images.MemoryBudget == budget,
            "Repeated restores resume the same feed and restore the normal image cache");
    }
}
