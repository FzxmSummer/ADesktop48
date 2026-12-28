using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desktop48.Social;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private Broadcast? _broadcast;
    private string _liveSummary="";
    private void UpdateHeaderStats()
    {
        Popularity.Text=ChatHost.IsVisible ? "" : _liveSummary;
        Audience.IsVisible=!CompactMeta.IsVisible && Popularity.Text.Length!=0;
        ToolTip.SetTip(Popularity,Popularity.Text.Length==0 ? null : (Appearance.English
            ? "Chat connections and cumulative gifts for this stream" : "直播聊天室在线人数与本场累计礼物流水"));
    }
    private readonly BulletFeed _feed = new();
    private readonly DispatcherTimer _frames = new();
    private bool _autoRows;
    private Slider? _rowSlider;
    private long _fadeUntil;
    private bool _showComments, _drawPending, _layerFailed;
    private VideoLayer? _layer;
    private CancellationTokenSource? _commentRequest;
    private ReplayComments? _comments;
    private int _commentCursor = -1;

    internal void SetBroadcast(Broadcast item)
    {
        if (_broadcast?.Id == item.Id && _broadcast.HostId==item.HostId) return;
        _broadcast = item;
        _feed.HostId=item.HostId;
        Heading.Text = item.FullTitle;
        ChatToggle.IsVisible = CommentsButton.IsVisible = Options.IsVisible = item.IsLive && item.Personal;
        if (item.Avatar.Length > 0) Images.SetUrl(Avatar, item.Avatar, 96);
        _showComments = PlayerSettings.Current.LiveComments;
        ResetChat();
    }

    private void ResetChat()
    {
        if (_closed || _broadcast is not { } item) return;
        bool open = ChatHost.IsVisible;
        DisposeChat();
        _liveSummary=item.IsLive && item.Personal ? "" : Appearance.English ? item.Caption.Replace(" 人气", " popularity") : item.Caption;
        UpdateHeaderStats();
        CommentIcon();
        if (!ChatToggle.IsVisible || Account.Token.Length == 0 && !StartupProbe.Active) return;
        var chat = new LiveChatPanel(this, item);
        if (_mini!=null) chat.SetCompact(true);
        chat.LineArrived += message =>
        {
            if (!message.IsGift) OnLine(message.Sender ?? "",message.Body!,false);
            else if (!_closed && _showComments && !Retry.IsVisible && WindowState!=WindowState.Minimized)
            {
                _feed.AddGift(message.Sender ?? "",message.Body!,message,Environment.TickCount64);
                QueueDraw();
            }
        };
        chat.AudienceChanged += text => { _liveSummary=text; UpdateHeaderStats(); };
        chat.StatusChanged += text => Caption.Describe(ChatToggle, Ui.L("互动侧栏 · ") + text);
        ChatHost.Child = chat;
        SetChatOpen(open);
    }

    private void OnLine(string name, string text, bool gift)
    {
        if (_closed || !_showComments || Retry.IsVisible || WindowState == WindowState.Minimized) return;
        _feed.Add(name, text, gift, Environment.TickCount64);
        QueueDraw();
    }

    private void ToggleChat(object? sender, RoutedEventArgs e)
    {
        if (ChatHost.Child == null) { AppState.SignIn(); return; }
        SetChatOpen(!ChatHost.IsVisible);
    }
    private void SetChatOpen(bool open)
    {
        AdjustSidebar(open);
        ChatHost.IsVisible = open;
        UpdateHeaderStats();
        if (!_closed) RevealControls();
        if (open && _feed.Animate && !StartupProbe.Active)
        {
            var slide = new TranslateTransform(12, 0);
            ChatHost.RenderTransform = slide;
            slide.Transitions = [new DoubleTransition { Property = TranslateTransform.XProperty,
                Duration = TimeSpan.FromMilliseconds(160), Easing = new CubicEaseOut() }];
            slide.X = 0;
        }
        ChatToggle.Classes.Set("on", open);
        VisualButton(ChatToggle, Glyph.Chat, open ? Ui.L(_fullscreen ? "收起互动" : "收起互动   Esc") : Ui.L("打开互动侧栏"),
            open ? Ui.L("收起") : Ui.L("互动"), open);
        Compact(Layout.Bounds.Width);
    }

    private void DisposeChat()
    {
        if (ChatHost.Child is LiveChatPanel chat) chat.Dispose();
        ChatHost.Child = null;
        if (!_closed) SetChatOpen(false);
        _feed.Clear();
        CloseLayer();
    }

    private void ClearReplayComments()
    {
        var request = _commentRequest;
        _commentRequest = null;
        _comments = null;
        _commentCursor = -1;
        request?.Cancel();
    }

    private void CommentIcon()
    {
        bool on = _showComments;
        CommentsButton.Classes.Set("on", on);
        VisualButton(CommentsButton, on ? Glyph.CommentText : Glyph.CommentOff,
            on ? Ui.L("隐藏弹幕   D") : Ui.L("显示弹幕   D"), Ui.L("弹幕"), on);
        Compact(Layout.Bounds.Width);
    }

    private void ToggleComments(object? sender, RoutedEventArgs e)
    {
        if (_closed || !CommentsButton.IsVisible) return;
        if (!PlayerSettings.SetComments(Source.Live, !_showComments))
            Caption.Describe(CommentsButton, Ui.L("无法写入设置，请检查数据目录权限。"));
    }

    private void ApplyCommentPreference()
    {
        if (_closed || !CommentsButton.IsVisible) return;
        var prefs = PlayerSettings.Current;
        bool enabled = Source.Live ? prefs.LiveComments : prefs.ReplayComments;
        if (enabled == _showComments) return;
        _showComments = enabled;
        CommentIcon();
        if (!_showComments)
        {
            StopBiliChat();
            ClearReplayComments();
            _feed.Clear();
            if (_feed.Animate && _layer!=null && _ready)
            {
                _fadeUntil=Environment.TickCount64+150;
                DrawBullets();
            }
            else CloseLayer();
            return;
        }
        if (_fadeUntil!=0) CloseLayer();
        StartBiliChat();
        if (Source.Comments != null && _ready) LoadReplayComments();
    }

    private async void LoadReplayComments()
    {
        if (_closed || !_showComments || _commentRequest != null || Source.Comments is not { } address) return;
        _commentCursor = -1;
        if (_comments == null)
        {
            using var request = _commentRequest = new CancellationTokenSource();
            OnLine("", Ui.L("正在加载回放弹幕…"), false);
            try
            {
                var data = StartupProbe.Active
                    ? ReplayComments.Parse("[00:00:00]小羽\t第一条回放弹幕\n[00:00:05]晚风\t下一条")
                    : await ReplayComments.LoadAsync(address, request.Token);
                if (_closed || request.IsCancellationRequested) return;
                _comments = data;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (!_closed && !request.IsCancellationRequested)
                {
                    _feed.Clear();
                    OnLine("", Ui.L("加载失败，请重新打开弹幕。"), false);
                }
                return;
            }
            finally { if (_commentRequest == request) _commentRequest = null; }
        }
        if (!_seeking && _jump == null) UpdateComments(GlobalTime(_player?.Time ?? 0));
    }

    private void UpdateComments(long time)
    {
        if (_comments == null || !_showComments) return;
        int cursor = _comments.Cursor(Math.Max(0, time));
        if (_commentCursor == cursor) return;
        bool reset = _commentCursor < 0 || cursor < _commentCursor || cursor - _commentCursor > 5;
        if (reset) _feed.Clear();
        if (cursor == 0) OnLine("", _comments.Count == 0 ? Ui.L("此回放暂无弹幕") : Ui.L("等待第一条弹幕…"), false);
        else
        {
            if (_commentCursor == 0) _feed.Clear();
            for (int i = reset ? Math.Max(0,cursor-4) : _commentCursor; i < cursor; ++i)
            {
                var line = _comments.Line(i);
                var split = line.IndexOf('　');
                if (split >= 11) OnLine(line[11..split], PocketEmoji.Render(line[(split+1)..]), false);
            }
        }
        _commentCursor = cursor;
    }

    private void ShowOptions(object? sender, RoutedEventArgs e)
    {
        if (Options.Flyout == null)
        {
            var column = new StackPanel { Spacing = 10, Width = 210 };
            void Slider(string title, double min, double max, double initial, string suffix, Action<double> change)
            {
                var label = new TextBlock { Foreground = Skin.Ink, Text = $"{title}   {initial:0}{suffix}" };
                var slider = new Slider { Minimum = min, Maximum = max, Value = initial, IsSnapToTickEnabled = true, TickFrequency = 1 };
                Avalonia.Automation.AutomationProperties.SetName(slider, title);
                slider.ValueChanged += (_, args) =>
                {
                    label.Text = $"{title}   {args.NewValue:0}{suffix}";
                    change(args.NewValue);
                    PlayerSettings.SaveSoon();
                    QueueDraw();
                };
                column.Children.Add(label);
                column.Children.Add(slider);
            }
            Slider(Ui.L("弹幕字号"), 12, 21, _feed.Font, " px", n => { _feed.Font = n; PlayerSettings.Current = PlayerSettings.Current with { FontSize = (int)n }; AlignOverlay(); });
            var auto=new CheckBox { Content=Appearance.English ? "Auto rows by orientation" : "按横竖屏自动调整行数",
                Foreground=Skin.Ink, IsChecked=_autoRows };
            column.Children.Add(auto);
            string rowsTitle=_feed.Top ? Appearance.English ? "Scrolling lanes" : "飘屏行数" : Ui.L("显示条数");
            Slider(rowsTitle, 1, 5, _feed.Rows, _feed.Top ? "" : Ui.L(" 条"), n =>
            {
                if (_autoRows) return;
                _feed.Rows=(int)n;
                PlayerSettings.Current=PlayerSettings.Current with { Rows=(int)n,AutoRows=false };
                AlignOverlay();
            });
            var rowSlider=_rowSlider=(Slider)column.Children[^1];
            rowSlider.IsEnabled=!_autoRows;
            auto.IsCheckedChanged+=(_,_) =>
            {
                _autoRows=auto.IsChecked==true;
                rowSlider.IsEnabled=!_autoRows;
                PlayerSettings.Current=PlayerSettings.Current with { AutoRows=_autoRows, Rows=_feed.Rows };
                AlignOverlay();
                rowSlider.Value=_feed.Rows;
                PlayerSettings.Flush();
            };
            Slider(Ui.L("不透明度"), 35, 100, _feed.Opacity*100, "%", n => { _feed.Opacity = n/100; PlayerSettings.Current = PlayerSettings.Current with { OpacityPercent = (int)n }; });
            if (_broadcast != null)
            {
                var gifts = new CheckBox { Content=Ui.L("显示礼物特效"), Foreground=Skin.Ink, IsChecked=_feed.Gifts };
                gifts.IsCheckedChanged += (_,_) =>
                {
                    _feed.Gifts = gifts.IsChecked == true;
                    PlayerSettings.Current = PlayerSettings.Current with { Gifts = _feed.Gifts };
                    PlayerSettings.Flush();
                    QueueDraw();
                };
                column.Children.Add(gifts);
            }
            Options.Flyout = new Flyout { Content = column, Placement = PlacementMode.Top };
            Options.Flyout.ShowAt(Options);
        }
    }

    // Coalesce chat bursts and layout passes. The timer sleeps until the next transition or expiry.
    private void QueueDraw()
    {
        if (_closed || !_ready || _drawPending || _feed.Empty || WindowState == WindowState.Minimized || StartupProbe.Active && !_probeBiliPlayer && !_probeRadio) return;
        _drawPending = true;
        Dispatcher.UIThread.Post(() => { _drawPending = false; DrawBullets(); }, DispatcherPriority.Background);
    }

    private void DrawBullets()
    {
        _frames.Stop();
        if (_closed || !_ready || WindowState == WindowState.Minimized) return;
        long now = Environment.TickCount64;
        if (_fadeUntil!=0)
        {
            if (now>=_fadeUntil || _layer?.Fade((_fadeUntil-now)/150d)!=true) { CloseLayer(); return; }
            _frames.Interval=TimeSpan.FromMilliseconds(16);
            _frames.Start();
            return;
        }
        int delay = _feed.Next(now);
        if (delay == 0) { CloseLayer(); return; }
        if (_audio)
        {
            _layer?.Hide();
            Canvas.IsVisible = true;
            Canvas.InvalidateVisual();
        }
        else if (!_layerFailed && Video.Ready.IsCompletedSuccessfully)
        {
            Canvas.IsVisible = false;
            try
            {
                _layer ??= new VideoLayer(Video.Ready.Result);
                _layer.Render(RenderScaling * Canvas.Magnification, (dc, size) => _feed.Draw(dc, size, now), _barInset, _feed.Top ? _feed.BandHeight : 0);
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or NotSupportedException or InvalidOperationException)
            {
                CloseLayer();
                _layerFailed = true;
                if (ChatHost.Child != null) SetChatOpen(true);
                Caption.Describe(CommentsButton, Ui.L("系统不支持视频叠层，请使用互动侧栏"));
                return;
            }
        }
        else return;
        _frames.Interval = TimeSpan.FromMilliseconds(delay);
        _frames.Start();
    }

    private void CloseLayer()
    {
        _frames.Stop();
        _fadeUntil=0;
        _layer?.Dispose();
        _layer = null;
        Canvas.IsVisible = false;
    }
}
