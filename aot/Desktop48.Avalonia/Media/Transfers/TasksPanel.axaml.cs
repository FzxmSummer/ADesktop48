using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Interactivity;

namespace Desktop48.Media;

// The shared Transfer class supplies application text separately from file names and paths.
public sealed class TransferTextConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (!Appearance.English || value is not string text) return value;
        int separator = text.IndexOf("  ·  ", StringComparison.Ordinal);
        if (separator > 0) return Ui.L(text[..separator]) + text[separator..];
        const string http = "服务器返回 ", retry = "，请刷新地址后重试。";
        if (text.StartsWith(http, StringComparison.Ordinal) && text.EndsWith(retry, StringComparison.Ordinal))
            return $"HTTP {text[http.Length..^retry.Length]}. Refresh the URL and try again.";
        const string failure = "无法完成任务（";
        if (text.StartsWith(failure, StringComparison.Ordinal) && text.EndsWith("）。", StringComparison.Ordinal))
            return $"Task failed ({text[failure.Length..^2]}).";
        return Ui.L(text);
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public partial class TasksPanel : UserControl
{
    internal event Action? CloseRequested;
    internal static int PanelWidth => Appearance.English ? 580 : 490;

    public TasksPanel()
    {
        InitializeComponent();
        AttachedToVisualTree += (_,_) =>
        {
            Tasks.ItemsSource = MediaHub.Transfers;
            MediaHub.Transfers.CollectionChanged += ResizePanel;
            ResizePanel(null,null);
        };
        DetachedFromVisualTree += (_,_) =>
        {
            MediaHub.Transfers.CollectionChanged -= ResizePanel;
            Tasks.ItemsSource=null;
        };
    }

    private void ResizePanel(object? sender,System.Collections.Specialized.NotifyCollectionChangedEventArgs? e)
    {
        MaxHeight=MediaHub.Transfers.Count switch { 0 => 238, 1 => 246, 2 => 334, 3 => 424, _ => 510 };
    }

    private void CloseClicked(object? sender,RoutedEventArgs e) => CloseRequested?.Invoke();
    private void TaskAction(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: Transfer { CanAct: true } item }) return;
        if (item.Active) item.Pause();
        else if (item.Result is { } path) MediaHub.PlayLocal(path);
        else if (item.Paused) item.Start();
        else
        {
            MediaHub.Forget(item);
            MediaHub.Download(item.Source);
        }
    }

    private void Clear(object? sender, RoutedEventArgs e)
    {
        MediaHub.ClearHistory();
    }

    private void DeleteClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: Transfer { CanRemove: true } item } && MediaHub.Transfers.Contains(item))
            item.Remove();
    }

    private void OpenDirectory(object? sender, RoutedEventArgs e) =>
        AppState.OpenFolder(sender is Control { DataContext: Transfer item } ? item.Folder : AppState.DownloadFolder);
}
