using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;

namespace Desktop48.Social;

internal static class SessionChecks
{
    internal static void CheckLayout(RoomsView rooms, Action<bool, string> check) => rooms.CheckLayout(check);

    internal static void Run(RoomsView rooms, Action<bool, string> check, Action layout, Action away, Action back)
        => rooms.CheckSession(check, layout, away, back);
}

public partial class RoomsView
{
    internal void PreviewActions(bool show)
    {
        if (!Sample) return;
        bool highlighted = false;
        foreach (var actions in Feed.GetVisualDescendants().OfType<StackPanel>()
                     .Where(p => p.Classes.Contains("actions")))
        {
            if (!show) actions.ClearValue(OpacityProperty);
            else if (!highlighted && actions.DataContext is RoomLine { Own:false, Message.HasBody:true } &&
                actions.TranslatePoint(default, Feed) is { Y: >= 0 } point && point.Y+actions.Bounds.Height <= Feed.Bounds.Height)
            {
                actions.Opacity = 1;
                highlighted = true;
            }
        }
    }

    internal void CheckComposer(Action<bool,string> check, Action layout, Action<string> save)
    {
        if (!Sample || direct || active == null) throw new InvalidOperationException();
        var id = active.Id;
        var target = displayed.First(x => x.Peer.Id != id).Peer;
        layout();
        var rects = (Composer.Bounds, Feed.Bounds, Draft.Bounds, SendButton.Bounds, Gift.Bounds, Heading.Bounds);
        bool Stable() => Composer.IsEffectivelyVisible && rects ==
            (Composer.Bounds, Feed.Bounds, Draft.Bounds, SendButton.Bounds, Gift.Bounds, Heading.Bounds);
        var picker=Draft.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="RoomEmoji");
        Draft.Text="晚上好";
        Draft.CaretIndex=2;
        check(picker.IsEffectivelyVisible && picker.IsEffectivelyEnabled &&
            picker.TranslatePoint(default,Draft) is { } p && p.X+picker.Bounds.Width<=Draft.Bounds.Width &&
            EmojiPicker.Insert(Draft,"😊") && Draft.Text=="晚上😊好", "Room emoji inserts inside the active draft");
        save("Room-emoji");
        check(Stable(),"Room emoji keeps the conversation and composer in place");
        Draft.Text = "room-specific";
        SelectMember(target.UserId);
        StopChat();
        LiveStatus.Text = Ui.L("正在连接实时消息…");
        Channels.IsVisible = false;
        save("Room-connecting");
        check(Stable() && string.IsNullOrEmpty(Draft.Text) && !Draft.IsEnabled && !Gift.IsEnabled && !SendButton.IsEnabled,
            "Changing rooms discards old draft and holds all composer slots during connection");
        SetComposerState(true, false, false);
        LiveStatus.Text = Ui.L("仅可查看消息");
        Channels.IsVisible = true;
        save("Room-readonly");
        check(!picker.IsEffectivelyEnabled && !EmojiPicker.Insert(Draft,"😊"),"Read-only room blocks emoji insertion");
        check(Stable() && !Draft.IsEnabled && !Gift.IsEnabled && !SendButton.IsEnabled,
            "Read-only and channel discovery do not move the editor or conversation");
        SetComposerState(true, true, false);
        layout();
        check(Stable() && Draft.IsEnabled && !Gift.IsEnabled && SendButton.IsEnabled,
            "Send permission without gifting keeps the same input width");
        StopChat();
        layout();
        check(Stable() && !Draft.IsEnabled && !Gift.IsEnabled && !SendButton.IsEnabled,
            "Disconnect revokes both actions without collapsing the footer");
        SelectMember(id);
        layout();
        check(Stable() && Draft.IsEnabled && SendButton.IsEnabled && Gift.IsEnabled,
            "Restored room keeps the same message viewport and action locations");
        CheckChannelMenu(check, layout, save);
    }

    internal void CheckLayout(Action<bool, string> check)
    {
        var name = $"{(direct ? "Inbox" : "Rooms")} {Bounds.Width:0} px" + (Details.IsVisible ? " with details" : "");
        check(Sidebar.Bounds.Width is >= 263 and <= 435 &&
            (!Details.IsVisible || Details.Bounds.Width is >= 267 and <= 353) &&
            (Bounds.Width < 1650 || Sidebar.Bounds.Width > 350) &&
            (RoomColumns.Bounds.Width < 2000 || Sidebar.Bounds.Width > 420),
            name + " sidebar widths use available space within the declared range");
        var panels = Feed.GetVisualDescendants().OfType<StackPanel>()
            .Where(p => p.IsEffectivelyVisible && p.Bounds.Width > 0).ToArray();
        var lines = panels.Where(p => p.Classes.Contains("messageRow")).ToArray();
        var blocks = panels.Where(p => p.Classes.Contains("messageBlock")).ToArray();
        check(lines.Length > 0 && blocks.Length > 0 &&
            lines.All(p => p.Bounds.Width <= Feed.Bounds.Width && p.Bounds.Width >= Feed.Bounds.Width - 52) &&
            blocks.All(p => p.Bounds.Width <= 661 && p.Bounds.Width <= Feed.Bounds.Width - 84),
            name + " messages span the feed while bubble widths stay readable");
        if (lines.Length == 0) return;
        double Left(Control control) => control.TranslatePoint(default, this)?.X ?? double.NaN;
        double x = Left(lines[0]);
        check(Math.Abs(x - Left(Heading)) <= 4 && Math.Abs(x - Left(HistoryTools)) <= 3 &&
            (!Composer.IsVisible || Math.Abs(x - Left(direct ? Draft : Ask)) <= 3) &&
            lines.All(p => Math.Abs(x - Left(p)) <= 1),
            name + " avatar columns line up with the heading, toolbar and composer");
        double gutter = Left(Feed) - Left(Sidebar) - Sidebar.Bounds.Width;
        check(Math.Abs(RoomColumns.Bounds.Width - Math.Min(Bounds.Width, RoomColumns.MaxWidth)) <= 1 &&
            Math.Abs(RoomColumns.Bounds.Center.X - Bounds.Width/2) <= 2 &&
            gutter is >= 13 and <= 22 && x - Left(Feed) is >= 14 and <= 20,
            name + " centers both panels together with no extra gap before the first avatar");
        var actions = panels.Where(x => x.Classes.Contains("actions")).ToArray();
        check(actions.Length > 0 && actions.All(action =>
        {
            if (action.Parent is not Grid parent || action.DataContext is not RoomLine line ||
                parent.Children.OfType<StackPanel>().FirstOrDefault(p => p.Classes.Contains("messageContent")) is not { } content)
                return false;
            double distance = line.Own ? Left(content)-Left(action)-action.Bounds.Width :
                Left(action)-Left(content)-content.Bounds.Width;
            return distance is >= 4 and <= 9 && Math.Abs(content.Bounds.Center.Y-action.Bounds.Center.Y) <= 1;
        }), name + " copy and reply controls sit beside the matching bubble");
        if (Sample && !Details.IsVisible && FollowingLive)
        {
            var emojiBodies = Feed.GetVisualDescendants().OfType<SelectableTextBlock>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("chatBody") &&
                    b.DataContext is RoomLine line && line.DisplayBody != line.Message.Body).ToArray();
            if (emojiBodies.Length > 0)
                check(emojiBodies.All(b => b.Text == ((RoomLine)b.DataContext!).DisplayBody),
                    name + " selectable message text renders Pocket emoji rather than raw placeholders");
            var voice = Feed.GetVisualDescendants().OfType<VoiceBar>().FirstOrDefault(b => b.IsEffectivelyVisible);
            check(voice is { Bounds.Width: > 150, DataContext: RoomLine { Message.HasVideo:false } } &&
                voice.GetVisualDescendants().OfType<Button>().Count(b => b.IsEffectivelyVisible &&
                    b.Name is "VoiceToggle" or "VoiceDownload") == 2 &&
                voice.GetVisualDescendants().OfType<ProgressBar>().Any(p => p.Bounds.Width > 60) &&
                voice.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text?.Contains("0:18") == true) &&
                VoicePlayback.Idle, name + " inline voice controls show duration, progress and download without autoplay");
        }
        if (Sample && !direct && !Details.IsVisible && FollowingLive)
        {
            var portrait = Feed.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g =>
                g.Classes.Contains("messageAvatar") && g.IsEffectivelyVisible &&
                g.DataContext is RoomLine { Own:true, Message.HasFrame:true });
            check(portrait?.DataContext is RoomLine sender &&
                portrait.Children.OfType<Border>().Any(b => b.IsEffectivelyVisible &&
                    b.BorderBrush == sender.LevelColor && b.BorderThickness == new Thickness(1) &&
                    b.CornerRadius == new CornerRadius(21) && b.Bounds.Width == 42) &&
                !portrait.GetVisualDescendants().OfType<TextBlock>().Any(t => t.IsEffectivelyVisible) &&
                portrait.GetVisualDescendants().OfType<Image>().ToArray() is [{ IsEffectivelyVisible:true } photo] &&
                photo.Source == SampleScene(),
                name + " decorated sender retains the actual photo and a thin level ring without an overlay");
            check(blocks.Any(block => block.DataContext is RoomLine { Own:true, Message.HasFrame:true } line &&
                block.Children.OfType<Grid>().ToArray() is [var header, var body] &&
                header.GetVisualDescendants().OfType<TextBlock>().Any(t =>
                    t.IsEffectivelyVisible && t.Text == line.Message.LevelLabel) &&
                !block.Children.OfType<StackPanel>().Any() &&
                Math.Abs(body.Bounds.Y - header.Bounds.Bottom - block.Spacing) <= 1),
                name + " level remains beside the nickname with no graphical badge row or empty gap before the bubble");
        }
    }

    // Exercise the actual routed page without making requests or touching a user profile.
    internal void CheckSession(Action<bool, string> check, Action layout, Action away, Action back)
    {
        if (!Sample || direct || !mounted || active == null || messages.Count == 0 || displayed.Count < 8)
            throw new InvalidOperationException("Expected the isolated room fixtures");
        string id = active.Id;
        var selected = People.SelectedItem;
        var rows = displayed.ToArray();
        var last = messages[^1];
        var original = rows[^1].Peer;
        var newer = new ChatMessage("preview-test", peers.Max(p => p.Updated) + 10, original.Name, original.Id,
            "", "今天辛苦了，明天见～", "", "", "", "");
        var list = ScrollOf(People);
        list?.ScrollToEnd();
        layout();
        double offset = list?.Offset.Y ?? 0;
        ReceivePreviews(new Dictionary<string, ChatMessage> { [original.Id] = newer });
        layout();
        check(rows.SequenceEqual(displayed) && displayed[^1].Preview == newer.Body &&
            People.SelectedItem == selected && Math.Abs((list?.Offset.Y ?? 0) - offset) < 1,
            "Preview changes in place without reordering, selecting or scrolling the room list");

        // In probe mode ListenAsync returns before account access or network I/O.
        StartChat(CurrentChannel ?? throw new InvalidOperationException("Expected an offline room channel"));
        var oldChat = chat;
        bool subscribed = oldChat is { HasView:true };
        Draft.Text = "discard when leaving";
        OpenChannelMenu();
        bool channelsOpen = ChannelLayer.IsVisible && ChannelRows.Children.Count > 0;
        away();
        layout();
        check(channelsOpen && !ChannelLayer.IsVisible && ChannelRows.Children.Count == 0 && channelWindow == null,
            "Leaving Rooms closes the channel menu and releases its handlers");
        check(subscribed && oldChat is { HasView:false } && chat == null,
            "A cancelled transport cannot hold the room through its state or push subscribers");
        check(!mounted && suspended && threadSource == null && channelSource == null &&
            chatSource == null && infoLife == null && listSource == null && !poll.IsEnabled &&
            string.IsNullOrEmpty(Draft.Text), "Hidden room stops work and drops drafts");
        back();
        layout();
        check(mounted && !ListLoading.IsVisible && !ThreadLoading.IsVisible &&
            People.SelectedItem == selected && rows.SequenceEqual(displayed) &&
            active?.Id == id && messages.Count > 0 && messages[^1] == last &&
            Math.Abs((ScrollOf(People)?.Offset.Y ?? 0) - offset) < 1,
            "Live to Rooms retains the selected item, viewport, row instances and current messages");

        SelectMember(rows[2].Peer.Id);
        SelectMember(id);
        check(active?.Id == id && messages.Count > 0 && ReferenceEquals(messages[^1],last),
            "Returning to the same member restores the primary channel from memory");
        RefreshList(null, null!);
        check(displayed[0].Pinned && displayed[1].Pinned && displayed[2].Peer.Id == original.Id &&
            active?.Id == id, "Manual refresh can re-sort unpinned rooms without changing selection");
        foreach (var entry in rows.Where(r=>r.Peer.Id!=id).Take(RecentLimit+1)) SelectMember(entry.Peer.Id);
        check(recent.Count == RecentLimit && recent.All(r => r.Rows.Length <= TailLimit && r.Id != id),
            "Recently visited room snapshots have a fixed bound and evict older entries");
        var oldest=recent[0];
        SelectMember(oldest.Id);
        check(messages.SequenceEqual(oldest.Rows) && recent.Count==RecentLimit,
            "Opening the least recently used room at capacity does not evict the requested entry");
        SelectMember(id);
        layout();
        var target = displayed.Select(row => row.Peer).First(p => recent.Any(r => r.Id == p.Id));
        var savedOwner = owner;
        try
        {
            owner = "other-fixture";
            check(TakeRoom(target)==null, "A different account cannot restore a cached room");
        }
        finally { owner = savedOwner; }
        var before = messages.ToArray();
        var order = displayed.ToArray();
        var snapshots=recent.ToArray();
        away();
        suspendedAt -= RecheckRouteMs+1000;
        back();
        layout();
        check(recent.SequenceEqual(snapshots) && active?.Id == id && displayed.SequenceEqual(order) &&
            messages.SequenceEqual(before) &&
            !ThreadLoading.IsVisible && !ListLoading.IsVisible,
            "Returning after two minutes keeps the same room, messages and row order while revalidating");
        away();
        for (int i=0;i<recent.Count;i++)
            recent[i]=recent[i] with { At=recent[i].At-RecentLifetimeMs };
        suspendedAt -= RecentLifetimeMs+1000;
        back();
        layout();
        check(recent.Count==0 && messages.SequenceEqual(before) && active?.Id==id &&
            !ThreadLoading.IsVisible && !ListLoading.IsVisible,
            "A long-idle retained tab expires other rooms independently without clearing its own messages");
        CheckHistoryResume(check,layout,away,back);
        CheckRoomSwitch(check,layout);
        CheckHostStability(check,layout);
        CheckRoomMediaCache(check,layout,away,back);
    }
}
