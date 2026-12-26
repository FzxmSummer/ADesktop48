using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using FluentIcons.Common;

namespace Desktop48.Social;

public partial class RoomsView : UserControl
{
    private bool showDetails = AppState.Settings.ShowRoomDetails;
    private int widthStep = -1;

    private RoomIdentity Identity(string id)
    {
        if (!directoryById.TryGetValue(id, out var model)) return RoomIdentity.Default;
        var key = (model.Group, model.Team, model.TeamColor);
        if (!identities.TryGetValue(key, out var value))
            identities[key] = value = new RoomIdentity(model);
        return value;
    }

    private void Header(Peer peer)
    {
        var identity = Identity(peer.UserId);
        HeadInitial.Text = DetailInitial.Text = peer.Initial;
        if (direct) SetImage(HeadAvatar, peer.Avatar, 96);
        else SetRoomImage(HeadAvatar, RoomAvatar(peer));
        HeadTeam.IsVisible = identity.HasTeam;
        HeadTeam.Background = identity.Tint;
        HeadTeam.BorderBrush = identity.Outline;
        HeadTeamText.Foreground = identity.Ink;
        HeadTeamText.Text = identity.Team;
        UpdateLiveHeader();
        DetailName.Text = peer.Name;
        if (!direct && infoLife == null) PrepareDetails(peer);
        else if (!direct && Details.IsVisible) ShowDetails(peer);
        UpdatePin();
        FitDetails();
    }

    private void UpdatePin()
    {
        if (direct || active == null) return;
        bool pinned = pins.Has(active.Id);
        PinCaption.Text = pinned ? Ui.L("已置顶") : Ui.L("置顶");
        PinSymbol.IconVariant = pinned ? IconVariant.Filled : IconVariant.Regular;
        PinHead.Classes.Set("highlight", pinned);
        ToolTip.SetTip(PinHead, pinned ? Ui.L("取消置顶") : Ui.L("置顶房间"));
    }

    private void HeaderPin(object? sender, RoutedEventArgs e)
    {
        if (active != null) TogglePin(active);
    }

    private void RowPin(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: RoomEntry entry }) TogglePin(entry.Peer);
        e.Handled = true;
    }

    private void PeerMenu(object? sender, ContextRequestedEventArgs e)
    {
        if (direct || sender is not Control { DataContext: RoomEntry entry } source) return;
        var item = new MenuItem { Header = entry.PinLabel };
        item.Click += (_, _) => TogglePin(entry.Peer);
        var menu = new ContextMenu { Items = { item } };
        menu.Open(source);
        e.Handled = true;
    }

    private void TogglePin(Peer peer)
    {
        if (direct || !mounted || owner == null || owner != CurrentOwner()) return;
        if (!pins.Toggle(peer.Id))
        {
            ListNote.Text = Ui.L("无法保存置顶，请检查数据目录权限。");
            ListNote.IsVisible = true;
            return;
        }
        sortOnPreview = false;
        ApplySearch();
        UpdatePin();
        if (pins.Has(peer.Id)) People.ScrollIntoView(0);
    }

    private void FitDetails()
    {
        ToggleInfo.IsVisible = !direct;
        bool visible = showDetails && !direct;
        bool changed = Details.IsVisible != visible;
        Details.IsVisible = visible;
        ToggleInfo.Classes.Set("highlight", Details.IsVisible);
        bool narrow = FitRoomColumns(visible) < 534 && !direct;
        if (Feed.Classes.Contains("narrow") != narrow)
        {
            Feed.Classes.Set("narrow", narrow);
            DockPanel.SetDock(ScopeBox, narrow ? Dock.Top : Dock.Right);
            ScopeBox.HorizontalAlignment = narrow ? Avalonia.Layout.HorizontalAlignment.Left : Avalonia.Layout.HorizontalAlignment.Stretch;
            ScopeBox.Margin = narrow ? new Thickness(0, 0, 0, 5) : default;
        }
        if (!changed) return;
        if (visible && active != null) ShowDetails(active);
        else
        {
            Gallery.Children.Clear();
            SetImage(DetailCover, null, 480);
            SetImage(DetailAvatar, null, 96);
        }
    }

    // Measure the sidebar against the centered two-panel view, never the monitor.
    // Only individual bubbles need a line-length limit inside the conversation.
    private double FitRoomColumns(bool withDetails)
    {
        double width = Math.Min(Bounds.Width, RoomColumns.MaxWidth);
        int step = Math.Clamp((int)((width - 1200) / 80), 0, 10);
        var columns = RoomColumns.ColumnDefinitions;
        if (widthStep != step)
        {
            widthStep = step;
            columns[0].MaxWidth = 334 + 10 * step;
            columns[1].Width = new GridLength(14 + 2 * (step / 3));
            Details.Width = 268 + 12 * Math.Clamp(step - 1, 0, 7);
            CoverPanel.Height = Math.Round((Details.Width - 33) * .51);
            Gallery.ItemWidth = Gallery.ItemHeight = (Details.Width - 52) / 3;
            Feed.Classes.Set("spacious", step >= 3);
        }
        double aside = withDetails ? Details.Width : 0;
        double available = width - columns[1].Width.Value;
        return available - Math.Clamp(available * .28, columns[0].MinWidth, columns[0].MaxWidth) - aside;
    }

    private void ToggleDetails(object? sender, RoutedEventArgs e)
    {
        if (direct) return;
        AppState.Settings.ShowRoomDetails = showDetails = !showDetails;
        if (!AppState.Save()) AppState.Notify(Ui.L("无法写入设置，请检查数据目录权限。"));
        FitDetails();
    }

    private void OpenReplays(object? sender, RoutedEventArgs e)
    {
        if (!StartupProbe.Active && active != null) AppState.OpenReplays(active.UserId, active.Name);
    }

    private static void SetImage(Image image, string? url, int width)
    {
        if (StartupProbe.Active)
        {
            if (url?.StartsWith("https://example.invalid/room-cache-", StringComparison.Ordinal)==true)
            {
                if (image.Source is DrawingImage) image.Source=null;
                Images.SetUrl(image,url,width);
                return;
            }
            if (image is RoomThumbnail) Images.SetUrl(image,null,width);
            image.Source = url == SamplePicture ? SampleScene() : null;
            return;
        }
        Images.SetUrl(image, url, width);
    }

    private void AvatarChanged(object? sender, EventArgs e)
    {
        if (sender is not Image image) return;
        if (!direct && image.Classes.Contains("sidebarAvatar"))
            SetRoomImage(image, image.DataContext as string);
        else SetImage(image, image.DataContext switch
        {
            string avatar => avatar,
            RoomLine row when row.ShowHeader => row.Avatar,
            _ => null
        }, 96);
    }

    private void SetRoomImage(Image image, string? url)
    {
        if (Sample && url == SamplePicture)
        {
            Images.SetUrl(image, null, 96);
            image.Source = SampleScene();
            return;
        }
        if (Sample && image.Source is DrawingImage) image.Source = null;
        Images.SetRoomIcon(image, url, owner);
    }

    private void PictureChanged(object? sender, EventArgs e)
    {
        if (sender is Image image)
            SetImage(image, (image.DataContext as RoomLine)?.Message.Picture, 480);
    }

    private async void CopyMessage(object? sender, RoutedEventArgs e)
    {
        if (StartupProbe.Active || sender is not Button { DataContext: RoomLine row }) return;
        try
        {
            if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
                await clipboard.SetTextAsync(row.DisplayBody);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (mounted) Progress.Text = Ui.L("复制失败，请重试");
        }
    }

}
