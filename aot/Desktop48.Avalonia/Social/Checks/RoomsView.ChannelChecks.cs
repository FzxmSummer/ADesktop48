using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    private void CheckChannelMenu(Action<bool,string> check, Action layout, Action<string> save)
    {
        if (!Sample || active == null || direct || room == null) throw new InvalidOperationException();
        void Click(Button target)
        {
            target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            layout();
        }
        Button[] Choices() => ChannelRows.Children.OfType<Button>().ToArray();
        bool Closed() => !ChannelLayer.IsVisible && ChannelRows.Children.Count == 0 && channelWindow == null;
        var original = active;
        var previous = threadSource;
        var message = messages[^1];
        Draft.Text = "current-channel-only";
        layout();
        var before = Feed.Bounds;
        Click(Channels);
        var options = Choices();
        check(options.Length == 4 && options.Count(x => x.Classes.Contains("selected")) == 1 &&
            options[0].Classes.Contains("selected") && Feed.Bounds == before &&
            ChannelMenu.TranslatePoint(default, Channels) is { } offset && offset.Y >= Channels.Bounds.Height &&
            ChannelMenu.Bounds.Right <= RoomColumns.Bounds.Width + 1,
            "Room channel menu is anchored under its button without moving messages");
        var longTitle = options[2].GetVisualDescendants().OfType<TextBlock>()
            .First(x => x.Text == channelOptions[2].Name);
        check(longTitle.TextWrapping == TextWrapping.Wrap && longTitle.Bounds.Height >= 39 &&
            longTitle.TextLayout.TextLines.Count > 1 && longTitle.TextLayout.TextLines.All(line => !line.HasCollapsed),
            "Long Japanese and Chinese channel names wrap to multiple lines in the menu");
        Click(options[0]);
        check(Closed() && threadSource == previous && messages[^1] == message && Draft.Text == "current-channel-only",
            "Selecting the active channel retains the subscription, draft and messages");

        Click(Channels);
        Click(Choices()[1]);
        check(Closed() && CurrentChannel?.Id == "2" && CurrentChannel.ServerId == original.Id &&
            ChannelLabel.Text == channelOptions[1].Name && Channels.Bounds.Width > 140 &&
            ChannelLabel.TextLayout.TextLines.All(line => !line.HasCollapsed) &&
            threadSource != previous && messages.Count > 0 && messages[^1] != message && string.IsNullOrEmpty(Draft.Text),
            "Switching to a longer channel replaces the conversation and clears the old draft");
        save("Room-channel");
        Click(Channels);
        save("Room-channel-menu");
        var selected = Choices()[1];
        check(selected.Classes.Contains("selected") && Choices().Count(x => x.Classes.Contains("selected")) == 1,
            "Channel menu marks only the current conversation");
        DismissChannelsOutside(selected);
        check(ChannelLayer.IsVisible, "A press inside the channel menu does not dismiss it");
        DismissChannelsOutside(Feed);
        check(Closed(), "An outside press closes the channel menu and releases its controls");
        var keyboard = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Down };
        Channels.RaiseEvent(keyboard);
        layout();
        check(keyboard.Handled && ChannelLayer.IsVisible, "The keyboard can open the room channel list");
        var escape = new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        Choices()[1].RaiseEvent(escape);
        check(escape.Handled && Closed() && CurrentChannel?.Id == "2", "Escape dismisses the channel menu without changing selection");
        Click(Channels);
        var stale = Choices()[2];
        var alternate = displayed.First(x => x.Peer.Id != original.Id).Peer;
        SelectMember(alternate.UserId);
        Click(stale);
        check(Closed() && CurrentChannel?.ServerId == alternate.Id && CurrentChannel.Id == "1",
            "Switching members dismisses the menu and invalidates the previous channel buttons");
        SelectMember(original.UserId);
        layout();
    }
}
