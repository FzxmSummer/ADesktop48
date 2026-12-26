using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Desktop48.Social;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        Skin.Install(this);
    }
    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppState.Save();
            _ = Images.TrimAsync();
            desktop.MainWindow = new MainWindow();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

public static partial class AppState
{
    internal static MainWindow Main => Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: MainWindow main }
        ? main : throw new InvalidOperationException(Ui.L("应用主窗口尚未初始化。"));
    public static void SignIn()
    {
        var window = Main;
        window.RestoreWindow();
        window.OpenAccount();
    }
    public static void OpenReplays(string userId, string name) => Main.OpenReplays(userId, name);
    public static void OpenRoom(string userId) => Main.OpenRoom(userId);
    public static void Notify(string message)
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(() => Notify(message)); return; }
        _ = Dialog(message, false);
    }

    internal static Task<bool> Dialog(string text, bool ask)
    {
        var dialog = new Window
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Title = "ADesktop48", ShowInTaskbar = false,
            SizeToContent = SizeToContent.Height, Width = 420, CanResize = false, Background = Skin.Surface
        };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        if (ask) actions.Children.Add(ActionButton(Ui.L("取消"), () => dialog.Close(false)));
        var ok = ActionButton(ask ? Ui.L("退出") : Ui.L("确定"), () => dialog.Close(true));
        ok.Classes.Add("primary");
        actions.Children.Add(ok);
        dialog.Content = new StackPanel { Margin = new Thickness(24), Spacing = 22, Children = { Paragraph(text), actions } };
        Window owner = Main;
        if (!ask && Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            owner = desktop.Windows.FirstOrDefault(w => w.IsVisible && w.IsActive) ?? owner;
        // A hidden window cannot own an Avalonia dialog. User actions in a separate
        // player normally use that player as their owner without un-hiding the main window.
        if (owner is MainWindow main && !main.IsVisible) main.RestoreWindow();
        return dialog.ShowDialog<bool>(owner);
    }
}


