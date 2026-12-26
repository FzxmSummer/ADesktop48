using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using Desktop48.Social;

namespace Desktop48;

public sealed partial class MainWindow
{
    private TrayIcon? tray;
    private RegisteredWaitHandle? restoreWait;
    private WindowState lastVisibleState;
    private bool backgrounded, trayExitRequested;

    private void InstallTray()
    {
        if (StartupProbe.Active || !OperatingSystem.IsWindows() || Application.Current is not { } app) return;
        if (Program.RestoreSignal is { } signal)
            restoreWait = ThreadPool.RegisterWaitForSingleObject(signal,
                (_, _) => Dispatcher.UIThread.Post(RestoreWindow), null, Timeout.Infinite, false);
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://ADesktop48/Assets/icon.ico"));
            tray = new TrayIcon { Icon = new WindowIcon(stream), IsVisible = true };
            tray.Clicked += (_, _) => RestoreWindow();
            UpdateTray(SocialUnread.Current.Rooms);
            TrayIcon.SetIcons(app, new TrayIcons { tray });
            if (tray.NativeMenuExporter == null) DisposeIcon();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // A missing platform backend or unreadable icon must never strand a hidden app.
            DisposeIcon();
        }
    }

    private void DisposeIcon()
    {
        if (tray == null) return;
        if (Application.Current is { } app) TrayIcon.SetIcons(app, new TrayIcons());
        tray.Dispose();
        tray = null;
    }

    private void RemoveTray()
    {
        restoreWait?.Unregister(null);
        restoreWait = null;
        DisposeIcon();
    }

    private void SetBackground(bool hidden)
    {
        if (backgrounded == hidden) return;
        backgrounded = hidden;
        transferGlyph.Suspended=hidden;
        if (hidden)
        {
            ClosePanel(immediate:true);
            EndThemeTransition();
            host.ReleaseBackgroundPage();
        }
        Images.SetBackground(hidden);
        // Keep rooms, recordings, transfers and separate players alive. Resume only
        // the foreground feed, leaving parked tabs asleep.
        if (host.Current is FeedView feed) feed.SetPageActive(!hidden);
    }

    internal void RestoreWindow()
    {
        if (exiting) return;
        if (WindowState == WindowState.Minimized) WindowState = lastVisibleState;
        if (!IsVisible) Show();
        SetBackground(false);
        (OwnedWindows.LastOrDefault(w => w.IsDialog && w.IsVisible) ?? this).Activate();
    }

    private enum CloseAction { Hide, Confirm, Exit }

    private static CloseAction DecideClose(WindowCloseReason reason, bool explicitExit, bool hasTray, bool enabled, bool pending)
    {
        if ((reason is WindowCloseReason.WindowClosing or WindowCloseReason.Undefined) && !explicitExit && hasTray && enabled)
            return CloseAction.Hide;
        return pending ? CloseAction.Confirm : CloseAction.Exit;
    }

    private void ExitFromTray()
    {
        if (exiting) return;
        if (confirming || OwnedWindows.Any(w => w.IsVisible && w.IsDialog)) { RestoreWindow(); return; }
        trayExitRequested = true;
        try { Close(); }
        finally { trayExitRequested = false; }
    }

    private void UpdateTray(int rooms)
    {
        if (tray == null) return;
        tray.ToolTipText = rooms == 0 ? "ADesktop48" :
            Appearance.English ? $"ADesktop48 · {rooms} unread" : $"ADesktop48 · 未读 {rooms}";
        tray.Menu = BuildTrayMenu(SocialUnread.UnreadRooms(), RestoreWindow, id =>
        {
            RestoreWindow();
            // The account may have switched while the context menu was open.
            if (!exiting && !confirming && SocialUnread.Badge(id, false) > 0) OpenRoom(id);
        }, ExitFromTray);
    }

    private static NativeMenu BuildTrayMenu(IReadOnlyList<(string Id, string Name, long Count)> rooms,
        Action restore, Action<string> open, Action exit)
    {
        static NativeMenuItem Item(string label, Action run)
        {
            var item = new NativeMenuItem(label);
            item.Click += (_, _) => run();
            return item;
        }

        bool en = Appearance.English;
        string Label(string name, long count) => en ? $"{name} ({count})" : $"{name}（{count}）";
        string summary = rooms.Count > 0 ? Label(en ? "Unread messages" : "未读消息", rooms.Sum(r => r.Count))
            : en ? "No unread messages" : "暂无未读消息";
        var menu = new NativeMenu
        {
            Item(en ? "Show main window" : "显示主窗口", restore),
            new NativeMenuItemSeparator(),
            new NativeMenuItem(summary) { IsEnabled = false }
        };
        var target = menu;
        foreach (var (index, room) in rooms.Index())
        {
            if (index == 4)
            {
                target = new NativeMenu();
                menu.Add(new NativeMenuItem(en ? "More" : "更多") { Menu = target });
            }
            target.Add(Item(Label(room.Name, room.Count), () => open(room.Id)));
        }
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(Item(Ui.L("退出"), exit));
        return menu;
    }
}
