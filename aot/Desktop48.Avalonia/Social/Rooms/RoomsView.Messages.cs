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
    private string HistoryProgress() => older > 0
        ? Appearance.English ? $"{messages.Count} loaded" : $"已加载 {messages.Count} 条" : Ui.L("没有更早的消息");

    private async Task ReadAsync(long cursor, CancellationToken ct, bool first = false, bool refresh = false)
    {
        if (reading || active == null || ct.IsCancellationRequested ||
            (Sample ? sampleHistory == null : Account.Token.Length == 0)) return;
        reading = true;
        bool loaded=false;
        if (!refresh) Previous.IsEnabled = false;
        try
        {
            if (first && !refresh)
            {
                ThreadLoading.IsVisible = messages.Count == 0;
                EmptyThread.Text = "";
            }
            else if (!refresh) Progress.Text = Ui.L("正在获取历史消息…");
            if (!direct && (room==null || cachedMain!=null) && !Sample)
            {
                var main = await RoomService.ResolveRoomAsync(active.UserId, ct);
                ct.ThrowIfCancellationRequested();
                if (!SameSession) return;
                if (main==null)
                {
                    if (cachedMain!=null)
                    {
                        ResetChannels();
                        room=null;
                        overview=null;
                        ClearMessages();
                    }
                    throw new InvalidOperationException("该成员暂无可访问的房间。");
                }
                // A jump target may have changed while the cached room was away.
                if (cachedMain != null && (cachedMain.ServerId != main.ServerId || cachedMain.Id != main.Id))
                {
                    ResetChannels();
                    overview=null;
                    ClearMessages();
                    reading = true;
                    cursor = 0;
                    first = true;
                    refresh = false;
                    ThreadLoading.IsVisible = true;
                }
                cachedMain = null;
                room = main;
                SelectMicChannel(main);
                SocialUnread.RememberMain(active.UserId,main);
                // Changing scope/date replaces the history request, not the room.
                channelSource = new();
                _ = LoadChannelsAsync(main, channelSource.Token);
            }
            var channel = CurrentChannel;
            var scope = (MessageScope)Scope.SelectedIndex;
            // The optional history request must not block the independent real-time session.
            if (!Sample && (first || chat == null) && FollowingLive && channel != null) StartChat(channel);
            long lastVisible = messages.LastOrDefault()?.Message.Time ?? 0;
            var page = Sample ? await sampleHistory!(cursor,ct) : await RoomService.ReadAsync(active, channel, scope, cursor, ct);
            ct.ThrowIfCancellationRequested();
            if (!SameSession || channel!=CurrentChannel && (channel==null || !SameChannel(CurrentChannel,channel))) return;
            // An older missing row can arrive over HTTP after a newer push.
            // A cached push and its history row can share an ID but differ in
            // media availability. Repair only the affected attachment in place.
            HistoryAnchor? mediaAnchor = null;
            bool mediaChanged = false, mediaResized = false;
            if (!direct && (first || refresh) && messages.Count > 0)
            {
                foreach (var item in page.Rows)
                {
                    if (!item.HasAttachment || !messageIds.Contains(item.Id) &&
                        (item.ServerMessageId == 0 || !serverIds.Contains(item.ServerMessageId))) continue;
                    for (int i = messages.Count - 1; i >= 0; i--)
                    {
                        var old = messages[i].Message;
                        if (item.ServerMessageId > 0 && old.ServerMessageId > 0
                            ? item.ServerMessageId != old.ServerMessageId : item.Id != old.Id) continue;
                        if (UpdatedMedia(old,item) is { } updated)
                        {
                            if (!old.HasAttachment && !mediaResized)
                            {
                                mediaResized = true;
                                if (!nearBottom) mediaAnchor = FirstVisible();
                            }
                            messages[i] = Line(updated,i == 0 ? null : messages[i-1].Message);
                            mediaChanged = true;
                        }
                        break;
                    }
                }
            }
            var newRows = page.Rows.Where(RegisterRow).ToArray();
            // A refresh can bridge a gap or expand a short cached tail backwards.
            // In both cases continue at the new boundary instead of repeatedly
            // downloading the records just displayed.
            long oldestLoaded=messages.FirstOrDefault()?.Message.Time ?? 0;
            if (!refresh || (lastVisible > 0 && page.Cursor > lastVisible) || messages.Count == 0 ||
                newRows.Length>0 && newRows[0].Time<oldestLoaded)
            {
                older = HistoryCursor(page, cursor, oldestLoaded, first || refresh,
                    newRows.Length, ref historyMisses);
                emptyHistoryPages = newRows.Length == 0 && older > 0 ? emptyHistoryPages + 1 : 0;
                historyFailed = false;
            }
            if (first || refresh)
            {
                // On cache hits the first network page can contain older rows
                // as well as new ones. Keep the actual reading position if the
                // user has already scrolled away from the tail during the wait.
                var anchor=mediaAnchor ?? (!nearBottom && messages.Count>0 && newRows.Length>0 &&
                    newRows[0].Time<messages[^1].Message.Time ? FirstVisible() : null);
                // A push can be shown immediately while the first HTTP page is
                // pending. Commit the merged page once, not as 49 prepends and
                // 49 replaced headers in front of an already visible last row.
                if (newRows.Length>0 && (messages.Count==0 || first && !refresh && nearBottom))
                {
                    var merged=messages.Count==0 ? newRows : messages.Select(x=>x.Message).Concat(newRows)
                        .OrderBy(x=>x.Time).ToArray();
                    var pageRows=new RoomLine[merged.Length];
                    for (int i=0;i<merged.Length;i++)
                    {
                        ConfirmDelivery(merged[i]);
                        pageRows[i]=Line(merged[i],i==0 ? null : merged[i-1]);
                    }
                    messages.ReplacePage(pageRows);
                }
                else if (newRows.Length>0) InsertHistory(newRows);
                if (!refresh || nearBottom)
                {
                    TrimFeed();
                    if (!direct && FollowingLive && channel!=null && captureOnReturn)
                        CaptureUnread(SocialUnread.ChannelMark(channel.Id));
                    else if (newRows.Length>0) RefreshUnreadAnchor();
                    if (messages.Count>0 && (newRows.Length>0 || !refresh || mediaResized)) QueueScroll();
                }
                else if (newRows.Length>0) RefreshUnreadAnchor();
                if (anchor!=null) RestoreHistory(anchor);
            }
            else
            {
                if (newRows.Length > 0)
                {
                    var anchor = nearBottom ? null : FirstVisible();
                    InsertHistory(newRows);
                    RefreshUnreadAnchor();
                    RestoreHistory(anchor);
                }
            }
            if (direct) RoomLine.SyncQuestionStatuses(messages, page.Rows);
            EmptyThread.Text = messages.Count == 0 ? Ui.L("暂无消息") : "";
            if (!direct && FollowingLive && (first || refresh)
                && newRows.LastOrDefault(x => x.SenderId == active.UserId) is { } latest)
                UpdateRoomPreview(latest);
            if (Details.IsVisible && (mediaChanged || newRows.Any(x => x.HasPicture))) RefreshGallery();
            Progress.Text = HistoryProgress();
            loaded=true;
            if (!Sample && first && FollowingLive)
            {
                if (AppState.Settings.AutoRefresh) poll.Start();
            }
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested || !SameSession) return;
            if (!direct && first && refresh && ex is PocketException { Status: 401003 or 401004 or 401005 or 403 })
                ClearMessages();
            if (!refresh) historyFailed = true;
            if (messages.Count == 0) EmptyThread.Text = Error(ex);
            Progress.Text = Ui.L("刷新失败，请重试");
            if (first && chat == null) LiveStatus.Text = Ui.L("暂时无法读取消息");
            if (ex is PocketException { Status: 401003 or 401004 or 401005 or 403 or 429 })
            {
                poll.Stop();
                StopChat();
            }
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                reading = false;
                ThreadLoading.IsVisible = false;
                Previous.IsEnabled = older > 0;
                // An unchanged validation page must not reposition the list.
                // It can still confirm the cached channel and its unread marker.
                if (loaded && refresh && !scrollQueued && nearBottom && MessageScroll() is { } scroll && TailVisible(scroll))
                    ArrivedAtTail();
                if (!refresh || !nearBottom || !scrollQueued && older>0 && MessageScroll() is { } view &&
                    view.Extent.Height<=view.Viewport.Height+1) QueueHistory();
            }
        }
    }

    private static ChatMessage? UpdatedMedia(ChatMessage old, ChatMessage fresh)
    {
        if (old.SenderId is "" or "0" || old.SenderId != fresh.SenderId ||
            !(fresh.Share != null && (old.Share?.Id == fresh.Share.Id || old.IsPhoto) ||
              fresh.IsPhoto && (old.IsPhoto || old.MissingPhoto) ||
              fresh.HasVideo && (old.HasVideo || old.MissingVideo))) return null;
        static string Renew(string before, string after)
        {
            if (before == after || after.Length == 0 || !Uri.TryCreate(after,UriKind.Absolute,out var uri) ||
                !AttachmentHttp.Trusted(uri)) return before;
            if (before.Length == 0) return after;
            return uri.Query.Length > 0 && Uri.TryCreate(before,UriKind.Absolute,out var prior) &&
                prior.GetLeftPart(UriPartial.Path) == uri.GetLeftPart(UriPartial.Path) ? after : before;
        }
        string picture = Renew(old.Picture,fresh.Picture);
        string play = fresh.HasVideo ? Renew(old.PlayUrl,fresh.PlayUrl) : old.PlayUrl;
        if (picture == old.Picture && play == old.PlayUrl && old.Share == fresh.Share && (old.IsSticker || !fresh.IsSticker)) return null;
        return old with
        {
            Picture = picture, PlayUrl = play, PlayLabel = fresh.PlayLabel, Share = fresh.Share, Quote = fresh.Quote,
            MissingPhoto = false, MissingVideo = false, IsSticker=old.IsSticker || fresh.IsSticker,
            Body = old.HasAttachment ? old.Body : fresh.Body,
            ImageWidth = old.HasAttachment ? old.ImageWidth : fresh.ImageWidth,
            ImageHeight = old.HasAttachment ? old.ImageHeight : fresh.ImageHeight,
            VideoDuration = old.VideoDuration.Length > 0 ? old.VideoDuration : fresh.VideoDuration
        };
    }

    private void TrimFeed()
    {
        if (messages.Count <= 600) return;
        int discard = messages.Count - 500;
        for (int i = 0; i < discard; i++)
        {
            var message = messages[i].Message;
            if (message.Voice is { } voice && voice == VoicePlayback.Current) VoicePlayback.Stop();
            messageIds.Remove(message.Id);
            if (message.ServerMessageId>0) serverIds.Remove(message.ServerMessageId);
            if (message.Gift != null) roomGifts.Forget(message.Id);
        }
        messages.DropPrefix(discard, Line(messages[discard].Message, null));
        ReleaseHistoryCapacity();
        if (Details.IsVisible) RefreshGallery();
        older = messages[0].Message.Time;
        historyMisses = emptyHistoryPages = 0;
        historyFailed = false;
        Previous.IsEnabled = older > 0;
    }

    private async void Poll(object? sender, EventArgs e)
    {
        if (threadSource == null || !IsVisible || !AppState.Settings.AutoRefresh || !ActiveWindow || !nearBottom) return;
        await ReadAsync(0, threadSource.Token, refresh: true);
    }

    private async void LoadPrevious(object? sender, RoutedEventArgs e)
    {
        if (threadSource == null || older == 0 || reading || restoringViewport) return;
        if (MessageScroll() is { } scroll && scroll.Extent.Height>scroll.Viewport.Height+1) ReadHistory();
        emptyHistoryPages = 0;
        await ReadAsync(older, threadSource.Token);
    }

    private void JumpLatest(object? sender, RoutedEventArgs e)
    {
        if (Date.SelectedDate != null) Date.SelectedDate = null;
        else if (messages.Count > 0 && FollowingLive && messages.Count < 600)
        {
            FollowTail();
            QueueScroll();
            LatestLabel.Text = Ui.L("最新");
            Latest.Classes.Remove("highlight");
            if (!StartupProbe.Active && threadSource != null) _ = ReadAsync(0, threadSource.Token, refresh: true);
        }
        else BeginThread();
    }

    private void RefreshThread(object? sender, RoutedEventArgs e)
    {
        if (sending) return;
        if (!direct) RequestMicRefresh();
        if (chat != null && (!chat.Connected || !chat.CanSend) && CurrentChannel is { } channel)
            StartChat(channel, reconnect: true);
        if (messages.Count > 0 && threadSource != null)
        {
            if (!Sample) _ = ReadAsync(ThreadCursor(), threadSource.Token, first: true, refresh: true);
            return;
        }
        BeginThread();
    }
}
