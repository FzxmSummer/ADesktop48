using Avalonia.Controls;
using Avalonia.Threading;
using Desktop48.Media;
using Desktop48.Members;
using Desktop48.Social;

namespace Desktop48;

internal sealed record FollowNotice(string Id, string Name, string Avatar, Broadcast? Live = null,
    RoomChannel? Channel = null, bool Demo = false)
{
    internal long Created { get; } = Environment.TickCount64;
}

// Keep only the current account's observations. A missing network response is never an "off".
internal sealed class FollowState
{
    private readonly Dictionary<string,long> seen = [];
    private readonly Dictionary<string,(bool On,long At,long LastAlert)> microphones = [];
    private bool initial = true;

    internal IEnumerable<Broadcast> NewSessions(Broadcast[] rows, long now)
    {
        foreach (var key in seen.Where(x=>now-x.Value > 86_400_000).Select(x=>x.Key).ToArray()) seen.Remove(key);
        var baseline = initial;
        initial = false;
        foreach (var item in rows)
        {
            if (!item.Personal || !item.IsLive || item.Scheduled || item.Id is "" or "0") continue;
            bool known = seen.ContainsKey(item.Id);
            seen[item.Id] = now;
            if (!baseline && !known) yield return item;
        }
    }

    internal bool RecentlyChecked(string id, long now) =>
        microphones.TryGetValue(id,out var state) && now - state.At < 45_000;
    internal bool Active(string id) => microphones.TryGetValue(id,out var state) && state.On;
    internal bool Microphone(string id, bool online, long now)
    {
        bool prior = microphones.TryGetValue(id,out var previous);
        bool announce = prior && online && !previous.On && (previous.LastAlert == 0 || now - previous.LastAlert > 90_000);
        microphones[id] = (online,now,announce ? now : previous.LastAlert);
        return announce;
    }
}

internal sealed class FollowAlerts : IDisposable
{
    private static MainWindow? host;
    private static FollowAlerts? service;
    private static FollowBubble? popup;
    private readonly FollowState state = new();
    private readonly CancellationTokenSource lifetime = new();
    private readonly Queue<FollowNotice> pending = new();
    private Dictionary<string,Member> directory = [];
    private string[] ids = [];
    private long revision = -1;
    private int cursor;
    private long nextRoster, nextList, nextMic;
    private Broadcast[]? previous;
    private long lastSound;
    private readonly Dictionary<string,long> retryAfter=[];

    internal static void Attach(MainWindow main)
    {
        host = main;
        Account.Changed += Restart;
        Reconfigure();
    }
    internal static void Detach()
    {
        Account.Changed -= Restart;
        host = null;
        Reconfigure();
    }
    private static void Restart()
    {
        if (Dispatcher.UIThread.CheckAccess()) Reconfigure();
        else Dispatcher.UIThread.Post(Reconfigure);
    }
    internal static void Reconfigure()
    {
        service?.Dispose();
        service = null;
        popup?.Close();
        var p = AppState.Settings;
        if (host == null || !p.FollowAlerts || !(p.AlertVideo || p.AlertRadio || p.AlertMic)) return;
        service = new FollowAlerts();
        _ = service.PollAsync(service.lifetime.Token);
    }
    public void Dispose()
    {
        lifetime.Cancel();
        lifetime.Dispose();
        pending.Clear();
    }

    private static bool Followed(string id) => id is not ("" or "0") && MemberFlags.IsFollowed(id) && !MemberFlags.IsBlocked(id);

    private async Task PollAsync(CancellationToken ct)
    {
        // All observations and UI updates run on the dispatcher. Network work awaits asynchronously.
        try
        {
            await Task.Delay(1500,ct);
            while (!ct.IsCancellationRequested)
            {
                var p = AppState.Settings;
                long now = Environment.TickCount64;
                if (now >= nextRoster && Account.Token.Length > 0)
                {
                    nextRoster = now + 120_000;
                    try
                    {
                        await MemberFlags.RefreshAsync(ct);
                        ct.ThrowIfCancellationRequested();
                        if (p.AlertMic)
                        {
                            var roster = await MemberDirectory.RoomsAsync(ct);
                            ct.ThrowIfCancellationRequested();
                            directory = roster.Where(m=>!m.Official).DistinctBy(m=>m.UserId).ToDictionary(m=>m.UserId);
                        }
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException) { Backoff(ex,now); }
                }
                ct.ThrowIfCancellationRequested();
                if (revision != MemberFlags.Revision)
                {
                    revision = MemberFlags.Revision;
                    ids = MemberFlags.LocalFollowIds.Union(MemberFlags.PocketFollowIds).Where(Followed).ToArray();
                    cursor = 0;
                    if (popup?.Notice is { Demo:false } active && !Followed(active.Id)) popup.Close();
                }
                if (ids.Length != 0 && (p.AlertVideo || p.AlertRadio))
                {
                    var rows = RoomLiveState.Recent(55_000);
                    if (rows == null && now >= nextList)
                    {
                        nextList = now + 60_000;
                        try
                        {
                            await new FeedQuery(false,false).ReadAsync("0",ct);
                            ct.ThrowIfCancellationRequested();
                            rows = RoomLiveState.Recent(55_000);
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException)
                        { if (ex is PocketException { Status:429 }) nextList = now + 180_000; }
                    }
                    ct.ThrowIfCancellationRequested();
                    if (rows != null && !ReferenceEquals(previous,rows))
                    {
                        previous = rows;
                        foreach (var item in state.NewSessions(rows, now))
                            if (Followed(item.HostId) && (item.Radio ? p.AlertRadio : p.AlertVideo))
                                Enqueue(new(item.HostId,item.Host,item.Avatar,item));
                    }
                }
                if (p.AlertMic && Account.Token.Length > 0 && now >= nextMic && directory.Count > 0)
                {
                    // Only one member per interval, reusing foreground observations and existing routes.
                    for (int i=0; i<ids.Length; i++)
                    {
                        var id = ids[cursor++ % ids.Length];
                        if (!directory.ContainsKey(id) || !Followed(id) || state.RecentlyChecked(id,now) ||
                            retryAfter.GetValueOrDefault(id)>now) continue;
                        // Missing, retired or inaccessible rooms should never create a tight retry loop.
                        retryAfter[id]=now+300_000;
                        nextMic = now + 4000;
                        try
                        {
                            var channel = SocialUnread.KnownMain(id) ?? await RoomService.ResolveRoomAsync(id,ct);
                            ct.ThrowIfCancellationRequested();
                            if (channel != null)
                            {
                                SocialUnread.RememberMain(id,channel);
                                var on = await RoomMic.QueryAsync(channel,id,ct) != null;
                                ct.ThrowIfCancellationRequested();
                                if (SocialUnread.KnownMain(id) is not { } current || current.Id==channel.Id)
                                    RoomSample(id,channel,on);
                            }
                        }
                        catch (Exception ex) when (ex is not OutOfMemoryException) { Backoff(ex,now); }
                        break;
                    }
                }
                await Task.Delay(ids.Length == 0 ? 12000 : 4000,ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    private void Backoff(Exception ex,long now)
    {
        if (ex is PocketException { Status:429 }) nextMic = nextRoster = now + 180_000;
        if (ex is PocketException { Status:401003 or 401004 or 401005 }) nextMic = nextRoster = long.MaxValue;
    }

    internal static void RoomSample(string id,RoomChannel channel,bool online)
    {
        if (service is not { } s || !AppState.Settings.AlertMic || !Followed(id)) return;
        s.retryAfter.Remove(id);
        if (s.state.Microphone(id,online,Environment.TickCount64) && s.directory.TryGetValue(id,out var m))
            s.Enqueue(new(id,m.Name,m.Avatar,Channel:channel));
        if (!online && popup?.Notice is { Live:null,Demo:false } n && n.Id==id) popup.Close();
    }

    private bool Eligible(FollowNotice notice) => Followed(notice.Id) &&
        (notice.Live is { } b ? RoomLiveState.FindById(b.Id)!=null && !MediaHub.Watching(b.RecordingKey) :
            state.Active(notice.Id) && !(MicListener.Running && MicListener.Current?.Member == notice.Id));

    private void Enqueue(FollowNotice notice)
    {
        if (!Eligible(notice) || FollowBubble.Quiet()) return;
        if (pending.Count >= 3) pending.Dequeue();
        pending.Enqueue(notice);
        Next();
    }

    private void Next()
    {
        if (service != this || popup != null || host == null) return;
        while (pending.TryDequeue(out var notice))
        {
            long now = Environment.TickCount64;
            if (!Eligible(notice) || now-notice.Created > 30_000 || FollowBubble.Quiet()) continue;
            bool sound = AppState.Settings.AlertSound && (lastSound==0 || now-lastSound>=15_000);
            if (sound) lastSound=now;
            Present(notice,sound);
            break;
        }
    }

    internal static void Preview()
    {
        if (host == null || StartupProbe.Active) return;
        popup?.Close();
        Present(FollowBubble.Sample(),AppState.Settings.AlertSound);
    }

    private static void Present(FollowNotice notice,bool sound)
    {
        if (host == null) return;
        var card = popup = new FollowBubble(host,notice,Open);
        card.Closed += (_,_) =>
        {
            if (popup == card) popup = null;
            Dispatcher.UIThread.Post(() => service?.Next());
        };
        try { card.Display(sound); }
        catch (InvalidOperationException) { if (popup==card) popup=null; card.Close(); }
    }

    private static async void Open(FollowNotice notice, bool room)
    {
        if (host == null || service is not { } s || notice.Demo || !s.Eligible(notice)) return;
        var ct = s.lifetime.Token;
        try
        {
            if (room)
            {
                host.RestoreWindow();
                host.OpenRoom(notice.Id);
            }
            else if (notice.Live is { } item)
            {
                var (url,_) = await FeedQuery.StreamAsync(item,ct);
                if (!ct.IsCancellationRequested && s.Eligible(notice))
                    LivePlayback.Play(item,url,LivePlayback.RefreshAddress(item,new(Account.Token)));
            }
            else if (notice.Channel is { } channel)
            {
                if (MicListener.Running)
                {
                    host.RestoreWindow();
                    host.OpenRoom(notice.Id);
                    return;
                }
                await MicListener.StartAsync(new(channel,notice.Id,notice.Name),RoomMic.QueryAsync);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested && host != null)
            {
                host.RestoreWindow();
                AppState.Notify(Ui.L("播放失败，请检查网络或刷新播放地址。"));
            }
        }
    }
}
