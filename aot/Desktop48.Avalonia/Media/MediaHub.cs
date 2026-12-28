using System.Collections.ObjectModel;
using System.IO;
using System.Net.Http;
using Avalonia.Controls;
using LibVLCSharp.Shared;
using VlcMedia = LibVLCSharp.Shared.Media;

namespace Desktop48.Media;

/// <summary>UI-thread entry points. No player, timer or native plugin is created at startup.</summary>
public static class MediaHub
{
    private static readonly object EngineGate = new();
    private static Task<LibVLC>? _engine;
    private static bool _playback;
    private static int _recorders;
    private static readonly Lazy<bool> Native = new(() => { Core.Initialize(); return true; });
    private static Task<LibVLC> CreateEngine() => Task.Run(() =>
    {
        _ = Native.Value;
        // The MMDevice module in VLC 3 shares session volume between windows.
        // Prefer per-buffer volume and retain the system endpoint as fallback.
        string[] options = ["--quiet", "--no-video-title-show", "--no-snapshot-preview", "--no-sub-autodetect-file"];
        var engine = new LibVLC(OperatingSystem.IsWindows() ? [..options, "--aout=directsound,mmdevice"] : options);
        try { engine.SetUserAgent("Desktop48", StreamSource.Agent); return engine; }
        catch { engine.Dispose(); throw; }
    });

    internal static Task<LibVLC> GetEngineAsync()
    {
        lock (EngineGate)
        {
            _playback = true;
            return _engine ??= CreateEngine();
        }
    }

    // A transfer-only session can release the native engine after its last
    // remux. Once requested by a video or voice player the shared engine
    // remains available for the lifetime of that session.
    internal static async Task<RecorderLease> AcquireRecorderAsync()
    {
        Task<LibVLC> pending;
        lock (EngineGate)
        {
            pending = _engine ??= CreateEngine();
            _recorders++;
        }
        try { return new RecorderLease(await pending.ConfigureAwait(false)); }
        catch { ReleaseRecorder(); throw; }
    }

    internal sealed class RecorderLease(LibVLC engine) : IDisposable
    {
        public LibVLC Engine { get; } = engine;
        private int _closed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0) ReleaseRecorder();
        }
    }

    private static void ReleaseRecorder()
    {
        Task<LibVLC>? finished;
        lock (EngineGate)
        {
            if (--_recorders != 0 || _playback) return;
            finished = _engine;
            _engine = null;
        }
        if (finished is { IsCompletedSuccessfully: true }) finished.Result.Dispose();
    }
    internal static readonly ObservableCollection<Transfer> Transfers = [];
    // Do not drain a cancelled download in the background. We have no use for the
    // remaining bytes and a paused task should free its connection immediately.
    internal static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        MaxResponseDrainSize = 0, PooledConnectionIdleTimeout = TimeSpan.FromSeconds(15),
        UseCookies = false
    }) { Timeout = TimeSpan.FromSeconds(30) };
    internal static bool EngineCreated { get { lock (EngineGate) return _engine != null; } }
    internal const int HistoryLimit = 100;
    internal static bool HasPendingTasks => Transfers.Any(x => x.Active || x.Paused);
    private static readonly List<PlayerWindow> Players = [];

    internal static Transfer? Recording(string? key,Uri? address=null) =>
        Transfers.FirstOrDefault(t=>t.Active && t.Source.Live &&
            (key!=null && key==t.Source.BroadcastKey || address!=null && address==t.Source.Address));

    internal static bool Fullscreen => Players.Any(p=>p.IsVisible && p.WindowState==WindowState.FullScreen);
    internal static bool Watching(string key) => Players.Any(p => p.Source.BroadcastKey == key);
    public static bool HasActiveTasks => Transfers.Any(x => x.Active);
    internal static event Action? ActivityChanged;

    // Called on the UI thread. The footer only needs lifecycle notifications,
    // not the individual workers' repeated byte/progress reports.
    internal static void Register(Transfer transfer)
    {
        Transfers.Insert(0, transfer);
        transfer.StateChanged += ActivityEnded;
        ActivityChanged?.Invoke();
    }

    private static void ActivityEnded()
    {
        // Paused and queued rows still belong to the user. Never evict them.
        if (Transfers.Count > HistoryLimit)
            foreach (var item in Transfers.Where(t => t.Finished).Skip(HistoryLimit).ToArray()) Forget(item);
        ActivityChanged?.Invoke();
    }

    internal static void Forget(Transfer item)
    {
        if (item.Active && !item.Removing) return;
        item.StateChanged -= ActivityEnded;
        Transfers.Remove(item);
    }

    internal static void ForgetFile(string path)
    {
        foreach (var item in Transfers.Where(t => t.Result != null &&
            string.Equals(t.Result, path, StringComparison.OrdinalIgnoreCase)).ToArray()) Forget(item);
    }

    internal static void ClearHistory()
    {
        foreach (var item in Transfers.Where(t => t.Finished).ToArray()) Forget(item);
    }

    internal static void Play(string title, string url, string? cover = null, string? referer = null, bool live = false,
        string? comments = null, bool preferHighQuality = false, Func<CancellationToken,Task<Uri?>>? renew = null, Func<bool>? canReopen = null,string? broadcastKey=null,
        long biliRoom=0, Broadcast? show=null,string? photoMember=null)
    {
        if (StreamSource.FromNetwork(title, url, referer, live, cover) is { } source)
            OpenPlayer(source with { Comments = source.Live ? null : ReplayComments.TrustedAddress(comments),
                PhotoMember=photoMember, BroadcastKey=broadcastKey, BiliRoom=biliRoom, Show=show, PreferHighQuality = preferHighQuality, RenewAddress = renew, CanReopen = canReopen });
    }

    public static void PlayLocal(string file)
    {
        if (File.Exists(file))
            OpenPlayer(new StreamSource(Path.GetFileName(file), new Uri(Path.GetFullPath(file)), false));
        else
            Notify("找不到此文件，可能已移动或删除。");
    }

    internal static void PlayRoomVideo(string title,string url,string cover)
    {
        if (!Uri.TryCreate(url,UriKind.Absolute,out var address) || !AttachmentHttp.Trusted(address))
        {
            Notify("视频不可用");
            return;
        }
        OpenPlayer(new StreamSource(title,address,false,Cover:cover) { RoomVideo = true });
    }

    internal static void Notify(string text)
    {
        AppState.Notify(text);
    }

    internal static void OpenPlayer(StreamSource source)
    {
        if (Players.FirstOrDefault(p => p.Source.RoomVideo == source.RoomVideo &&
            p.Source.Address == source.Address && p.Source.MemberLive?.Id==source.MemberLive?.Id) is { } existing)
        {
            if (source.MemberLive is { Personal:true } member) existing.SetBroadcast(member);
            Activate(existing);
            if (source.RoomVideo) existing.RetryRoomClip();
            return;
        }

        var player = new PlayerWindow(source);
        Players.Add(player);
        player.Closed += (_, _) => Players.Remove(player);
        try { player.Show(); }
        catch { Players.Remove(player); player.Close(); throw; }
    }

    public static void Download(string title, string url, bool live = false, string? referer = null)
    {
        if (StreamSource.FromNetwork(title, url, referer, live) is { } source)
            Download(source);
    }

    internal static void Download(StreamSource source)
    {
        if(source.Live && Recording(source.BroadcastKey,source.Address)!=null) return;
        if (Transfers.All(t => t.Finished || t.Source.Address != source.Address))
        {
            var transfer = new Transfer(source, AppState.DownloadFolder);
            Register(transfer);
            transfer.Start();
        }
        // Starting a transfer from the player must never steal focus.
        // The footer reflects the job immediately. Open its panel on request.
    }

    public static void ShowTasks() => AppState.Main.OpenTasks();

    private static void Activate(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public static void Shutdown()
    {
        var workers = Transfers.Where(t => !t.Finished).Select(t => t.ShutdownAsync()).ToList();
        foreach (var player in Players.ToArray()) player.Close();

        // The workers finalize their files without the UI dispatcher. Do not wait indefinitely
        // for an unreachable media server, or tear down the DLL while a player is still running.
        workers.Add(RoomAudio.ShutdownAsync());
        workers.AddRange(PlayerWindow.Disposals);
        Task<LibVLC>? playback;
        lock (EngineGate) playback = _playback ? _engine : null;
        if (playback != null) workers.Add(playback);
        try
        {
            if (Task.WhenAll(workers).Wait(TimeSpan.FromSeconds(3)) && playback != null)
                playback.Result.Dispose();
        }
        catch (AggregateException) { /* Native initialization errors are shown in the player. */ }
    }
}
