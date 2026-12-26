using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Members;

namespace Desktop48.Social;

public partial class RoomsView
{
    // Do not retain a credential. Only the very same active login may reuse its view.
    private readonly WeakReference<string> login = new(Sample ? "" : Account.Token);
    private bool SameSession => owner != null && owner == CurrentOwner() &&
        (Sample || login.TryGetTarget(out var current) && ReferenceEquals(current, Account.Token));
    private bool suspended, restoringViewport;
    private int scrollVersion;
    private Vector sidebarOffset, feedOffset;
    private RoomChannel? cachedMain;
    private long previewsAt, suspendedAt;

    // Keep a short data-only tail for recently visited public member rooms. The
    // currently open view is kept separately. No credentials, controls or drafts.
    private sealed record RecentRoom(string Id, int Scope, RoomChannel Main, RoomLine[] Rows, long Older, long At);
    private static int RecentLimit => 8;
    private static int TailLimit => 80;
    private const long RecheckRouteMs = 120_000;
    private const long RecentLifetimeMs = 600_000;
    private readonly List<RecentRoom> recent = [];

    private void RememberRoom()
    {
        if (direct || active == null || !FollowingLive || messages.Count == 0 ||
            !SameSession ||
            (room ?? cachedMain) is not { } main ||
            CurrentChannel is { } channel && (channel.Id != main.Id || channel.ServerId != main.ServerId)) return;
        recent.RemoveAll(r => r.Id == active.Id && r.Scope == Scope.SelectedIndex);
        if (recent.Count >= RecentLimit) recent.RemoveAt(0);
        int start = Math.Max(0,messages.Count - TailLimit);
        var tail = new RoomLine[messages.Count-start];
        for (int i=0;i<tail.Length;i++) tail[i]=messages[start+i];
        if (start>0) tail[0]=Line(tail[0].Message,null);
        recent.Add(new(active.Id,Scope.SelectedIndex,main,tail,
            start>0 ? tail[0].Message.Time : older,Environment.TickCount64));
    }

    // Take the destination before saving the outgoing room so an exact-capacity
    // hit cannot evict itself. The route is rechecked before joining the chat.
    private RecentRoom? TakeRoom(Peer peer,int? destinationScope=null)
    {
        int scope=destinationScope ?? Scope.SelectedIndex;
        if (direct || scope==(int)MessageScope.Essence || !SameSession ||
            !Sample && MemberFlags.IsBlocked(peer.UserId)) return null;
        recent.RemoveAll(entry => Environment.TickCount64 - entry.At >= RecentLifetimeMs);
        var saved = recent.Find(r => r.Id == peer.Id && r.Scope == scope);
        if (saved == null) return null;
        recent.Remove(saved);
        if (!Sample && !SocialUnread.CanRestoreMain(peer.Id,saved.Main)) return null;
        return saved;
    }

    // Replace neither the ItemsSource nor an unchanged row on an unread/preview tick.
    private void SyncRows(List<Peer> results)
    {
        bool aligned = displayed.Count == results.Count;
        for (int i = 0; aligned && i < results.Count; i++)
            aligned = displayed[i].Peer.Id == results[i].Id;
        if (!aligned)
        {
            var wanted = results.Select(p => p.Id).ToHashSet();
            for (int i = displayed.Count - 1; i >= 0; i--)
                if (!wanted.Contains(displayed[i].Peer.Id)) displayed.RemoveAt(i);
        }
        for (int i = 0; i < results.Count; i++)
        {
            var peer = results[i];
            long badge = Sample ? peer.Unread : SocialUnread.Badge(peer.Id, direct);
            if (peer.Unread != badge) peer = peer with { Unread = badge };
            var identity = Identity(peer.UserId);
            bool pinned = pins.Has(peer.Id);
            if (!aligned && (i >= displayed.Count || displayed[i].Peer.Id != peer.Id))
            {
                int found = i + 1;
                while (found < displayed.Count && displayed[found].Peer.Id != peer.Id) found++;
                if (found < displayed.Count) displayed.Move(found, i);
                else
                {
                    displayed.Insert(i, new RoomEntry(peer, identity, pinned, !direct));
                    SetBroadcastBadges(displayed[i]);
                    continue;
                }
            }
            var entry = displayed[i];
            if (entry.Pinned != pinned || entry.Identity != identity || entry.Peer.UserId != peer.UserId ||
                entry.Peer.Avatar != peer.Avatar || entry.Peer.Name != peer.Name)
                displayed[i] = new RoomEntry(peer, identity, pinned, !direct);
            else if (entry.Peer != peer) entry.Update(peer);
            SetBroadcastBadges(displayed[i]);
        }
    }

    private void InvalidateScroll()
    {
        scrollVersion++;
        scrollQueued = historyQueued = restoringViewport = false;
    }

    private static ScrollViewer? ScrollOf(ListBox list) =>
        list.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();

    private void SuspendRooms()
    {
        CloseChannelMenu();
        suspended = true;
        suspendedAt = Environment.TickCount64;
        if (displayed.Count > 0) sortOnPreview = false;
        savedFeedAnchor = nearBottom ? null : FirstVisible();
        InvalidateScroll();
        sidebarOffset = ScrollOf(People)?.Offset ?? default;
        feedOffset = ScrollOf(Feed)?.Offset ?? default;
        poll.Stop();
        Cancel(ref threadSource);
        Cancel(ref channelSource);
        ThreadLoading.IsVisible = false;
        StopChat();
        HidePhoto();
        if (infoLife != null && !StartupProbe.Active) MemberFlags.Changed -= FollowChanged;
        Cancel(ref infoLife);
        Cancel(ref saving);
        followBusy = reading = false;
        SaveStatus.IsVisible = FollowHint.IsVisible = false;
        DownloadLabel.Text = Ui.L("下载");
        SavePhotoButton.IsEnabled = true;
        // A long manual history walk must not make a hidden view grow unbounded.
        if (messages.Count > 600)
        {
            TrimFeed();
            feedOffset = default;
            if (savedFeedAnchor!=null && !messageIds.Contains(savedFeedAnchor.Id)) savedFeedAnchor=null;
        }
    }

    private void ResumeRooms()
    {
        suspended = false;
        listSource = new();
        Date.DisplayDateEnd = DateTime.Today;
        long now = Environment.TickCount64;
        recent.RemoveAll(entry => now - entry.At >= RecentLifetimeMs);
        if (!Sample)
        {
            recent.RemoveAll(r => MemberFlags.IsBlocked(r.Id));
            if (active != null && MemberFlags.IsBlocked(active.UserId)) ResetThread();
        }
        ApplySearch();
        bool resumeThread = active != null && Thread.IsVisible;
        if (resumeThread)
        {
            // The shell bounds the parked page and its lifetime. Time alone
            // need not discard its live viewport. Revalidate a long-idle route
            // in place, unless a confirmed move/closure already invalidated it.
            if (!Sample && (room ?? cachedMain) is { } main &&
                !SocialUnread.CanRestoreMain(active!.Id,main))
            {
                ResetChannels();
                room = null;
                ClearMessages();
                overview = null;
                feedOffset = default;
                savedFeedAnchor = null;
                if (Details.IsVisible) ShowOverview(active!);
                ThreadLoading.IsVisible = true;
            }
            else if (!Sample && FollowingLive && room!=null && now-suspendedAt>=RecheckRouteMs)
                cachedMain=room;
            // Preserve the existing details and gallery without starting a second
            // member sync. The directory refresh below will notify the card if needed.
            infoLife = new();
            if (!StartupProbe.Active) MemberFlags.Changed += FollowChanged;
            if (Details.IsVisible) UpdateFollow();
            Previous.IsEnabled = older > 0;
            if (Sample) SampleComposer();
            else
            {
                threadSource = new();
                _ = RefreshVisibleRoomAsync(threadSource.Token);
            }
        }
        restoringViewport = true;
        int version = scrollVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (scrollVersion != version || !mounted) return;
            if (ScrollOf(People) is { } list) list.Offset = sidebarOffset;
            restoringViewport = false;
            if (resumeThread && !nearBottom && ScrollOf(Feed) is { } feed)
            {
                if (savedFeedAnchor!=null) RestoreHistory(savedFeedAnchor);
                else feed.Offset=feedOffset;
            }
            else if (resumeThread)
            {
                captureOnReturn=true;
                QueueScroll();
            }
            savedFeedAnchor=null;
            QueueHistory();
        }, DispatcherPriority.Normal);
        if (!Sample) _ = RefreshDirectoryAsync(listSource.Token);
    }

    // Rapidly moving through tabs should not initiate a login or hit a preview endpoint.
    private async Task RefreshDirectoryAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(150, ct);
            if (!ct.IsCancellationRequested && SameSession) await LoadListAsync(ct, background: true);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private async Task RefreshVisibleRoomAsync(CancellationToken ct)
    {
        // Reserve the initial request before the delay. Otherwise a preview
        // can start a poll first and the initial chat subscription is skipped.
        reading=true;
        try
        {
            await Task.Delay(150, ct);
            if (ct.IsCancellationRequested) return;
            reading=false;
            if (active == null || !SameSession) return;
            if (room != null && cachedMain==null && overview == null && channelSource == null)
            {
                channelSource = new();
                _ = LoadChannelsAsync(room, channelSource.Token);
            }
            if (!FollowingLive && messages.Count > 0) { QueueHistory(); return; }
            await ReadAsync(ThreadCursor(), ct, first: true, refresh: messages.Count > 0);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
