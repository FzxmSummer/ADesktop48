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
    private async Task LoadListAsync(CancellationToken ct, bool background = false)
    {
        bool manual = background && sortOnPreview;
        MorePeers.IsEnabled = false;
        try
        {
            if (direct)
            {
                bool firstPage = morePeers == 0;
                var page = await RoomService.ConversationsAsync(morePeers, ct);
                ct.ThrowIfCancellationRequested();
                var byId = peers.ToDictionary(p => p.Id);
                foreach (var row in page.Rows) byId[row.Id] = row;
                morePeers = morePeers == page.Cursor ? 0 : page.Cursor;
                // A previously open conversation may be on a later page. Restore it
                // without walking the whole inbox, then refresh its row on pagination.
                if (firstPage && morePeers > 0 && resume != null) byId.TryAdd(resume.Id, resume);
                peers.Clear();
                peers.AddRange(byId.Values);
                if (active != null && byId.TryGetValue(active.Id, out var latestPeer)) active = latestPeer;
                MorePeers.IsVisible = morePeers > 0;
                SocialUnread.UpdateConversations(page.Rows);
                if (firstPage) RestoreSelection();
                else ApplySearch();
                return;
            }
            var members = MemberDirectory.RoomsAsync(ct);
            if (!background)
            {
                // A slow profile volume must not block the first paint of the placeholders.
                var account = owner;
                var profilePins = Task.Run(() => RoomPins.Open(account), ct);
                var profileIcons = Task.Run(() => RoomIconCache.Open(account, RoomIconCache.Now), ct);
                await Task.WhenAll(members, profilePins, profileIcons);
                ct.ThrowIfCancellationRequested();
                if (account != CurrentOwner() || !SameSession) return;
                pins = await profilePins;
                roomIcons = await profileIcons;
            }
            var directory = await members;
            ct.ThrowIfCancellationRequested();
            bool changed = !ReferenceEquals(directory, directorySource);
            if (changed) MergeDirectory(directory);
            if (!background) RestoreSelection();
            else if (changed)
            {
                if (active != null)
                {
                    if (peers.FirstOrDefault(p => p.Id == active.Id) is { } current)
                    {
                        active = current;
                        if (Thread.IsVisible) { Title.Text = current.Name; Header(current); }
                    }
                    else ResetThread();
                }
                ApplySearch();
            }
            if (Account.Token.Length == 0) return;
            if (background && !manual && previewsAt > 0 && Environment.TickCount64 - previewsAt < 30_000 &&
                MemberFlags.PocketReady) return;
            await MemberFlags.RefreshAsync(ct);
            ct.ThrowIfCancellationRequested();
            ApplySearch();
            try
            {
                await SocialUnread.RefreshRoomsAsync(ct,force:manual);
            }
            catch (Exception) when (!ct.IsCancellationRequested) { /* Optional previews may be offline. */ }
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;
            if (peers.Count == 0) EmptyList.Text = Ui.L("加载失败，请点击刷新重试。");
            ListNote.Text = Error(ex);
            ListNote.IsVisible = true;
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                if (sortOnPreview)
                {
                    SortRooms();
                    if (peers.Count > 0) ApplySearch();
                }
                MorePeers.IsEnabled = true;
                ListLoading.IsVisible = false;
                EmptyList.IsVisible = displayed.Count == 0;
            }
        }
    }

    private void MergeDirectory(IReadOnlyList<Member> directory)
    {
        // The shared directory is immutable. Rebuild only when a different snapshot
        // arrives, keeping the previous order even when the directory itself reordered.
        var previous = peers.ToDictionary(peer => peer.Id);
        var rows = new Dictionary<string, Peer>();
        directoryById.Clear();
        foreach (var m in directory)
        {
            if (m.UserId is "" or "0" || !directoryById.TryAdd(m.UserId, m)) continue;
            var old = previous.GetValueOrDefault(m.UserId);
            var preview = old is { Updated: > 0 } ? old.Preview :
                string.Join("  ", new[] { m.Group, m.Team }.Where(x => x.Length > 0));
            rows[m.UserId] = new Peer(m.UserId, m.UserId, m.Name, m.Avatar,
                preview, old?.Updated ?? 0, SearchText: $"{m.Nickname} {m.Abbr} {m.Pinyin} {m.Group} {m.Team}") { IsRoom=true, Official=m.Official };
        }
        peers.Clear();
        foreach (var id in previous.Keys)
            if (rows.Remove(id, out var existing)) peers.Add(existing);
        peers.AddRange(rows.Values);
        directorySource = directory;
    }

    private void RestoreSelection()
    {
        var id = resume?.Id ?? requestedUser;
        resume = null;
        if (id != null && owner != null && owner == CurrentOwner() && (direct || Sample || !MemberFlags.IsBlocked(id)) &&
            peers.FirstOrDefault(p => p.Id == id) is { } target)
            ShowPeer(target);
        ApplySearch();
        if (People.SelectedItem is RoomEntry selected) People.ScrollIntoView(selected);
    }

    private void ReceiveDirect(IReadOnlyList<Peer> data)
    {
        if (!direct || !mounted || listSource == null || !MorePeers.IsEnabled) return;
        var byId = data.DistinctBy(x => x.Id).ToDictionary(x => x.Id);
        for (int i = 0; i < peers.Count; i++)
            if (byId.Remove(peers[i].Id, out var current))
            {
                peers[i] = current;
                if (active?.Id == current.Id)
                {
                    if (active.UserId != current.UserId) { Draft.Clear(); Notify(""); }
                    active = current;
                    UpdateQuestionTarget();
                }
            }
        peers.AddRange(byId.Values);
        ApplySearch();
    }

    private void ReceivePreviews(IReadOnlyDictionary<string, ChatMessage> latest)
    {
        if (direct || !mounted || listSource == null || owner != CurrentOwner()) return;
        previewsAt = Environment.TickCount64;
        bool raised = false;
        for (int i = 0; i < peers.Count; i++)
        {
            if (!latest.TryGetValue(peers[i].UserId, out var row) || row.Time < peers[i].Updated) continue;
            if (row.Time > peers[i].Updated || row.Preview != peers[i].Preview)
            {
                raised |= SocialUnread.Badge(peers[i].Id,false)>0;
                peers[i] = peers[i] with { Preview = row.Preview, Updated = row.Time };
                if (active?.Id == peers[i].Id) active = peers[i];
                var entry = displayed.FirstOrDefault(e=>e.Peer.Id==peers[i].Id);
                if (entry!=null)
                    entry.Update(peers[i] with { Unread=Sample ? peers[i].Unread : SocialUnread.Badge(peers[i].Id,false) });
            }
        }
        if ((sortOnPreview || raised) && peers.Count > 0 && latest.Count > 0) SortRooms();
        if (!searchDelay.IsEnabled) searchDelay.Start();
        if (active!=null && latest.ContainsKey(active.Id)) CatchUpVisibleRoom();
    }

    private void SortRooms()
    {
        sortOnPreview = false;
        var ordered = peers.OrderByDescending(p => liveMembers.Contains(p.UserId))
            .ThenByDescending(p => SocialUnread.Badge(p.Id,false)>0)
            .ThenByDescending(p => Math.Max(p.Updated,SocialUnread.Latest(p.Id))).ToArray();
        peers.Clear();
        peers.AddRange(ordered);
    }

    private void ApplySearch()
    {
        searchDelay.Stop();
        string query = Search.Text?.Trim() ?? "";
        var results = pins.Filter(peers, query, peer => direct || Sample || MemberFlags.IsFollowed(peer.UserId)
            || peer.Id == requestedUser || peer.Id == active?.Id, byTime: direct)
            .Where(peer => direct || Sample || !MemberFlags.IsBlocked(peer.UserId)).ToList();
        CountLabel.Text = results.Count > 0 ? results.Count.ToString() : "";
        if (results.Count != 0 || query.Length != 0) ListLoading.IsVisible = false;
        EmptyList.IsVisible = results.Count == 0 && !ListLoading.IsVisible;
        EmptyList.Text = query.Length > 0 ? Ui.L("未找到匹配项") : direct ? Ui.L("暂时没有会话") : Ui.L("还没有关注的成员\n可在上方搜索成员");
        binding = true;
        try
        {
            SyncRows(results);
            if (!direct && results.Count > 0)
            {
                ApplyRoomIcons();
                Entrance.Once(People);
            }
            if ((People.SelectedItem as RoomEntry)?.Peer.Id != active?.Id)
                People.SelectedIndex = results.FindIndex(x => x.Id == active?.Id);
        }
        finally { binding = false; }
    }

    private void SearchChanged(object? sender, TextChangedEventArgs e)
    {
        ClearQuery.IsVisible = !string.IsNullOrEmpty(Search.Text);
        if (!mounted || peers.Count == 0) return;
        sortOnPreview = false;
        if (peers.Count < 100 || string.IsNullOrWhiteSpace(Search.Text)) ApplySearch();
        else { searchDelay.Stop(); searchDelay.Start(); }
    }

    private void ClearSearch(object? sender, RoutedEventArgs e) => Search.Clear();
    private void LoginClicked(object? sender, RoutedEventArgs e) { if (!StartupProbe.Active) AppState.SignIn(); }
    private void RefreshList(object? sender, RoutedEventArgs e)
    {
        if (direct || peers.Count == 0 || owner != CurrentOwner()) { Reload(); return; }
        Cancel(ref listSource);
        listSource = new();
        ListNote.IsVisible = false;
        sortOnPreview = true;
        if (Sample) { SortRooms(); ApplySearch(); return; }
        RefreshLive(force:true);
        _ = LoadListAsync(listSource.Token, background: true);
    }

    private void MarkRead(object? sender, RoutedEventArgs e)
    {
        if (Sample)
        {
            for (int i = 0; i < peers.Count; i++) peers[i] = peers[i] with { Unread = 0 };
        }
        else SocialUnread.Clear(peers, direct);
        ApplySearch();
    }

    private void CountsChanged(int rooms,int inbox)
    {
        if (!mounted || !SameSession || Sample || peers.Count==0) return;
        if (!direct) UpdateChannelUnread();
        if (!searchDelay.IsEnabled) searchDelay.Start();
    }

    internal static bool CanMarkRead(bool foreground,bool atEnd,bool following,bool hasRows) =>
        foreground && atEnd && following && hasRows;

    private void ReadActive()
    {
        if (Sample || active==null || !SameSession || cachedMain!=null || scrollQueued || restoringViewport || reading ||
            !CanMarkRead(ActiveWindow,nearBottom,FollowingLive,messages.Count>0) ||
            MessageScroll() is not { } scroll || !TailVisible(scroll)) return;
        if (direct)
        {
            if (SocialUnread.Badge(active.Id,true)>0 && messages[^1].Message.Time>=active.Updated)
                SocialUnread.ReadDirect(active);
            return;
        }
        if (CurrentChannel is not { } channel) return;
        if (captureOnReturn)
        {
            CaptureUnread(SocialUnread.ChannelMark(channel.Id));
            UpdateUnreadJump();
        }
        if (messages.LastOrDefault(m=>m.Message.SenderId==active.UserId ||
            active.Official && m.Message.SenderId!=owner && m.Message.SenderId!="121569667" ||
            Scope.SelectedIndex==(int)MessageScope.Member && m.Message.SenderId!=owner && m.Message.SenderId!="121569667") is { } seen)
            SocialUnread.Observe(active.Id,channel,channel.Id==room?.Id,seen.Message,seen:true);
        else if (Scope.SelectedIndex==(int)MessageScope.All)
            SocialUnread.SeenBeforePage(active.Id,channel,messages[0].Message.Time);
    }

    private void CatchUpVisibleRoom()
    {
        if (Sample || !ActiveWindow || !SameSession || active==null || threadSource==null ||
            !nearBottom || !FollowingLive || reading) return;
        ReadActive();
        if (AppState.Settings.AutoRefresh && (direct || CurrentChannel is { } c && SocialUnread.ChannelBadge(c.Id)>0))
            _ = ReadAsync(0,threadSource.Token,refresh:true);
    }

    private async void LoadMorePeers(object? sender, RoutedEventArgs e)
    {
        if (listSource != null && morePeers > 0 && MorePeers.IsEnabled) await LoadListAsync(listSource.Token);
    }

    private void ChoosePeer(object? sender, SelectionChangedEventArgs e)
    {
        if (binding || !mounted || People.SelectedItem is not RoomEntry entry) return;
        if (entry.Peer.Id == active?.Id) return;
        sortOnPreview = false;
        ShowPeer(entry.Peer);
    }
}
