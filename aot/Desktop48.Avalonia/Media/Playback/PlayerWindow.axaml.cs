using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Desktop48.Social;
using FluentIcons.Avalonia;
using FluentIcons.Common;
using LibVLCSharp.Shared;
using Glyph = FluentIcons.Common.Icon;
using VlcMedia = LibVLCSharp.Shared.Media;

namespace Desktop48.Media;

internal partial class PlayerWindow : Window
{
    private static readonly float[] Rates = [1, 1.25f, 1.5f, 2, .75f];
    internal static readonly List<Task> Disposals = [];
    private readonly DispatcherTimer _ticker = new(), _orbit = new() { Interval = TimeSpan.FromMilliseconds(40) };
    private RenderTargetBitmap? _backdrop;
    private bool _closed, _seeking, _fullscreen, _ready, _audio, _busy, _landingHidden;
    private int _rateIndex;
    private long _started;
    private double _ratio;
    private MediaPlayer? _player;
    private VlcMedia? _media;
    private CancellationTokenSource? _opening;
    private Task _release = Task.CompletedTask;
    internal StreamSource Source { get; private set; }

    internal PlayerWindow(StreamSource source)
    {
        Source = source;
        var prefs = PlayerSettings.Current;
        InitializeComponent();
        _showComments = source.HasBiliComments ? prefs.LiveComments : source.Comments != null && !source.Live && prefs.ReplayComments;
        _feed.Font = prefs.FontSize;
        _feed.Top = source.BiliRoom>0 && source.Live;
        _feed.Stage = source.Show!=null;
        _autoRows = prefs.AutoRows ?? prefs.Rows==3;
        _feed.Rows = _autoRows ? 4 : prefs.Rows;
        _feed.IconChanged = url=>Images.Bind(Canvas,url,84,bitmap=>{ _feed.Icon=bitmap; QueueDraw(); });
        _feed.Opacity = prefs.OpacityPercent / 100d;
        _feed.Gifts = prefs.Gifts;
        if (!source.Live)
        {
            _rateIndex = Math.Max(0, Array.IndexOf(Rates, prefs.ReplayRate));
            Speed.Content = $"{Rates[_rateIndex]:0.##}×";
        }
        Title = $"{source.Title}  ·  ADesktop48";
        Heading.Text = source.Live && source.BroadcastKey?.StartsWith("show:",StringComparison.Ordinal)==true
            ? (source.BiliRoom>0 ? "Bilibili" : Appearance.English ? "Pocket 48" : "口袋 48")+"   ·   "+source.Title
            : source.Title;
        ToolTip.SetTip(Heading, source.Title);
        CaptionHost.Child = Caption.Install(this, DragArea);
        TitleIcon.Content = source.BiliRoom>0 ? AboutIcons.BiliMark(20,Brush.Parse("#00A1D6")) : IconView(source.Live ? Glyph.Live : Glyph.Video, 20);
        InstallSnapshot();
        Mini.IsVisible=source.Live;
        MiniButton();
        AudienceIcon.Content = IconView(Glyph.People, 16);
        VisualButton(Pin, Glyph.Pin, Ui.L("窗口置顶"));
        VisualButton(Screen, Glyph.FullScreenMaximize, Ui.L("全屏   F11"));
        VisualButton(ChatToggle, Glyph.Chat, Ui.L("打开互动侧栏"), Ui.L("互动"));
        VisualButton(Options, Glyph.ChatSettings, Ui.L("弹幕设置"));
        VisualButton(Save, source.Live ? Glyph.Record : Glyph.ArrowDownload,
            source.Live ? Ui.L("录制当前直播") : Ui.L("下载到本地"), source.Live ? Ui.L("录制") : Ui.L("下载"));
        VisualButton(StartStop, Glyph.Play, Ui.L("播放   空格"), filled:true);
        if (source.Live && Save.Content is StackPanel tools)
        {
            var mark=new PlayerRecordIcon { Width=21,Height=21,VerticalAlignment=VerticalAlignment.Center };
            tools.Children[0]=mark;
            mark.Signal=new RecordSignal(Save,()=>MediaHub.Recording(Source.BroadcastKey,Source.Address),
                mark.InvalidateVisual,(TextBlock)tools.Children[1]);
        }
        Save.IsVisible = !source.Address.IsFile;
        CommentsButton.IsVisible = Options.IsVisible = source.Comments != null || source.HasBiliComments;
        Seek.IsVisible = Speed.IsVisible = !source.Live;
        InstallTimeline();
        if (!source.Live)
        {
            Badge.Background = Brush.Parse("#634DAD");
            BadgeText.Text = source.Address.IsFile ? Ui.L("本地") : Appearance.English ? "Replay" : Ui.L("回放");
        }
        else BadgeText.Text = Ui.L("直播");
        StatusDot.IsVisible = source.Live;
        InstallAudioControls(prefs.Volume);
        Canvas.Feed = _feed;
        _ticker.Tick += Tick;
        _orbit.Tick += (_, _) => Spinner.InvalidateVisual();
        _frames.Tick += (_, _) => DrawBullets();
        InstallLiveSizing();
        InstallPresentation();
        ShowQualityMode();
        Options.Click += ShowOptions;
        Layout.SizeChanged += (_, e) => Compact(e.NewSize.Width);
        Stage.SizeChanged += (_, _) => Fit();
        ScalingChanged += (_, _) => Fit();
        Seek.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (e.GetCurrentPoint(Seek).Properties.IsLeftButtonPressed) BeginSeek();
        }, RoutingStrategies.Tunnel, true);
        // A release outside the thumb must finish the drag as well. EndSeek
        // is idempotent if the thumb already gave up capture during release.
        AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_seeking && e.InitialPressMouseButton == MouseButton.Left) EndSeek();
        }, RoutingStrategies.Bubble, true);
        Seek.PointerCaptureLost += (_, _) => EndSeek();
        Seek.ValueChanged += (_, _) => PreviewSeek();
        Deactivated += (_, _) => EndSeek();
        Account.Changed += ResetChat;
        PlayerSettings.CommentVisibilityChanged += ApplyCommentPreference;
        CommentIcon();
        Loading(Ui.L("正在准备播放器…"));
        if (source.MemberLive is { Personal:true,IsLive:true } member) SetBroadcast(member);
    }

    private static FluentIcon IconView(Glyph icon, int size, bool filled = false) => new()
    {
        Icon = icon, FontSize = size, IconVariant = filled ? IconVariant.Filled : IconVariant.Regular,
        VerticalAlignment = VerticalAlignment.Center
    };
    private static void VisualButton(Button button, Glyph icon, string tip, string? label = null, bool filled = false)
    {
        var glyph = IconView(icon, label == null ? 19 : 17, filled);
        button.Content = label == null ? glyph : new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5,
            Children = { glyph, new TextBlock { Text = label, FontSize = 13, VerticalAlignment = VerticalAlignment.Center } }
        };
        Caption.Describe(button,tip);
    }

    private void Compact(double width)
    {
        ChatHost.Width = _mini!=null ? MiniSide : !_fullscreen && Source.Live ? SideWidth : width < 740 ? 280 : _fullscreen ? Math.Clamp(width * .235, 312, 380) : 312;
        var available = PresentationWidth(width);
        bool compact = available < (Appearance.English ? 845 : 720);
        Volume.Width = compact ? 55 : _fullscreen && available >= 1120 ? 116 : 83;
        Popularity.MaxWidth = Math.Clamp(width * .19, 100, 190);
        Popularity.TextTrimming = TextTrimming.CharacterEllipsis;
        foreach (var b in new[] { CommentsButton, ChatToggle, Save })
            if (b.Content is StackPanel tools) tools.Children[1].IsVisible = !compact;
        SizeTransport(available);
    }

    private void Loading(string message)
    {
        _landingHidden = _jump is { Reopened:true } or { Switching:true };
        if (!_landingHidden) _seeking = false;
        // Queue retargeting input even while a retired decoder is still releasing.
        Seek.IsHitTestVisible = Seek.Focusable = true;
        Seek.IsEnabled = _landingHidden;
        RefreshTimeline();
        _paused = false;
        Mini.IsEnabled=_mini!=null;
        Snapshot.IsEnabled=false;
        _ready = _audio = false;
        _health.Reset();
        SetResolution(0,0);
        RevealControls();
        Status.Text = "";
        Notice.Text = message;
        Spinner.IsVisible = Splash.IsVisible = true;
        Retry.IsVisible = Art.IsVisible = false;
        if (_feed.Animate && !StartupProbe.Active && WindowState != WindowState.Minimized) _orbit.Start();
        Fit();
    }

    private async void OnLoaded(object? sender, EventArgs e)
    {
        Opened -= OnLoaded;
        if (StartupProbe.Active) return;
        if (!string.IsNullOrEmpty(Source.Cover))
        {
            // Match the common feed thumbnail key. Derive the ambient colors once, avoiding
            // another download and a full-window blur pass during every drag or resize.
            Images.Bind(Cover, Source.Cover, 288, cover =>
            {
                Cover.Source = cover;
                if (_broadcast == null || _broadcast.Avatar.Length == 0) Avatar.Source = cover;
                Ambience.Source = null;
                _backdrop?.Dispose();
                _backdrop = null;
                if (_closed || cover == null) return;
                _backdrop = new RenderTargetBitmap(new PixelSize(12, 12));
                using (var dc = _backdrop.CreateDrawingContext())
                    dc.DrawImage(cover, new Rect(0,0,12,12));
                Ambience.Source = _backdrop;
            });
        }
        await InitializePlayer();
    }

    private void Fit()
    {
        var size = Stage.Bounds.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        bool video = _ready && !_audio && !_landingHidden;
        // Keep the native handle alive while opening and replaying. Do not let an opaque child obscure the spinner.
        Video.HorizontalAlignment = video ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        Video.VerticalAlignment = video ? VerticalAlignment.Center : VerticalAlignment.Bottom;
        bool match = _ratio <= 0 || Math.Abs(size.Width-size.Height*_ratio) <= Math.Max(1,_ratio);
        Video.Width = !video ? 2 : match ? size.Width : Math.Min(size.Width, size.Height * _ratio);
        Video.Height = !video ? 2 : match ? size.Height : Math.Min(size.Height, size.Width / _ratio);
        AlignOverlay();
        QueueDraw();
    }

    private void Finished(string text, bool failed)
    {
        _ticker.Stop();
        _orbit.Stop();
        _edge.Stop();
        Mini.IsEnabled=_mini!=null;
        Snapshot.IsEnabled=false;
        _ready = _seeking = _paused = false;
        _landingHidden = false;
        Seek.IsHitTestVisible = Seek.Focusable = true;
        // VLC 3 can retain output pools and a video HWND after end-of-stream.
        // Leave just the retry UI alive, even if the user keeps the window open.
        _ = ReleasePlayer();
        StopBiliChat();
        ClearReplayComments();
        _retryJump = failed ? _jump ?? _pausedDestination : null;
        if (failed && _roomClip != null)
        {
            // A corrupt or truncated staging file cannot be retried in place.
            // Explicit retry must reopen the original URL from the beginning.
            ReleaseRoomClip();
            _retryJump = null;
        }
        _pausedDestination = null;
        if (_retryJump is { } pending)
        {
            _timelineLength = pending.Length;
            Seek.Value = (double)pending.Target / pending.Length;
            ShowClock(pending.Target,pending.Length);
        }
        else if (!failed && !Source.Live && _timelineLength > 0)
        {
            Seek.Value = 1;
            ShowClock(_timelineLength,_timelineLength);
        }
        _jump = null;
        RefreshTimeline();
        SetResolution(0,0);
        RevealControls();
        _feed.Clear();
        CloseLayer();
        Spinner.IsVisible = Art.IsVisible = false;
        Seek.IsEnabled = _retryJump != null;
        Splash.IsVisible = Retry.IsVisible = StartStop.IsEnabled = true;
        Notice.Text = text;
        Status.Text = "";
        Retry.Content = _retryJump is { } goal ? $"{Ui.L("重试")}  {Format(goal.Target)}" :
            failed ? Ui.L("重试") : Ui.L("重新播放");
        VisualButton(StartStop, Glyph.ArrowClockwise, (string)Retry.Content);
        if (Source.Live) BadgeText.Text = failed ? Ui.L("未连接") : Ui.L("已结束");
        Fit();
    }

    private static string Format(long ms) => TimeSpan.FromMilliseconds(Math.Max(0, ms))
        .ToString(ms >= 3600000 ? @"h\:mm\:ss" : @"mm\:ss");

    private async void PlayClick(object? sender, RoutedEventArgs e)
    {
        if (_busy || _closed) return;
        if (_player is not { } p || Retry.IsVisible || p.State is VLCState.Ended or VLCState.Stopped or VLCState.Error)
        {
            _liveRetries = 0;
            _replayRecovered = false;
            if (_retryJump != null) _jump = _retryJump.Reopen();
            _retryJump = null;
            await RestartPlayer(renew: Source.Live || _jump != null || Seek.Value < 1);
            return;
        }
        _health.Reset();
        bool pause = _jump != null ? !_jump.Pause : p.State != VLCState.Paused;
        if (_jump != null)
        {
            _jump.Pause = pause;
            _jump.ResumeRequested = false;
        }
        else if (!pause) VerifyAfterResume();
        _paused = pause;
        // A decoder reopening at the requested time needs its first frame.
        // PollJump applies the pause once the destination is reached.
        if (_jump == null || !pause && !_landingHidden)
        {
            p.SetPause(pause);
            if (!pause) RestoreAudio(p);
        }
        SyncPointerTimer();
        if (!pause && !_ready && _feed.Animate) _orbit.Start();
        VisualButton(StartStop, pause ? Glyph.Play : Glyph.Pause, pause ? Ui.L("继续播放   空格") : Ui.L("暂停   空格"), filled:true);
        _ticker.Start();
    }

    private void SpeedClick(object? sender, RoutedEventArgs e)
    {
        if (_player == null) return;
        int next = (_rateIndex + 1) % Rates.Length;
        if (_player.SetRate(Rates[next]) != 0) return;
        _rateIndex = next;
        PlayerSettings.Current = PlayerSettings.Current with { ReplayRate = Rates[next] };
        PlayerSettings.Flush();
        Speed.Content = $"{Rates[next]:0.##}×";
    }
    private void PinClick(object? sender, RoutedEventArgs e)
    {
        Topmost = !Topmost;
        Pin.Classes.Set("on", Topmost);
        VisualButton(Pin, Topmost ? Glyph.PinOff : Glyph.Pin, Topmost ? Ui.L("取消置顶") : Ui.L("窗口置顶"));
    }
    private void SaveClick(object? sender, RoutedEventArgs e)
    {
        if(Source.Live && MediaHub.Recording(Source.BroadcastKey,Source.Address) is { } recording)
        {
            if (recording.CanAct) recording.Pause();
            return;
        }
        MediaHub.Download(Source);
    }

    private void PlayerShortcut(object? sender, KeyEventArgs e)
    {
        if (e.Handled) return;
        if (ChatHost.IsKeyboardFocusWithin && e.Key is not (Key.F11 or Key.Escape)) return;
        switch (e.Key)
        {
            case Key.Space when StartStop.IsEnabled: PlayClick(sender, e); break;
            case Key.F11:
            case Key.Escape when _fullscreen: ScreenClick(sender, e); break;
            case Key.Escape when _mini!=null: LeaveMini(); break;
            case Key.F7: SnapshotClick(sender,e); break;
            case Key.F9 when Source.Live: MiniClick(sender,e); break;
            case Key.Escape when ChatHost.IsVisible: ToggleChat(sender, e); break;
            case Key.M: MuteClick(sender, e); break;
            case Key.F8 when Source.HasQualityModes: QualityClick(sender, e); break;
            case Key.D when CommentsButton.IsVisible: ToggleComments(sender,e); break;
            case Key.Left or Key.Right or Key.Home or Key.End when JumpKey(e.Key): break;
            case Key.Up: Volume.Value += 5; break;
            case Key.Down: Volume.Value -= 5; break;
            default: return;
        }
        e.Handled = true;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        if (_closed) return;
        _closed = true;
        _photoFeedback.Stop();
        _jump = _retryJump = _pausedDestination = null;
        RefreshTimeline();
        _ready = _seeking = false;
        _opening?.Cancel();
        _ = ReleasePlayer();
        ReleaseRoomClip();
        Account.Changed -= ResetChat;
        PlayerSettings.CommentVisibilityChanged -= ApplyCommentPreference;
        PlayerSettings.Flush();
        _ticker.Stop();
        _ticker.Tick -= Tick;
        _orbit.Stop();
        _edge.Stop();
        _edge.Tick -= UpdateControls;
        Video.ViewportChanged -= QueueBarRepaint;
        Options.Flyout?.Hide();
        Ambience.Source = null;
        _backdrop?.Dispose();
        _backdrop = null;
        StopBiliChat();
        ClearReplayComments();
        DisposeChat();
    }
}
