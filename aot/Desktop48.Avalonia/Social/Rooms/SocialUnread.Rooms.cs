using Desktop48.Members;

namespace Desktop48.Social;

public static partial class SocialUnread
{
    private static RoomReadState state = new();
    private static readonly Dictionary<string,RoomChannel> primary = [];
    private static readonly HashSet<string> unavailable = [];
    private static readonly Dictionary<string,long> resolvedAt = [];
    private static readonly Dictionary<string,(int Key,long Checked)> probes = [];
    private static readonly Dictionary<string,ChatMessage> latest = [];
    private static Task writes = Task.CompletedTask, restore = Task.CompletedTask;
    private static Task? refresh;
    private static string account = "";
    private static long updatedAt;
    private static bool boot;
    private static long retryAt;
    private static readonly object writeLock = new();
    private static readonly Dictionary<string,RoomMark[]> pendingWrites = [];
    private static bool saving;
    private static bool Watched(string id) => MemberFlags.IsFollowed(id) && !MemberFlags.IsBlocked(id);

    private static void ResetRoomState()
    {
        retryAt = 0;
        state = new();
        account = "";
        primary.Clear();
        unavailable.Clear();
        resolvedAt.Clear();
        probes.Clear();
        latest.Clear();
        updatedAt = 0;
        boot = true;
        refresh = null;
        restore = Task.CompletedTask;
    }

    private static async Task RestoreAsync(string owner, CancellationToken ct)
    {
        var pending = writes;
        var saved = await Task.Run(async () =>
        {
            await pending.ConfigureAwait(false);
            return RoomReadState.Open(owner);
        });
        if (ct.IsCancellationRequested || owner!=Account.UserId) return;
        account = owner;
        state = saved;
        foreach (var row in state.Entries.Where(m=>m.Main))
            primary[row.Member] = new RoomChannel(row.Server,row.Channel,"主房间");
        UpdateRoomCounts(save:false);
    }

    private static void UpdateRoomCounts(bool save=true)
    {
        var before = UnreadRooms();
        var previousCounts = counts;
        RoomTimes.Clear();
        RoomBadges.Clear();
        traySnapshot = null;
        foreach (var row in state.Entries)
        {
            if (MemberFlags.IsBlocked(row.Member)) continue;
            if (row.Count>0) RoomBadges[row.Member] = RoomBadges.GetValueOrDefault(row.Member)+row.Count;
            RoomTimes[row.Member] = Math.Max(RoomTimes.GetValueOrDefault(row.Member),row.Latest);
        }
        if (save && account.Length>0) QueueWrite(account,state.Entries.ToArray());
        Publish();
        if (previousCounts==counts && !before.SequenceEqual(UnreadRooms())) Changed?.Invoke(counts.Rooms,counts.Messages);
    }

    // At most one pending snapshot per account. The worker never waits on the UI
    // thread, including when the app is closing and Stop waits for the final flush.
    private static void QueueWrite(string name,RoomMark[] snapshot)
    {
        lock (writeLock)
        {
            pendingWrites[name]=snapshot;
            if (saving) return;
            saving=true;
            writes=Task.Run(async () =>
            {
                await Task.Delay(80).ConfigureAwait(false);
                while (true)
                {
                    KeyValuePair<string,RoomMark[]> next;
                    lock (writeLock)
                    {
                        if (pendingWrites.Count==0) { saving=false; return; }
                        next=pendingWrites.First();
                        pendingWrites.Remove(next.Key);
                    }
                    RoomReadState.Save(next.Key,next.Value);
                }
            });
        }
    }

    private static async Task MonitorRoomsAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (AppState.Settings.AutoRefresh)
                {
                    try { await RefreshRoomsAsync(ct); }
                    catch (PocketException ex) when (ex.Status is 401003 or 401004 or 401005) { return; }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { }
                }
                await Task.Delay(TimeSpan.FromMinutes(1),ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    // Share one refresh between the room page, the startup round and the tray.
    // Leaving a view cancels only its wait; an account change cancels all the work.
    internal static async Task RefreshRoomsAsync(CancellationToken ct, bool force=false)
    {
        if (run==null || StartupProbe.Active) return;
        await restore.WaitAsync(ct);
        if (run==null || account!=Account.UserId || Environment.TickCount64<retryAt) return;
        if (refresh is not { IsCompleted:false } &&
            (force || updatedAt==0 || Environment.TickCount64-updatedAt>15_000))
            refresh = RefreshCoreAsync(run.Token,force);
        try { if (refresh!=null) await refresh.WaitAsync(ct); }
        catch (PocketException ex) when (ex.Status==429)
        {
            if (!ct.IsCancellationRequested) retryAt=Environment.TickCount64+180_000;
            return;
        }
        ct.ThrowIfCancellationRequested();
        if (latest.Count>0) Previews?.Invoke(latest);
    }

    private static async Task RefreshCoreAsync(CancellationToken ct,bool force)
    {
        await MemberFlags.RefreshAsync(ct);
        var directory = await MemberDirectory.RoomsAsync(ct);
        ct.ThrowIfCancellationRequested();
        var previous = UnreadRooms();
        RoomNames.Clear();
        traySnapshot = null;
        foreach (var m in directory)
            if (Watched(m.UserId)) RoomNames[m.UserId]=m.Name;
        var watched = RoomNames.Keys.ToHashSet();
        var official=directory.Where(m=>m.Official).Select(m=>m.UserId).ToHashSet();
        unavailable.IntersectWith(watched);
        if (MemberFlags.PocketReady && state.Prune(watched)) UpdateRoomCounts();
        if (!previous.SequenceEqual(UnreadRooms())) Changed?.Invoke(counts.Rooms,counts.Messages);
        foreach (var id in primary.Keys.Except(watched).ToArray()) { primary.Remove(id); latest.Remove(id); resolvedAt.Remove(id); }
        if (watched.Count==0) return;

        int limit = boot ? 60 : 12, concurrency = boot ? 6 : 3;
        long at = Environment.TickCount64;
        // Revalidate restored routes. A moved room may leave a perfectly readable
        // old channel behind. A failed lookup must not starve the rest of the list.
        var targets = watched.Where(id=>force || !resolvedAt.TryGetValue(id,out long last) || at-last>=1_800_000)
            .OrderBy(id=>resolvedAt.GetValueOrDefault(id)).ThenByDescending(id=>RoomBadges.ContainsKey(id))
            .Take(limit).ToArray();
        foreach (var batch in targets.Chunk(4))
        {
            await Task.WhenAll(batch.Select(async id =>
            {
                try
                {
                    var previousMain = primary.GetValueOrDefault(id);
                    resolvedAt[id]=Environment.TickCount64;
                    var main = await RoomService.ResolveRoomAsync(id,ct);
                    ct.ThrowIfCancellationRequested();
                    if (!ReferenceEquals(previousMain,primary.GetValueOrDefault(id))) return;
                    // Keep persisted read marks and the old mapping intact. A later
                    // successful jump, including a manual visit, enables probes again.
                    if (main==null) unavailable.Add(id);
                    else RememberMain(id,main);
                }
                catch (Exception ex) when (RoomService.Recoverable(ex)) { }
            }));
            ct.ThrowIfCancellationRequested();
        }

        var channels = ProbeChannels(primary,state.Entries,watched,unavailable);
        var (keys,failed) = await RoomService.PreviewKeysAsync(channels.Select(x=>x.Channel).ToArray(),ct);
        ct.ThrowIfCancellationRequested();
        long now = Environment.TickCount64;
        // Recheck unchanged previews periodically: posting identical text twice
        // can produce identical four-field preview payloads.
        // When a batch fails, the normal channels sharing it still get their
        // own check in the next polling interval, within the same request cap.
        var pending = channels.Where(x=>force || !probes.TryGetValue(x.Channel.Id,out var old) ||
                keys.TryGetValue(x.Channel.Id,out int key) && old.Key!=key ||
                now-old.Checked >= (failed.Contains(x.Channel.ServerId) ? 60_000 : 300_000))
            .OrderBy(x=>probes.GetValueOrDefault(x.Channel.Id).Checked)
            .ThenByDescending(x=>RoomTimes.GetValueOrDefault(x.Member)).Take(limit).ToArray();
        boot=false;
        foreach (var group in pending.Chunk(concurrency))
        {
            bool dirty = false;
            var batch = new Dictionary<string,ChatMessage>();
            await Task.WhenAll(group.Select(async x =>
            {
                var channel = x.Channel;
                var initial = state.Get(channel.Id);
                try
                {
                    var peer = new Peer(x.Member,x.Member,"","","");
                    var page = await RoomService.ReadAsync(peer,channel,official.Contains(x.Member) ? MessageScope.All : MessageScope.Member,0,ct);
                    ct.ThrowIfCancellationRequested();
                    if (!Watched(x.Member) || !ReferenceEquals(initial,state.Get(channel.Id)) ||
                        x.Main && primary.GetValueOrDefault(x.Member)!=channel) return;
                    var rows = page.Rows.Where(m=>m.Time>0 && m.SenderId!="121569667" && m.SenderId!=account).ToArray();
                    dirty |= state.Probe(x.Member,channel,x.Main,rows,initial);
                    probes[channel.Id] = (keys.GetValueOrDefault(channel.Id),Environment.TickCount64);
                    if (rows.LastOrDefault() is { } row &&
                        (latest.GetValueOrDefault(x.Member)?.Time ?? 0)<=row.Time)
                        latest[x.Member] = batch[x.Member] = Preview(row);
                }
                catch (Exception ex) when (RoomService.Recoverable(ex))
                {
                    if (!ct.IsCancellationRequested)
                        probes[channel.Id] = (keys.GetValueOrDefault(channel.Id),Environment.TickCount64-240_000);
                }
            }));
            ct.ThrowIfCancellationRequested();
            if (dirty) UpdateRoomCounts();
            if (batch.Count>0) Previews?.Invoke(batch);
        }
        updatedAt = Environment.TickCount64;
    }

    internal static (string Member,RoomChannel Channel,bool Main)[] ProbeChannels(
        IReadOnlyDictionary<string,RoomChannel> routes,IEnumerable<RoomMark> saved,
        IReadOnlySet<string> watched,IReadOnlySet<string> suspended) =>
        routes.Select(pair=>(Member:pair.Key,Channel:pair.Value,Main:true))
            .Concat(saved.Where(m=>!m.Main)
                .Select(m=>(m.Member,Channel:new RoomChannel(m.Server,m.Channel,""),Main:false)))
            .Where(x=>watched.Contains(x.Member) && !suspended.Contains(x.Member))
            .DistinctBy(x=>x.Channel.Id).ToArray();

    internal static RoomChannel? KnownMain(string member) =>
        account.Length>0 && account==Account.UserId && !unavailable.Contains(member)
            ? primary.GetValueOrDefault(member) : null;

    internal static void RememberMain(string id, RoomChannel main)
    {
        if (account.Length==0 || account!=Account.UserId || !Watched(id)) return;
        if (unavailable.Remove(id)) probes.Remove(main.Id);
        resolvedAt[id]=Environment.TickCount64;
        if (primary.TryGetValue(id,out var old))
        {
            if (old.Id==main.Id && old.ServerId==main.ServerId) { primary[id]=main; return; }
            latest.Remove(id);
        }
        primary[id]=main;
        if (state.Reconcile(id,main)) UpdateRoomCounts();
    }

    internal static long Latest(string id) => RoomTimes.GetValueOrDefault(id);
    internal static bool CanRestoreMain(string member,RoomChannel main)
    {
        // A newer message does not invalidate a room. A server move, channel
        // replacement or explicit closure does, before rendering the snapshot.
        if (unavailable.Contains(member) || primary.TryGetValue(member,out var known) &&
            (known.Id!=main.Id || known.ServerId!=main.ServerId)) return false;
        return state.Get(main.Id) is not { } mark ||
            mark.Main && mark.Member==member && mark.Server==main.ServerId;
    }
    internal static int ChannelBadge(string id) => state.Badge(id);
    internal static RoomMark? ChannelMark(string id) => state.Get(id);

    internal static void SeenBeforePage(string member,RoomChannel channel,long earliest)
    {
        if (account.Length>0 && account==Account.UserId && Watched(member) &&
            state.SeenBeforePage(member,channel,earliest)) UpdateRoomCounts();
    }

    // Keep only one short display line per watched member. Do not retain a decoded
    // page, the user's quoted text, voice attachments or signed media addresses.
    private static ChatMessage Preview(ChatMessage row)
    {
        string text=row.Preview;
        if (text.Length>180) text=text[..(char.IsHighSurrogate(text[179]) ? 179 : 180)]+"…";
        return new("",row.Time,"",row.SenderId,"",text,"","","","");
    }

    internal static void Observe(string id, RoomChannel channel, bool main, ChatMessage row, bool seen)
    {
        if (account.Length==0 || account!=Account.UserId || !Watched(id) || row.SenderId=="121569667" ||
            row.SenderId==account || !seen && row.SenderId!=id) return;
        if (main && primary.GetValueOrDefault(id)?.Id!=channel.Id) RememberMain(id,channel);
        if ((latest.GetValueOrDefault(id)?.Time ?? 0)<row.Time) latest[id]=Preview(row);
        if (seen ? state.Seen(id,channel,main,row) : state.Push(id,channel,main,row)) UpdateRoomCounts();
    }
}
