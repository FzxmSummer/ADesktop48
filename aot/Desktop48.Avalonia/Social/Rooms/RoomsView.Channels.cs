using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Members;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Social;

public partial class RoomsView
{
    private IReadOnlyList<RoomChannel> channelOptions = [];
    private RoomChannel? selectedChannel;
    private RoomChannel? CurrentChannel => selectedChannel ?? room;
    private Window? channelWindow;

    private static bool SameChannel(RoomChannel? a, RoomChannel b) =>
        a?.Id == b.Id && a.ServerId == b.ServerId;

    private static string ChannelName(RoomChannel value) => value.Name.Trim() is "" or "主房间"
        ? Ui.L("主房间") : value.Name.Trim();

    private void ConfigureChannels()
    {
        // Keep room identity and actions visible even at the minimum window width.
        Heading.SizeChanged += (_, e) =>
        {
            ChannelSlot.MaxWidth = Math.Clamp(e.NewSize.Width - 450, 146, 436);
            UpdateMicHeader();
        };
        Channels.KeyDown += (_, e) =>
        {
            if (e.Key is not (Key.Down or Key.Up) || e.KeyModifiers is not (KeyModifiers.None or KeyModifiers.Alt)) return;
            e.Handled = true;
            if (!ChannelLayer.IsVisible) OpenChannelMenu();
        };
        ChannelMenu.AddHandler(KeyDownEvent, ChannelMenuKey, RoutingStrategies.Tunnel);
    }

    private void ResetChannels()
    {
        CloseChannelMenu();
        channelOptions = [];
        selectedChannel = null;
        Channels.IsVisible = false;
        ChannelUnread.IsVisible = false;
        ChannelLabel.Text = "";
        ChannelHint.Text = Ui.L("主房间");
        ToolTip.SetTip(ChannelHint, null);
        ToolTip.SetTip(Channels, null);
        AutomationProperties.SetName(Channels, Ui.L("切换频道"));
    }

    private void SetChannels(IReadOnlyList<RoomChannel> options)
    {
        var next = options.FirstOrDefault(c => SameChannel(CurrentChannel, c));
        if (next == null || next.ServerId != room?.ServerId) return;
        CloseChannelMenu();
        channelOptions = options;
        SetCurrentChannel(next);
    }

    private void SetCurrentChannel(RoomChannel channel)
    {
        selectedChannel = channel;
        SelectMicChannel(channel);
        string name = ChannelName(channel);
        ChannelHint.Text = ChannelLabel.Text = name;
        ToolTip.SetTip(ChannelHint, name);
        Caption.Describe(Channels, $"{Ui.L("切换频道")}  ·  {name}");
        Channels.IsVisible = channelOptions.Count > 1;
        UpdateChannelUnread();
    }

    private void UpdateChannelUnread() => ChannelUnread.IsVisible = !Sample &&
        channelOptions.Any(c=>c.Id!=CurrentChannel?.Id && SocialUnread.ChannelBadge(c.Id)>0);

    private void ToggleChannels(object? sender, RoutedEventArgs e)
    {
        if (!DismissChannels()) OpenChannelMenu();
    }

    private void OpenChannelMenu()
    {
        if (!mounted || active == null || !SameSession || direct || !Channels.IsEffectivelyVisible ||
            ChannelLayer.IsVisible || channelOptions.Count < 2) return;

        Button? current = null;
        foreach (var option in channelOptions)
        {
            bool selected = SameChannel(CurrentChannel, option);
            var name = ChannelName(option);
            var text = new TextBlock
            {
                Text = name, TextWrapping = TextWrapping.Wrap, FontSize = 14, LineHeight = 21,
                Foreground = selected ? Skin.SelectedInk : Skin.Ink,
                FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal,
                VerticalAlignment = VerticalAlignment.Center
            };
            var row = DirectoryUi.Row("Auto,*,20",
                DirectoryUi.Symbol(Glyph.NumberSymbol, 16, selected ? Skin.Accent : Skin.Muted),
                text, DirectoryUi.Symbol(Glyph.Checkmark, 17, Skin.Accent, true));
            row.Children[2].IsVisible = selected;
            if (!selected && !Sample && SocialUnread.ChannelBadge(option.Id)>0)
            {
                var dot = new Border { Width=8,Height=8,CornerRadius=new CornerRadius(4),
                    Background=Brush.Parse("#E83362"),VerticalAlignment=VerticalAlignment.Center };
                Grid.SetColumn(dot,2);
                row.Children.Add(dot);
            }
            var item = new Button { Classes = { "channelChoice" }, Content = row, Tag = option };
            if (selected)
            {
                current = item;
                item.Classes.Add("selected");
            }
            AutomationProperties.SetName(item, selected ? name + (Appearance.English ? " · Selected" : " · 已选中") : name);
            item.Click += ClickChannel;
            ChannelRows.Children.Add(item);
        }
        ChannelLayer.IsVisible = true;
        ChannelArrow.Icon = Glyph.ChevronUp;
        Channels.Classes.Add("highlight");
        channelWindow = TopLevel.GetTopLevel(this) as Window;
        if (channelWindow != null) channelWindow.Deactivated += ChannelDeactivated;
        Channels.LayoutUpdated += PositionChannelMenu;
        PositionChannelMenu(null, EventArgs.Empty);
        ChannelScroll.ScrollToHome();
        if (current == null) return;
        current.Focus(NavigationMethod.Directional);
        Dispatcher.UIThread.Post(() =>
        {
            if (current.Parent == ChannelRows && current.IsFocused) current.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void PositionChannelMenu(object? sender, EventArgs e)
    {
        // The Canvas keeps opening and scrolling the menu out of conversation layout.
        if (Channels.TranslatePoint(new Point(Channels.Bounds.Width, Channels.Bounds.Height), RoomColumns)
            is not { } bottomRight) return;
        double width = Math.Clamp(Math.Max(Channels.Bounds.Width, Heading.Bounds.Width * .43), 310, 436);
        double top = Math.Round(bottomRight.Y + 7);
        ChannelMenu.Width = width;
        ChannelMenu.MaxHeight = Math.Clamp(RoomColumns.Bounds.Height - top - 10, 100, 380);
        Canvas.SetLeft(ChannelMenu, Math.Max(0, Math.Round(bottomRight.X - width)));
        Canvas.SetTop(ChannelMenu, top);
    }

    private void ChannelMenuKey(object? sender, KeyEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || !ChannelLayer.IsVisible) return;
        if (e.Key == Key.Escape) { e.Handled = DismissChannels(); return; }
        var choices = ChannelRows.Children;
        int count = choices.Count;
        if (count == 0 || e.Source is not Button item) return;
        int index = choices.IndexOf(item);
        if (index < 0) return;
        int next = e.Key switch
        {
            Key.Up => (index + count - 1) % count, Key.Down => (index + 1) % count,
            Key.Home => 0, Key.End => count - 1, _ => -1
        };
        if (next < 0) return;
        e.Handled = true;
        choices[next].Focus(NavigationMethod.Directional);
        choices[next].BringIntoView();
    }

    private void ClickChannel(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: RoomChannel channel } item || item.Parent != ChannelRows ||
            !ChannelLayer.IsVisible || !mounted || active == null || !SameSession || channel.ServerId != room?.ServerId) return;
        DismissChannels();
        if (SameChannel(CurrentChannel, channel)) return;
        StopChat();
        SetCurrentChannel(channel);
        BeginThread();
    }

    internal bool DismissChannels()
    {
        if (!ChannelLayer.IsVisible) return false;
        CloseChannelMenu();
        if (Channels.IsEffectivelyVisible) Channels.Focus();
        return true;
    }

    internal void DismissChannelsOutside(Visual? source)
    {
        if (!ChannelLayer.IsVisible || source == null || source == Channels || Channels.IsVisualAncestorOf(source) ||
            source == ChannelMenu || ChannelMenu.IsVisualAncestorOf(source)) return;
        CloseChannelMenu();
    }

    private void ChannelDeactivated(object? sender, EventArgs e) => CloseChannelMenu();

    private void CloseChannelMenu()
    {
        if (!ChannelLayer.IsVisible) return;
        Channels.LayoutUpdated -= PositionChannelMenu;
        if (channelWindow != null) channelWindow.Deactivated -= ChannelDeactivated;
        channelWindow = null;
        ChannelLayer.IsVisible = false;
        Channels.Classes.Remove("highlight");
        ChannelArrow.Icon = Glyph.ChevronDown;
        ChannelRows.Children.Clear();
    }
}
