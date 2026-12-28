using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Desktop48.Social;

public partial class RoomsView
{
    private Window? pageWindow;
    private DispatcherTimer? liveTimer;
    private CancellationTokenSource? liveRequest;
    private HashSet<string> liveMembers = [];
    private readonly HashSet<RoomLiveIndicator> indicators = [];
    // A visible room list can sit beside a focused player. Focus still gates reads and network work.
    internal bool CanAnimateLive => !StartupProbe.Active && mounted && IsEffectivelyVisible && !PhotoPanel.IsVisible &&
        pageWindow is { IsVisible:true, WindowState:not WindowState.Minimized };

    private void UpdateLiveHeader()
    {
        WatchRoomLive.IsVisible = !direct && active != null && liveMembers.Contains(active.UserId);
        UpdateMicHeader();
    }

    private async void WatchCurrentRoom(object? sender, RoutedEventArgs e)
    {
        if (StartupProbe.Active || direct || !mounted || !SameSession || active == null ||
            threadSource == null || !WatchRoomLive.IsEnabled) return;
        string member = active.UserId;
        var token = threadSource.Token;
        try
        {
            // Auto-refresh may be off, so revalidate an expired list on demand.
            if (RoomLiveState.Fresh() == null)
            {
                WatchRoomLive.IsEnabled = false;
                await new FeedQuery(false, false).ReadAsync("0", token);
            }
            if (token.IsCancellationRequested || !mounted || !SameSession || active?.UserId != member) return;
            if (RoomLiveState.Fresh() is { } hosts) ApplyLiveMembers(hosts);
            if (RoomLiveState.FindByHost(member) is { } item) OpenRoomBroadcast(item);
            else AppState.Notify(Ui.L("本场直播已结束。"));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested && mounted && SameSession)
                AppState.Notify(Ui.L("播放失败，请检查网络或刷新播放地址。"));
        }
        finally { WatchRoomLive.IsEnabled = true; }
    }

    private void ApplyLiveMembers(HashSet<string> hosts)
    {
        if (liveMembers.SetEquals(hosts)) return;
        liveMembers = hosts;
        UpdateLiveHeader();
        if (peers.Count == 0) return;
        SortRooms();
        ApplySearch();
    }

    internal void RegisterIndicator(RoomLiveIndicator mark,bool add)
    {
        if (add) indicators.Add(mark);
        else indicators.Remove(mark);
    }

    private void SetLivePage(bool enabled)
    {
        if (enabled)
        {
            pageWindow = TopLevel.GetTopLevel(this) as Window;
            if (pageWindow != null)
            {
                pageWindow.Activated += VisibilityChanged;
                pageWindow.Deactivated += VisibilityChanged;
                pageWindow.PropertyChanged += WindowChanged;
            }
            if (!direct && Sample) liveMembers = ["1001","1002"];
        }
        else if (pageWindow!=null)
        {
            pageWindow.Activated -= VisibilityChanged;
            pageWindow.Deactivated -= VisibilityChanged;
            pageWindow.PropertyChanged -= WindowChanged;
            pageWindow=null;
        }
        VisibilityChanged(null,EventArgs.Empty);
    }

    private void WindowChanged(object? sender,AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property==Window.WindowStateProperty || e.Property==IsVisibleProperty)
            VisibilityChanged(sender,EventArgs.Empty);
    }

    private void VisibilityChanged(object? sender,EventArgs e)
    {
        foreach (var indicator in indicators) indicator.Sync();
        if (mounted && !direct && !StartupProbe.Active)
            Dispatcher.UIThread.Post(() =>
            {
                if (!mounted) return;
                foreach (var indicator in indicators) indicator.Sync();
            }, DispatcherPriority.Loaded);
        if (!ActiveWindow || StartupProbe.Active)
        {
            if (nearBottom) captureOnReturn=true;
            liveTimer?.Stop();
            Cancel(ref liveRequest);
            return;
        }
        if (sender!=null) CatchUpVisibleRoom();
        if (direct) return;
        if (liveTimer==null)
        {
            liveTimer = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(RoomLiveState.Lifetime) };
            liveTimer.Tick += (_,_) =>
            {
                if (ActiveWindow && AppState.Settings.AutoRefresh) RefreshLive();
            };
        }
        liveTimer.Start();
        RefreshLive();
    }

    private async void RefreshLive(bool force=false)
    {
        if (direct || StartupProbe.Active || !ActiveWindow || liveRequest!=null) return;
        var source = liveRequest = new CancellationTokenSource();
        var ct = source.Token;
        try
        {
            var hosts = force ? null : RoomLiveState.Fresh();
            if (hosts==null)
            {
                var page = await new FeedQuery(false,false).ReadAsync("0",ct);
                ct.ThrowIfCancellationRequested();
                hosts = RoomLiveState.Hosts(page.Items);
            }
            if (!ct.IsCancellationRequested && ActiveWindow) ApplyLiveMembers(hosts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally
        {
            if (liveRequest==source) { liveRequest=null; source.Dispose(); }
        }
    }
}
