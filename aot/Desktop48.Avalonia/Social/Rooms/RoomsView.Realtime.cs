using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Media;
using Desktop48.Members;

namespace Desktop48.Social;

public partial class RoomsView
{
    private void StartChat(RoomChannel channel, bool reconnect = false)
    {
        if (direct || active == null || !FollowingLive) return;
        bool same = chat != null && chatChannel == channel.Id;
        if (!reconnect && same && chat != null)
        {
            LiveStatus.Text = chat.Connected ? chat.CanSend ? Ui.L("实时消息已连接") : Ui.L("仅可查看消息") : Ui.L("正在使用定时刷新");
            UpdateComposer();
            return;
        }
        StopChat(keepDraft: same);
        chatChannel = channel.Id;
        chatSource = new();
        var current = chat = new RoomChat(channel, active.UserId, chatSource.Token, active.Official);
        bool wasConnected = false;
        current.Pushed += OnPush;
        current.MicChanged += RequestMicRefresh;
        current.State += status =>
        {
            if (chat != current) return;
            LiveStatus.Text = status;
            ConnectionDot.Fill = current.Connected ? Avalonia.Media.Brushes.MediumSeaGreen : Avalonia.Media.Brushes.Silver;
            poll.Interval = TimeSpan.FromSeconds(current.Connected ? 30 : 8);
            UpdateComposer();
            if (!current.Connected) return;
            if (wasConnected && threadSource != null && AppState.Settings.AutoRefresh && nearBottom && ActiveWindow)
                _ = ReadAsync(0, threadSource.Token, refresh: true);
            wasConnected = true;
        };
        _ = current.ListenAsync();
    }

    private void StopChat(bool keepDraft = false)
    {
        var previous = chat;
        chat = null;
        chatChannel = null;
        Cancel(ref chatSource);
        previous?.DetachView();
        sending = false;
        if (!keepDraft)
        {
            pending = null;
            Draft.Clear();
            ClearReply(null, null);
            Notify("");
        }
        ConnectionDot.Fill = Avalonia.Media.Brushes.Silver;
        if (!direct) SendLabel.Text = Ui.L("发送");
        UpdateComposer();
    }

    private void UpdateComposer() => SetComposerState(chat?.Connected == true, chat?.CanSend == true, chat?.CanGift == true);

    // The editor, action slots and send button are measured once per width.
    // A transport reconnect only affects availability, never the feed viewport.
    private void SetComposerState(bool connected, bool canSend, bool canGift)
    {
        if (direct)
        {
            UpdateQuestionTarget();
            return;
        }
        bool live = FollowingLive && active != null && mounted;
        bool writable = live && connected && canSend && !sending;
        SendButton.IsEnabled = Draft.IsEnabled = writable;
        Gift.IsEnabled = live && connected && canGift;
        Draft.PlaceholderText = writable ? Ui.L("输入消息    Enter 发送，Shift + Enter 换行")
            : !live ? (Appearance.English ? "Return to live chat to send" : "返回实时消息后可发言")
            : sending ? Ui.L("正在发送…")
            : connected ? Ui.L("当前频道暂不可发言") : Ui.L("请等待连接，或点击右上角刷新重连");
    }

    private void OnPush(ChatMessage row)
    {
        if (active == null || direct || chat == null || !FollowingLive || !SameSession || messageIds.Contains(row.Id)) return;
        ConfirmDelivery(row);
        bool own = row.SenderId == Account.UserId;
        if (Scope.SelectedIndex == 0 && row.SenderId != active.UserId && !own) return;
        bool atEnd = nearBottom && ActiveWindow;
        bool insert = atEnd || messages.Count < 600;
        if (insert && !RegisterRow(row)) return;
        if (CurrentChannel is { } channel && !own)
            SocialUnread.Observe(active.Id,channel,channel.Id==room?.Id,row,seen:false);
        if (atEnd)
        {
            Append(row, registered: true);
        }
        else
        {
            LatestLabel.Text = Ui.L("有新消息");
            Latest.Classes.Add("highlight");
            // Do not move the viewport while someone is reading history.
            if (insert) Append(row, scroll: false, registered: true);
        }
        if (row.SenderId == active.UserId) UpdateRoomPreview(row);
    }

    // Refresh the member's preview without waiting for the next account-wide polling pass.
    private void UpdateRoomPreview(ChatMessage latest)
    {
        if (active == null || latest.Time <= active.Updated) return;
        int index = peers.FindIndex(p => p.Id == active.Id);
        if (index < 0 || latest.Time <= peers[index].Updated) return;
        active = peers[index] = peers[index] with { Updated = latest.Time, Preview = latest.Preview };
        if (!searchDelay.IsEnabled) searchDelay.Start();
    }

    private RoomLine Line(ChatMessage row, ChatMessage? previous)
    {
        string? fallback = !Sample && row.SenderId == owner && SameSession ? Account.Avatar :
            row.SenderId == active?.UserId ? active.Avatar :
            directoryById.GetValueOrDefault(row.SenderId)?.Avatar;
        return new RoomLine(row, previous, owner, direct ? null : active?.UserId, !direct && FollowingLive, fallback);
    }

    internal static int InsertAt(IList<RoomLine> rows, long time)
    {
        if (rows.Count == 0 || rows[^1].Message.Time <= time) return rows.Count;
        int low = 0, high = rows.Count;
        while (low < high)
        {
            int mid = low + (high - low) / 2;
            if (rows[mid].Message.Time <= time) low = mid + 1;
            else high = mid;
        }
        return low;
    }

    // A push or a history refresh can confirm delivery even when the direct ACK times out.
    private void ConfirmDelivery(ChatMessage row)
    {
        if (pending is not { } post || !post.Matches(row)) return;
        pending = null;
        if (!post.Unedited(Draft.Text, reply)) return;
        Draft.Clear();
        ClearReply(null, null);
        Notify("");
    }

    private void InsertMessage(ChatMessage row)
    {
        if (ThreadLoading.IsVisible) ThreadLoading.IsVisible = false;
        ConfirmDelivery(row);
        int index = InsertAt(messages, row.Time);
        messages.Insert(index, Line(row, index == 0 ? null : messages[index - 1].Message));
        if (index + 1 < messages.Count)
            messages[index + 1] = Line(messages[index + 1].Message, row);
    }

    // Push and history can use different client IDs for one server message.
    // Never compare text or timestamps, as equal posts can be legitimate.
    private bool RegisterRow(ChatMessage row)
    {
        if (!direct && row.ServerMessageId>0 && serverIds.Contains(row.ServerMessageId)) return false;
        if (!RegisterMessage(row)) return false;
        if (!direct && row.ServerMessageId>0) serverIds.Add(row.ServerMessageId);
        return true;
    }

    private void Append(ChatMessage row, bool scroll = true, bool registered = false)
    {
        if (!registered && !RegisterRow(row)) return;
        InsertMessage(row);
        if (Details.IsVisible && row.HasPicture) RefreshGallery();
        EmptyThread.Text = "";
        if (scroll)
        {
            TrimFeed();
            if (!nearBottom) FollowTail();
            RefreshUnreadAnchor();
            QueueScroll();
        }
    }
}
