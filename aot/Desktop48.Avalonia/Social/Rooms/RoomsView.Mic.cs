using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Media;
using FluentIcons.Common;

namespace Desktop48.Social;

public partial class RoomsView
{
    private sealed record MicStatus(RoomChannel? Channel,bool Active,long Checked);
    // Cache state only, never the signed stream URL. Sidebar status refers to the main channel.
    private readonly Dictionary<string,MicStatus> micRows=[];
    private MicStatus? micCurrent;
    private DispatcherTimer? micTimer;
    private CancellationTokenSource? micProbe,micSidebar;
    private bool ListeningHere => MicListener.Running && MicListener.Matches(active?.UserId,CurrentChannel);
    private bool hasAudio => ListeningHere && MicListener.Audible;
    private volatile int micVolume;
    private void ConfigureMicVolume()
    {
        micVolume=PlayerSettings.Current.MicVolume;
        MicVolume.Value=micVolume;
        MicVolumeLabel.Text=$"{micVolume}%";
        MicVolume.ValueChanged+=(_,_) =>
        {
            int level=Math.Clamp((int)Math.Round(MicVolume.Value),0,100);
            if (level==micVolume) return;
            micVolume=level;
            MicListener.Volume=level;
            MicVolumeLabel.Text=$"{level}%";
            PlayerSettings.Current=PlayerSettings.Current with { MicVolume=level };
            PlayerSettings.SaveSoon();
        };
    }

    private IDisposable? micNoteTimer;
    private long nextMicProbe,nextMicRow,micHold;
    private int micSignal;
    private bool forceMic;

    private void SetBroadcastBadges(RoomEntry row)
    {
        row.SetLive(liveMembers.Contains(row.Peer.UserId));
        row.SetMic(OnMic(row.Peer.UserId));
    }

    private bool OnMic(string id) => Sample ? !direct && id is "1001" or "1004" :
        MicListener.Running && MicListener.Current?.Member==id || active?.UserId==id && micCurrent?.Active==true ||
        micRows.TryGetValue(id,out var state) && state.Active && Environment.TickCount64-state.Checked<100_000;

    private void UpdateMicBadge(string member)
    {
        foreach (var entry in displayed)
            if (entry.Peer.UserId==member) entry.SetMic(OnMic(member));
    }

    private void SetMicPage(bool enabled)
    {
        if (direct) return;
        if (!enabled)
        {
            MicListener.Changed-=ListenerChanged;
            MicListener.Interrupted-=ListenerInterrupted;
            micTimer?.Stop();
            ResetMicSession();
            return;
        }
        MicListener.Changed+=ListenerChanged;
        MicListener.Interrupted+=ListenerInterrupted;
        ListenerChanged();
        if (StartupProbe.Active) return;
        if (micTimer==null)
        {
            micTimer=new DispatcherTimer { Interval=TimeSpan.FromSeconds(1) };
            micTimer.Tick+=(_,_)=>MicTick();
        }
        micTimer.Start();
    }

    private void ResetMicSession()
    {
        ResetMicHeader();
        Cancel(ref micSidebar);
        micRows.Clear();
        nextMicRow=micHold=0;
    }

    private void ResetMicHeader()
    {
        ClearMicNote();
        Cancel(ref micProbe);
        micCurrent=null;
        nextMicProbe=0;
        if (active!=null && !direct) UpdateMicBadge(active.UserId);
        UpdateMicHeader();
    }

    private void SelectMicChannel(RoomChannel channel)
    {
        if (direct || active==null || SameChannel(micCurrent?.Channel,channel)) return;
        ResetMicHeader();
        bool main=SameChannel(room,channel);
        bool known=main && OnMic(active.UserId);
        micCurrent=new(channel,known,0);
        nextMicProbe=Environment.TickCount64+280;
        UpdateMicHeader();
    }

    private void RequestMicRefresh()
    {
        micSignal++;
        forceMic=true;
        nextMicProbe=Environment.TickCount64+300;
    }

    private void MicTick()
    {
        if (!mounted || !SameSession || Account.Token.Length==0 || !ActiveWindow) return;
        long now=Environment.TickCount64;
        if (now<micHold) return;
        if (active is { Official:false } && CurrentChannel is { } channel && cachedMain==null)
        {
            SelectMicChannel(channel);
            if (micProbe==null && now>=nextMicProbe && (!ListeningHere || forceMic && hasAudio) &&
                (micCurrent?.Checked is null or 0 || AppState.Settings.AutoRefresh || forceMic))
                _=ProbeMicAsync(active.UserId,channel,false);
        }
        // Limit background work to one realized, visible member at a time. Scrolling does
        // not start requests for every item in the directory or re-sort any rows.
        if (!ActiveWindow || micSidebar!=null || now<nextMicRow) return;
        nextMicRow=now+2000;
        foreach (var item in People.GetRealizedContainers())
        {
            if (item.DataContext is not RoomEntry row || row.Peer.Official || item.TranslatePoint(default,People) is not { } pos ||
                pos.Y+item.Bounds.Height<=0 || pos.Y>=People.Bounds.Height) continue;
            string id=row.Peer.UserId;
            row.SetMic(OnMic(id));
            if (id==active?.UserId || MicListener.Running && MicListener.Current?.Member==id) continue;
            var saved=micRows.GetValueOrDefault(id);
            if (saved!=null && (!AppState.Settings.AutoRefresh || now-saved.Checked<60_000)) continue;
            _=ProbeMicAsync(id,SocialUnread.KnownMain(id) ?? saved?.Channel,true);
            break;
        }
    }

    private async Task ProbeMicAsync(string id,RoomChannel? channel,bool sidebar)
    {
        var request=new CancellationTokenSource();
        if (sidebar) micSidebar=request;
        else { micProbe=request; forceMic=false; }
        var ct=request.Token;
        int signal=micSignal;
        try
        {
            channel ??= await RoomService.ResolveRoomAsync(id,ct);
            if (ct.IsCancellationRequested || !SameSession || (sidebar && active?.UserId==id)) return;
            bool online=channel!=null && await RoomMic.QueryAsync(channel,id,ct)!=null;
            if (ct.IsCancellationRequested || !SameSession || !mounted) return;
            if (channel != null && (sidebar || (signal == micSignal && SameChannel(room,channel))))
                FollowAlerts.RoomSample(id, channel, online);
            var result=new MicStatus(channel,online,Environment.TickCount64);
            if (sidebar)
            {
                if (active?.UserId!=id) micRows[id]=result;
            }
            else if (signal==micSignal && channel!=null && SameChannel(CurrentChannel,channel) && active?.UserId==id)
            {
                SetMicResult(id,result);
                nextMicProbe=result.Checked+(online ? 15_000 : 30_000);
            }
            UpdateMicBadge(id);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (ct.IsCancellationRequested) return;
            long now=Environment.TickCount64;
            if (ex is PocketException { Status:429 or 401003 or 401004 or 401005 }) micHold=now+60_000;
            if (sidebar)
            {
                if (active?.UserId!=id) micRows[id]=new(channel,false,now);
                UpdateMicBadge(id);
            }
            else nextMicProbe=now+20_000;
        }
        finally
        {
            if (micSidebar==request) micSidebar=null;
            if (micProbe==request) micProbe=null;
            request.Dispose();
        }
    }

    private void SetMicResult(string member,MicStatus result)
    {
        micCurrent=result;
        if (result.Channel!=null && SameChannel(room,result.Channel)) micRows[member]=result;
        if (!result.Active && MicListener.Matches(member,result.Channel)) MicListener.End();
        UpdateMicBadge(member);
        UpdateMicHeader();
    }

    private void ClearMicNote()
    {
        micNoteTimer?.Dispose();
        micNoteTimer=null;
        MicNote.IsVisible=false;
    }

    private void ShowMicNote(string text)
    {
        ClearMicNote();
        MicNote.Text=text;
        MicNote.IsVisible=true;
        micNoteTimer=DispatcherTimer.RunOnce(ClearMicNote,TimeSpan.FromSeconds(4));
    }

    private void UpdateMicHeader()
    {
        ListenMic.IsVisible=!direct && active!=null && (ListeningHere || micCurrent?.Active==true);
        MicVolumePanel.IsVisible=ListenMic.IsVisible;
        if (!ListenMic.IsVisible) return;
        bool running=ListeningHere;
        MicGlyph.Icon=running ? Icon.Stop : Icon.Headphones;
        MicLabel.Text=Ui.L(!running ? "上麦中" : hasAudio ? "正在收听" : "连接中");
        MicAction.IsVisible=!running && Heading.Bounds.Width>=650;
        ListenMic.Classes.Set("listening",running);
        Caption.Describe(ListenMic,$"{MicLabel.Text} · {Ui.L(!running ? "点击收听" : hasAudio ? "停止收听" : "取消收听")}");
    }

    private void ToggleMic(object? sender,RoutedEventArgs e)
    {
        if (direct || !mounted || !SameSession || active==null || CurrentChannel is not { } channel) return;
        if (ListeningHere) { MicListener.Stop(false); return; }
        if (StartupProbe.Active || !SameChannel(micCurrent?.Channel,channel) || micCurrent?.Active!=true) return;
        _=PlayMicAsync(channel,active.UserId,RoomMic.QueryAsync);
    }

    private Task PlayMicAsync(RoomChannel channel,string member,Func<RoomChannel,string,CancellationToken,Task<Uri?>> query)
    {
        ClearMicNote();
        Cancel(ref micProbe);
        return MicListener.StartAsync(new(channel,member,active?.Name ?? ""),query);
    }

    private void ListenerChanged()
    {
        if (ListeningHere)
        {
            Cancel(ref micProbe);
            ClearMicNote();
            micCurrent=new(CurrentChannel,true,Environment.TickCount64);
            UpdateMicBadge(active!.UserId);
        }
        UpdateMicHeader();
    }

    private void ListenerInterrupted(MicListener.Target target,bool ended)
    {
        if (ended && SameChannel(micRows.GetValueOrDefault(target.Member)?.Channel,target.Channel))
        {
            micRows.Remove(target.Member);
            UpdateMicBadge(target.Member);
        }
        if (active?.UserId!=target.Member || !SameChannel(CurrentChannel,target.Channel)) return;
        if (ended)
        {
            micCurrent=new(target.Channel,false,Environment.TickCount64);
            UpdateMicBadge(target.Member);
            UpdateMicHeader();
        }
        ShowMicNote(Ui.L(ended ? "上麦已结束" : "收听失败，请重试"));
    }
}
