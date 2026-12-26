using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Desktop48.Social;

internal sealed partial class RoomLine
{
    public string UnreadLabel { get; private set; } = "";
    public bool StartsUnread => UnreadLabel.Length>0;

    internal void SetUnreadLabel(string value)
    {
        if (UnreadLabel==value) return;
        UnreadLabel=value;
        PropertyChanged?.Invoke(this,new(nameof(UnreadLabel)));
        PropertyChanged?.Invoke(this,new(nameof(StartsUnread)));
    }
}

public partial class RoomsView
{
    // A read watermark is a divider, never the initial scroll target. Capture it
    // before clearing the active channel, keeping each room's old position private.
    private RoomMark? entryMark;
    private RoomLine? firstUnread;
    private bool unreadJumped, captureOnReturn=true;

    private void ClearUnreadAnchor()
    {
        firstUnread?.SetUnreadLabel("");
        entryMark=null;
        firstUnread=null;
        unreadJumped=false;
        captureOnReturn=true;
        JumpUnread.IsVisible=false;
    }

    private void CaptureUnread(RoomMark? mark)
    {
        // The same row instances can survive a tab switch. A zero count must
        // retire the previous visit's divider as well as its jump button.
        ClearUnreadAnchor();
        captureOnReturn=false;
        if (mark is not { Count:>0 } || direct || !FollowingLive ||
            active?.Id!=mark.Member || CurrentChannel is not { } channel ||
            channel.Id!=mark.Channel || channel.ServerId!=mark.Server) return;
        entryMark=mark;
        RefreshUnreadAnchor();
    }

    private void RefreshUnreadAnchor()
    {
        if (entryMark is not { } mark) return;
        int index=-1;
        if (mark.SeenId>0)
        {
            for (int i=messages.Count-1;i>=0;i--)
                if (messages[i].Message.ServerMessageId==mark.SeenId) { index=i+1; break; }
        }
        if (index<0)
            for (int i=0;i<messages.Count;i++)
                if (messages[i].Message.Time>mark.Seen) { index=i; break; }
        var next=index>=0 && index<messages.Count ? messages[index] : null;
        if (firstUnread!=next) firstUnread?.SetUnreadLabel("");
        firstUnread=next;
        if (next==null) { JumpUnread.IsVisible=false; return; }
        bool outside=index==0 && mark.Seen>0 && mark.Seen<next.Message.Time && older>0;
        int count=outside ? mark.Count : messages.Count-index;
        string label=outside && count>=50 ? "50+" : count.ToString();
        string title=Appearance.English ? $"{label} new message{(count==1?"":"s")}" : $"{label} 条新消息";
        next.SetUnreadLabel(outside
            ? Appearance.English ? "Earlier unread messages above" : "上方还有更早的未读消息"
            : Appearance.English ? title : $"以下是 {title}");
        JumpUnreadText.Text=title;
    }

    private void UpdateUnreadJump()
    {
        if (!nearBottom || unreadJumped || firstUnread==null)
        {
            JumpUnread.IsVisible=false;
            return;
        }
        JumpUnread.IsVisible=Feed.ContainerFromItem(firstUnread)?.TranslatePoint(default,Feed) is not { Y:>=-1 };
    }

    private void GoToUnread(object? sender,RoutedEventArgs e)
    {
        if (!mounted || !JumpUnread.IsVisible || firstUnread==null || MessageScroll() is not { } scroll) return;
        ReadHistory();
        RestoreHistory(new HistoryAnchor(firstUnread.Message.Id,scroll.Viewport.Height*.25));
    }
}
