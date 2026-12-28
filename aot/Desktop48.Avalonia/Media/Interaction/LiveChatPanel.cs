using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Desktop48.Social;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

/// <summary>One session supplies both the player overlay and the collapsible conversation.
/// Hiding the panel defers row creation without interrupting delivery to the player.</summary>
internal sealed partial class LiveChatPanel : UserControl, IDisposable
{
    internal event Action<Message>? LineArrived;
    internal event Action<string>? AudienceChanged;
    internal event Action<string>? StatusChanged;

    private const int HistoryLimit = 60;
    private static readonly HttpClient Routes = Pocket.NewClient(10, 1);
    private static readonly IBrush Violet = Brush.Parse("#916BFF");
    private static readonly IBrush NameColor = Skin.SelectedInk;
    private static readonly IBrush GiftColor = Skin.Risk;
    private static readonly IBrush GiftSurface = Skin.RiskFill;
    private static readonly IBrush TextColor = Skin.Ink;
    private static readonly IBrush Secondary = Skin.Muted;
    private static readonly IBrush Divider = Skin.Line;
    private static readonly IBrush Connected = Brush.Parse("#53D7AE");
    private static readonly IBrush Stopped = Brush.Parse("#F4AA80");
    private readonly Window _owner;
    private readonly Broadcast _live;
    private readonly Border _header,_footer;
    private readonly StackPanel _composer;
    private readonly LiveAccount _account = new();
    private readonly TextBlock _status = Label(Ui.L("正在连接…"), 12, Secondary);
    private readonly Border _indicator = new()
    {
        Width = 7, Height = 7, CornerRadius = new CornerRadius(4), Background = Violet, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly StackPanel _conversation = new() { Spacing = 7, Margin = new Thickness(0, 2, 5, 2) };
    private readonly StackPanel _empty;
    private readonly TextBlock _remaining = Label("", 11, Secondary);
    private readonly TextBox _input = new()
    {
        PlaceholderText = Ui.L("发条弹幕…"), MaxLength = 100, MinHeight = 38, FontSize = 13,
        Background = Skin.ControlFill, Foreground = TextColor, PlaceholderForeground = Secondary,
        BorderBrush = Skin.CardLine, CornerRadius = new CornerRadius(10), CaretBrush = NameColor,
        SelectionBrush = Brush.Parse("#707655DF"), Padding = new Thickness(10, 6), VerticalContentAlignment = VerticalAlignment.Center
    };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly ScrollViewer _scroll;
    private readonly Button _send, _retry, _latest, _emoji;
    private readonly Queue<Message> _history = new();
    private readonly Queue<Message> _queued = new();
    private readonly Deliveries _deliveries = new();
    private CancellationTokenSource? _attempt;
    private NimSession? _session;
    private string _room = "", _accid = "";
    private bool _disposed, _sending, _blocked;
    private bool _paused;
    private int _unrendered;
    private Control? _host;
    private long? _giftTotal;
    private Contributor[]? _pendingLeaders;
    private volatile string? _stopReason;
    private bool CanSend => !_disposed && !_blocked && _stopReason == null && _session is { Completion.IsCompleted: false };
    private long _lastMessage;
    private string _memberChannel = "";
    private bool? _memberSendText;
    private long _permissionsUntil;

    public LiveChatPanel(Window owner, Broadcast live)
    {
        _owner = owner;
        _live = live;
        Background = Skin.Surface;
        Foreground = TextColor;
        _retry = ChatButton(Glyph.ArrowClockwise, Ui.L("重连"), Connect, NameColor, Brushes.Transparent);
        _retry.Height = 25;
        _retry.Padding = new Thickness(4, 0);
        _retry.IsVisible = false;
        _send = ChatButton(Glyph.Send, Ui.L("发送弹幕  Enter"), Send, Brushes.White, Violet, iconOnly: true);
        _send.Classes.Add("liveSend");
        _send.Height = 38;
        _send.IsEnabled = false;
        _scroll = new ScrollViewer
        {
            Content = _conversation, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
        };
        _scroll.ScrollChanged += ScrollChanged;
        _latest = ChatButton(Glyph.ArrowDown, Ui.L("回到最新"), Resume, Brushes.White, Violet);
        _latest.IsVisible = false;
        _latest.HorizontalAlignment = HorizontalAlignment.Center;
        _latest.VerticalAlignment = VerticalAlignment.Bottom;
        _latest.Margin = new Thickness(0, 0, 0, 5);
        _latest.CornerRadius = new CornerRadius(17);
        _empty = Column(Symbol(Glyph.ChatMultiple, 30, Skin.Muted), Label(Ui.L("还没有弹幕"), 13, Secondary));
        _empty.HorizontalAlignment = HorizontalAlignment.Center;
        _empty.Spacing = 9;
        _empty.IsHitTestVisible = false;

        var title=BuildLiveHeader();
        _header=new Border
        {
            BorderBrush=Divider, BorderThickness=new Thickness(0,0,0,1), Padding=new Thickness(14,10,14,8),
            Child=title
        };
        _chatBody=new Grid { Margin=new Thickness(12,9,7,9),Children={ _scroll,_empty,_latest } };
        var body=new Grid { Children={ _chatBody,_rankScroll } };
        var gifts = ChatButton(Glyph.Gift, Ui.L("送礼"), () =>
        {
            if (!StartupProbe.Active) LivePlayback.Gifts(_owner, _live);
        }, GiftColor, GiftSurface);
        var question = ChatButton(Glyph.ChatBubblesQuestion, Ui.L("翻牌"),
            () => { if (!StartupProbe.Active) LivePlayback.Question(_owner, _live.HostId, _live.Host); },
            NameColor, Skin.Soft);
        var composer = _composer = Column(Row("*,*", gifts, question), Row("*,42", _input, _send));
        composer.Spacing = 10;
        var footer = _footer = new Border
        {
            BorderBrush = Divider, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 12, 14, 14),
            Child = composer
        };
        var layout = Rows("Auto,*,Auto", _header, body, footer);
        layout.RowSpacing = 0;
        Content = layout;
        _remaining.Margin = new Thickness(0, 0, 2, 0);
        _remaining.IsVisible = false;
        _emoji = EmojiPicker.Create(_input, inline:true, live:true);
        _input.InnerRightContent = new StackPanel
        {
            Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
            Children = { _remaining, _emoji }
        };
        AutomationProperties.SetName(_input, Ui.L("弹幕内容"));
        _input.TextChanged += (_, _) =>
        {
            int count = _input.Text?.Length ?? 0;
            _remaining.IsVisible = count >= 80;
            if (_remaining.IsVisible) _remaining.Text = $"{count}/100";
            UpdateSend();
        };
        _input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && _send.IsEnabled) { e.Handled = true; Send(); }
        };
        AttachedToVisualTree += (_, _) =>
        {
            if (_disposed) return;
            _host = Parent as Control;
            if (_host != null) _host.PropertyChanged += HostChanged;
            RenderMessages();
        };
        DetachedFromVisualTree += (_, _) => DetachHost();
        _timer.Tick += Tick;
        Account.Changed += AccountChanged;
        // Give the player time to subscribe before publishing the first connection status.
        if (!StartupProbe.Active) Dispatcher.UIThread.Post(Connect);
    }

    internal void LoadPreview()
    {
        if (!StartupProbe.Active || _disposed) return;
        lock (_queued)
        {
            _queued.Enqueue(new("春日来信", "晚上好，刚好赶上开播！"));
            _queued.Enqueue(new("七月的风", "今天的灯光好漂亮"));
            _queued.Enqueue(new("小满", "送出 星光 × 48", true));
            _queued.Enqueue(new("月亮邮局", "刚才说到哪儿了？"));
            _queued.Enqueue(new("晚风", "在说这周排练遇到的趣事"));
            _queued.Enqueue(new("拾光", "新公演见！"));
            _queued.Enqueue(new("蓝莓汽水", "送出 鲜花 × 2", true));
            _queued.Enqueue(new("路过夏天", "期待下次的舞台[爱心][龇牙]"));
        }
        Flush(Ui.L("互动预览"));
        _indicator.Background=Connected;
        ShowMetrics(true);
        _people=109;
        ApplyLiveUpdate(8751,[new("晚风来信","",3320),new("七月的风","",2150),new("蓝莓汽水","",1024)]);
    }

    internal void SetCompact(bool compact)
    {
        _tabs.Height=compact ? 28 : 32;
        _header.Padding=compact ? new Thickness(10,5) : new Thickness(14,10,14,8);
        _footer.Padding=compact ? new Thickness(9,7,9,9) : new Thickness(14,12,14,14);
        _composer.Spacing=compact ? 5 : 10;
        _conversation.Spacing=compact ? 4 : 7;
        _input.MinHeight=compact ? 32 : 38;
        if (!_paused) Dispatcher.UIThread.Post(()=>{ if (!_disposed && !_paused) _scroll.ScrollToEnd(); },DispatcherPriority.Loaded);
    }

    private static Button ChatButton(Glyph icon, string title, Action click, IBrush foreground, IBrush background, bool iconOnly = false)
    {
        var button = ActionButton("", click);
        var symbol = Symbol(icon, iconOnly ? 19 : 16, foreground, iconOnly);
        button.Content = iconOnly ? symbol : Row("Auto,Auto", symbol, Label(title, 13, foreground, true));
        button.Margin = new Thickness(0);
        button.Padding = new Thickness(9, 0);
        button.Height = 34;
        button.MinHeight = 0;
        button.Background = background;
        button.BorderThickness = new Thickness(0);
        button.CornerRadius = new CornerRadius(10);
        button.Foreground = foreground;
        button.Focusable = true;
        AutomationProperties.SetName(button, title);
        if (iconOnly) ToolTip.SetTip(button, title);
        return button;
    }

    private void UpdateSend() => _send.IsEnabled = CanSend && !_sending && !string.IsNullOrWhiteSpace(_input.Text);

    private void HostChanged(object? sender, AvaloniaPropertyChangedEventArgs args)
    {
        if (args.Property != IsVisibleProperty) return;
        if (_host?.IsVisible==true && _rankScroll.IsVisible) RenderRank();
        if (_host?.IsVisible == true) Dispatcher.UIThread.Post(RenderMessages, DispatcherPriority.Loaded);
        else _emoji.Flyout?.Hide();
    }

    private void DetachHost()
    {
        if (_host != null) _host.PropertyChanged -= HostChanged;
        _host = null;
    }

    private void AccountChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_disposed)
        {
            Stop();
            _blocked = true;
            IsEnabled = false;
            lock (_queued)
            {
                _queued.Clear();
            }
            _history.Clear();
            _unrendered = 0;
            _conversation.Children.Clear();
            _input.Text = "";
            _latest.IsVisible = _empty.IsVisible = false;
            _retry.IsVisible = false;
            Flush(Ui.L("登录已变更，请重新打开直播。"));
        }
    });

    private void Stop()
    {
        var last = _attempt;
        _attempt = null;
        ResetMetrics();
        lock (_queued) { _giftTotal=null; _pendingLeaders=null; }
        last?.Cancel();
        last?.Dispose();
        _session?.Dispose();
        _session = null;
        _timer.Stop();
        _send.IsEnabled = false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Account.Changed -= AccountChanged;
        _timer.Tick -= Tick;
        _scroll.ScrollChanged -= ScrollChanged;
        DetachHost();
        Stop();
        Flush(Ui.L("互动连接已关闭。"));
        _history.Clear();
        _conversation.Children.Clear();
        LineArrived = null;
        AudienceChanged = null;
        StatusChanged = null;
    }

    private long _statusUntil;
    private void Info(string text)
    {
        Flush(text);
        if (!CanSend) return;
        ShowMetrics(false);
        _statusUntil=Environment.TickCount64+4000;
    }
    private void Tick(object? sender, EventArgs args)
    {
        Flush();
        if (_statusUntil!=0 && Environment.TickCount64>=_statusUntil && CanSend && !_sending)
        {
            _statusUntil=0;
            ShowMetrics(true);
            ToolTip.SetTip(_indicator,Ui.L("已连接 · ")+_account.Name);
        }
    }

    private void Connect() => Connect(automatic: false);

    private async void Connect(bool automatic)
    {
        if (StartupProbe.Active || _disposed || _blocked || _stopReason != null) return;
        Stop();
        var attempt = _attempt = new();
        var ct = attempt.Token;
        _permissionsUntil = 0;
        _retry.IsVisible = false;
        Info(Ui.L("正在连接…"));
        try
        {
            var detail = await _account.Detail(_live.Id, _live.HostId, ct);
            _room = detail.RoomId;
            if (!LiveAccount.ValidId(_room)) throw new InvalidDataException(Ui.L("该直播间暂未提供互动频道。"));
            var credentials = await NimSession.CredentialsAsync(ct);
            _accid = credentials.Account;
            var route = $"https://lbs.netease.im/lbs/chat.jsp?k={Uri.EscapeDataString(NimSession.AppKey)}&id={Uri.EscapeDataString(_accid)}&rid={_room}&v={NimSession.SdkVersion}&tp=1&dt=0&nt=2";
            using var json = JsonDocument.Parse(await Routes.GetByteArrayAsync(route, ct));
            var address = json.RootElement.At("link").Items().FirstOrDefault().Str();
            if (address.Length is 0 or > 260) throw new InvalidDataException(Ui.L("直播互动地址不可用。"));
            ct.ThrowIfCancellationRequested();
            _account.EnsureCurrent();
            var device = AppState.Settings.Device;
            var room = NimWire.Encode((1, NimSession.AppKey), (2, _accid), (3, device), (5, _room), (8, 1));
            var auth = NimWire.Encode((3, 1), (4, 14), (6, NimSession.SdkVersion), (9, 1), (13, device),
                (18, NimSession.AppKey), (19, _accid), (25, NimSession.PackageName), (1000, credentials.Token));
            using var session = new NimSession();
            session.Received += packet => Receive(session, packet, ct);
            await session.ConnectAsync(address, 13, 2, [2, .. room, .. auth], ct);
            ct.ThrowIfCancellationRequested();
            _account.EnsureCurrent();
            _session = session;
            ShowMetrics(true);
            _=ReadPeople(session,ct);
            Flush(Ui.L("已连接 · ") + _account.Name);
            ct.ThrowIfCancellationRequested();
            _timer.Start();
            UpdateSend();
            await session.Completion;
            ct.ThrowIfCancellationRequested();
            _session = null;
            _send.IsEnabled = false;
            _timer.Stop();
            Flush();
            ResetMetrics();
            if (attempt != _attempt || _blocked || _stopReason != null) return;
            _retry.IsVisible = true;
            if (automatic) { Info(Ui.L("连接已断开，请手动重连。")); return; }
            // Only retry a previously established session once. A manual retry, account
            // change or close cancels this delay. Outbound messages are never replayed.
            Info(Ui.L("连接已断开，2 秒后将重连一次。"));
            await Task.Delay(2000, ct);
            if (attempt == _attempt) Connect(automatic: true);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested)
            {
                _retry.IsVisible = true;
                Flush(e is InvalidOperationException or InvalidDataException or NimException or PocketException
                    ? e.Message : Ui.L("互动连接不可用，请稍后重试。"));
            }
        }
        finally
        {
            if (attempt == _attempt)
            {
                Stop();
                _retry.IsVisible = !_blocked;
            }
        }
    }

    private static JsonElement Object(string value)
    {
        if (value.Length is 0 or > 65536 || value[0] != '{') return default;
        try { return JsonElement.Parse(value, new JsonDocumentOptions { MaxDepth = 16 }); }
        catch (JsonException) { return default; }
    }

    private static JsonElement Nested(JsonElement root, params string[] keys)
    {
        foreach (string key in keys)
        {
            var field = root.At(key);
            if (field.ValueKind == JsonValueKind.Object) return field;
            if (field.ValueKind == JsonValueKind.String && Object(field.Str()) is { ValueKind: JsonValueKind.Object } nested)
                return nested;
        }
        return default;
    }

    private static string Shorten(string value, int length)
    {
        int end = Math.Min(value.Length, length);
        if (end > 0 && char.IsHighSurrogate(value[end - 1])) end--;
        return value[..end].Replace('\n', ' ').Replace('\r', ' ').Trim();
    }

    internal readonly record struct Message(string? Sender = null, string? Body = null, bool IsGift = false,
        string? Stop = null, string? SenderId = null, GiftNotice? Gift = null, string? GiftIcon = null, long UnitPrice = 0, long? GiftTotal=null, Contributor[]? Leaders=null);

    internal static Message Parse(Dictionary<int, byte[]> fields, string liveId, string accountId, string hostId,
        bool english = false)
    {
        bool plain = fields.Text(2) == "0";
        var attachment = plain ? default : Object(fields.Text(3));
        var outer = Object(fields.Text(4));
        JsonElement NestedField(params string[] keys)
        {
            if (Nested(outer, keys) is { ValueKind: JsonValueKind.Object } value) return value;
            return Nested(attachment, keys);
        }
        var inner = NestedField("data", "ext", "custom");
        JsonElement Details(params string[] keys) =>
            Nested(inner, keys) is { ValueKind: JsonValueKind.Object } value ? value : NestedField(keys);
        string Field(params string[] keys)
        {
            if (inner.Str(keys) is { Length: > 0 } nested) return nested;
            return outer.Str(keys) is { Length: > 0 } value ? value : attachment.Str(keys);
        }
        bool OtherLive(JsonElement source) =>
            source.Str("sourceId") is { Length: > 0 } id && id != liveId ||
            source.Str("liveId") is { Length: > 0 } secondary && secondary != liveId;

        var kind = Field("messageType", "msgType", "type").ToUpperInvariant();
        if (kind.StartsWith("BARRAGE_", StringComparison.Ordinal) || plain && kind is "" or "TEXT")
        {
            var target = Field("sourceId");
            if (target.Length == 0) target = Field("liveId");
            if (target.Length != 0 && target != liveId) return default;
        }
        else if (OtherLive(attachment) || OtherLive(outer) || OtherLive(inner)) return default;
        var user = Details("user");
        var nick = user.Str("nickName", "nickname", "userName");
        if (nick.Length == 0) nick = fields.Text(7);
        if (kind == "LIVEUPDATE")
        {
            var metrics = Details("liveUpdateInfo", "liveUpdate");
            if (OtherLive(metrics)) return default;
            return new(GiftTotal:CountOf(metrics.Str("allMoney")),Leaders:ParseLeaders(metrics.At("topList")));
        }
        if (kind == "CLOSELIVE") return new(Stop: Ui.L("本场直播已结束。"));
        if (kind == "DISABLE_SPEAK")
        {
            string targetId = Field("targetId", "target_id");
            if (targetId.Length > 0 && targetId != accountId) return default;
            var action = Field("opType", "op_type");
            if (action == "3") return targetId.Length > 0 ? new(Stop: Ui.L("当前账号已被移出直播间。")) : default;
            var actor = Field("operatorType", "operator_type");
            if (actor == "2")
            {
                if (hostId.Length == 0 || Field("operatorId", "operator_id") != hostId) return default;
            }
            else if (actor is not ("" or "1")) return default;
            return new(Stop: Ui.L("当前账号的互动权限已变更。"));
        }

        string text;
        GiftNotice? notice = null;
        string? icon=null;
        long price=0;
        bool isGift = kind.StartsWith("GIFT_", StringComparison.Ordinal) || kind.StartsWith("PRESENT_", StringComparison.Ordinal);
        if (isGift)
        {
            var gift = Details("giftInfo", "presentInfo", "present", "gift");
            var product=Nested(gift,"gift");
            static string ImageOf(JsonElement value) => value.Str("picPath","giftPic","giftPicPath","giftImage","image","img","pic","icon");
            string picture=ImageOf(gift);
            if (picture.Length==0) picture=ImageOf(product);
            if (Uri.TryCreate(Images.Normalize(picture),UriKind.Absolute,out var address) && AttachmentHttp.Trusted(address))
                icon=address.AbsoluteUri;
            price=Math.Clamp(Math.Max(gift.Num("money"),product.Num("money")),0,100000000);
            var name = gift.Str("giftName", "presentName", "name");
            if (name.Length == 0) name = Field("giftName", "presentName");
            if (name.Length == 0) name = Nested(gift, "gift").Str("name");
            var count = gift.Str("giftNum", "presentNum", "count", "num");
            if (count.Length == 0) count = Field("giftNum", "presentNum", "count", "num");
            string item = Shorten(name.Length == 0 ? Ui.L("礼物") : name, 30);
            string amount = Shorten(count == "" ? "1" : count, 8);
            text = english ? $"Sent {item} × {amount}" : $"送出 {item} × {amount}";
            notice = GiftNotice.From(kind, user.Str("userId", "id"), item, amount, gift, inner,
                outer.ValueKind == JsonValueKind.Object ? outer : attachment);
        }
        else if ((plain || kind.StartsWith("BARRAGE_", StringComparison.Ordinal)) &&
                 !kind.StartsWith("BARRAGE_NOTIFY", StringComparison.Ordinal))
        {
            text = Field("text");
            if (text.Length == 0) text = fields.Text(plain ? 3 : 13);
        }
        else return default;
        var body = Shorten(text, 180);
        return body.Length == 0 ? default : new(Shorten(nick, 25), body, isGift, SenderId: user.Str("userId", "id"), Gift: notice, GiftIcon:icon, UnitPrice:price);
    }

    // UI sends and network pushes enter this tracker while holding the same queue lock.
    // A 13/6 success is sufficient for local display. A 13/7 echo may precede it or never arrive.
    internal sealed class Deliveries
    {
        private readonly GiftDeliveries _gifts = new();
        private readonly HashSet<string> _seen = [];
        private readonly Queue<string> _recent = new();
        private readonly List<(string Local, string Server, string Text, long Until)> _echoes = [];

        internal bool Accept(string id, Message line, string owner, long now)
        {
            if (id == "0") id = "";
            if (id.Length is > 0 and <= 128)
            {
                if (!_seen.Add(id)) return false;
                _recent.Enqueue(id);
                if (_recent.Count > 1024) _seen.Remove(_recent.Dequeue());
            }
            if (line.IsGift) return line.Gift == null || _gifts.Accept(line.Gift, id, now);
            if (line.Body == null) return true;
            for (int i = _echoes.Count - 1; i >= 0; --i)
            {
                var sent = _echoes[i];
                if (now >= sent.Until) { _echoes.RemoveAt(i); continue; }
                if (id == sent.Local || id == sent.Server || owner.Length > 0 && owner == line.SenderId && sent.Text == line.Body)
                {
                    _echoes.RemoveAt(i);
                    return false;
                }
            }
            return true;
        }

        internal bool Confirm(string localId, byte[] receipt, string text, long now)
        {
            string serverId = localId;
            if (receipt.Length is > 0 and <= 65536)
            {
                try
                {
                    if (NimWire.Decode(receipt).Text(1) is { Length: > 0 and <= 128 } value) serverId = value;
                }
                catch (InvalidDataException) { /* The successful response code is authoritative. */ }
            }
            if (_seen.Contains(localId) || _seen.Contains(serverId)) return false;
            _echoes.RemoveAll(x => now >= x.Until);
            _echoes.Add((localId, serverId, text, now + 10_000));
            return true;
        }
    }

    private void Receive(NimSession session, NimPacket packet, CancellationToken ct)
    {
        if (ct.IsCancellationRequested) return;
        if (packet.Status is 302 or 403 or 417 or 422)
        {
            lock (_queued)
                if (!ct.IsCancellationRequested) _stopReason = Ui.L("当前账号的互动权限已变更。");
            return;
        }
        if (packet is not { Service: 13, Command: 7, Status: 200 } ||
            packet.Body.Length is 0 or > 256 * 1024) return;
        try
        {
            var fields = NimWire.Decode(packet.Body);
            string id = fields.Text(1);
            if (id.Length is > 0 and <= 128 && fields.Text(38) == "1") _ = Acknowledge(session, id, _room, ct);
            var parsed = Parse(fields, _live.Id, _account.Id, _live.HostId, Appearance.English);
            lock (_queued)
            {
                if (ct.IsCancellationRequested) return;
                if (!_deliveries.Accept(id, parsed, _account.Id, Environment.TickCount64)) return;
                if (parsed.GiftTotal!=null) _giftTotal=parsed.GiftTotal;
                if (parsed.Leaders!=null) _pendingLeaders=parsed.Leaders;
                if (parsed.Stop != null) _stopReason = parsed.Stop;
                if (parsed.Body != null)
                {
                    if (!parsed.IsGift) CommentCapture.Receive(_live.RecordingKey,parsed.Body);
                    _queued.Enqueue(parsed);
                    while (_queued.Count > 64) _queued.Dequeue();
                }
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException) { }
    }

    private static async Task Acknowledge(NimSession session, string id, string room, CancellationToken ct)
    {
        try { await session.SendAsync(13, 35, NimWire.Encode((1, id), (2, room)), ct); }
        catch (Exception e) when (e is not OutOfMemoryException) { /* Session completion handles disconnects. */ }
    }

    // Called on the UI thread only. Never invoke player code while holding the receive lock.
    private void Flush(string? status = null)
    {
        string? stop;
        long? amount;
        Contributor[]? leaders;
        Message[] batch;
        lock (_queued)
        {
            stop = _stopReason;
            amount=_giftTotal;
            leaders=_pendingLeaders;
            _giftTotal=null;
            _pendingLeaders=null;
            batch = _disposed || _queued.Count == 0 ? [] : _queued.ToArray();
            _queued.Clear();
        }
        if (!_disposed && stop==null) ApplyLiveUpdate(amount,leaders);
        if (stop != null && !_blocked && !_disposed)
        {
            _blocked = true;
            _retry.IsVisible = false;
            Stop();
            status = stop;
        }
        if (status != null)
        {
            _indicator.Background = CanSend ? Connected : _blocked || _disposed || _retry.IsVisible ? Stopped : Violet;
            _status.Text = status;
            ToolTip.SetTip(_status, status);
            ToolTip.SetTip(_indicator, status);
            StatusChanged?.Invoke(status);
        }
        foreach (var line in batch)
        {
            if (_disposed) return;
            // Convert labels after echo detection. Both the side panel and the
            // overlay consume the same display text, without altering the wire data.
            var display = !line.IsGift && line.Body is { } body
                ? line with { Body = PocketEmoji.Render(body) } : line;
            _history.Enqueue(display);
            if (_history.Count > HistoryLimit) _history.Dequeue();
            _unrendered = Math.Min(999, _unrendered + 1);
            LineArrived?.Invoke(display);
        }
        if (batch.Length > 0) RenderMessages();
    }

    private static Control CreateRow(Message message)
    {
        var text = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 21, Foreground = TextColor,
            Margin = new Thickness(2, 0), Inlines = new InlineCollection()
        };
        if (message.Sender is { Length: > 0 } name)
            text.Inlines!.Add(new Run(name + "  ") { Foreground = NameColor, FontWeight = FontWeight.SemiBold });
        text.Inlines!.Add(new Run(message.Body!) { Foreground = message.IsGift ? GiftColor : TextColor });
        if (!message.IsGift) return text;
        var row = Row("Auto,*", Symbol(Glyph.Gift, 16, GiftColor, true), text);
        row.ColumnSpacing = 6;
        return new Border
        {
            Background = GiftSurface, CornerRadius = new CornerRadius(9),
            Padding = new Thickness(9, 6), Child = row
        };
    }

    private bool AtBottom => _scroll.Extent.Height - _scroll.Offset.Y - _scroll.Viewport.Height < 18;

    private void ScrollChanged(object? sender, ScrollChangedEventArgs args)
    {
        if (_disposed || !IsEffectivelyVisible) return;
        if (AtBottom && _paused) Resume();
        else if (!AtBottom && args.OffsetDelta.Y < 0 && args.ExtentDelta.Y == 0) _paused = true;
    }

    private void Resume()
    {
        _paused = false;
        _latest.IsVisible = false;
        if (_unrendered > 0) RenderMessages();
        else _scroll.ScrollToEnd();
    }

    private void RenderMessages()
    {
        if (_disposed || _rankScroll.IsVisible || _unrendered == 0 || !IsEffectivelyVisible || _host == null) return;
        if (_paused)
        {
            _latest.Content = Appearance.English ? $"↓  {_unrendered} new" : $"↓  {_unrendered} 条新消息";
            _latest.IsVisible = true;
            return;
        }
        var rows = _conversation.Children;
        var keep = Math.Max(0, _history.Count - _unrendered);
        if (rows.Count > keep) rows.RemoveRange(0, rows.Count - keep);
        foreach (var message in _history.Skip(keep)) rows.Add(CreateRow(message));
        _unrendered = 0;
        _empty.IsVisible = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (!_disposed && !_paused && IsEffectivelyVisible) _scroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    // The member's message board is a different channel from the live chatroom.
    // A closed board can resolve to a USER_LIVE channel whose sendText flag is unrelated.
    internal static bool? MemberPermission(JsonElement info)
    {
        if (info.At("channelInfo").Str("hasMsgBoard") is "0" or "false") return null;
        return info.At("userFunction").At("sendText").ValueKind switch
        {
            JsonValueKind.False => false,
            JsonValueKind.True => true,
            _ => null
        };
    }

    private async Task CheckMemberPermissionAsync(CancellationToken ct)
    {
        if (Environment.TickCount64 >= _permissionsUntil)
        {
            bool? allowed = null;
            try
            {
                if (_memberChannel.Length == 0)
                {
                    var jump = await _account.Request("/im/api/v1/im/server/jump", new()
                    {
                        ["starId"] = Account.ApiId(_live.HostId), ["targetType"] = 1
                    }, ct);
                    if (LiveAccount.ValidId(jump.Str("channelId"))) _memberChannel = jump.Str("channelId");
                }
                if (_memberChannel.Length > 0)
                {
                    var info = await _account.Request("/im/api/v1/im/team/room/info", new() { ["channelId"] = _memberChannel }, ct);
                    allowed = MemberPermission(info);
                }
            }
            catch (PocketException ex) when (ex.Status == 404)
            {
                // A member may not have a board. The account and live service still enforce permission.
                _memberChannel = "";
            }
            _memberSendText = allowed;
            _permissionsUntil = Environment.TickCount64 + 30_000;
        }
        if (_memberSendText == false) throw new InvalidOperationException(Ui.L("当前成员房间已限制发言，暂时不能发送弹幕。"));
    }

    internal static byte[] BuildBarrage(string uuid, string room, string live, string account, string key,
        string owner, string nickname, JsonElement user, string text)
    {
        if (!LiveAccount.ValidId(room) || !LiveAccount.ValidId(live) || string.IsNullOrWhiteSpace(account) ||
            string.IsNullOrWhiteSpace(uuid)) throw new InvalidOperationException(Ui.L("互动连接信息不完整，请重新连接。"));
        LiveAccount.RequirePermission(user, owner, true);
        text = text.Trim();
        if (text.Length is 0 or > 100) throw new InvalidOperationException(Ui.L("请输入 1–100 个字。"));
        var custom = new JsonObject
        {
            ["messageType"] = "BARRAGE_NORMAL", ["module"] = "live", ["text"] = text, ["roomId"] = room,
            ["sourceId"] = live, ["fromApp"] = "201811", ["sessionRole"] = 0, ["bubbleId"] = "0", ["inTop"] = false,
            ["config"] = new JsonObject
            {
                ["build"] = "181022", ["mobileOperators"] = "", ["phoneName"] = "23013RK75C",
                ["phoneSystemVersion"] = "14", ["version"] = "7.1.44"
            },
            ["user"] = new JsonObject
            {
                ["userId"] = Account.ApiId(owner), ["nickName"] = nickname, ["avatar"] = user.Str("avatar", "userAvatar"),
                ["level"] = user.Num("level"), ["roleId"] = user.Num("roleId"), ["vip"] = user.At("vip").ValueKind == JsonValueKind.True,
                ["pfUrl"] = user.Str("pfUrl"), ["teamLogo"] = user.Str("teamLogo"),
                ["badge"] = new JsonArray(user.At("badge").Items().Select(x => (JsonNode?)x.Str()).ToArray())
            },
            // klbrmk is an optional per-session suffix, independent of authenticated IM credentials.
            ["md5"] = Convert.ToHexStringLower(MD5.HashData(Encoding.UTF8.GetBytes(uuid + account + key)))
        };
        var filter = new JsonObject { ["type"] = "1", ["data"] = text };
        return NimWire.Encode((1, uuid), (2, 0), (3, text), (4, custom.ToJsonString()),
            (10, 1), (11, filter.ToJsonString()));
    }

    private async void Send()
    {
        if (_session == null || _attempt == null || !_send.IsEnabled || !CanSend || _sending) return;
        string text = (_input.Text ?? "").Trim();
        if (text.Length is 0 or > 100) { Info(Ui.L("请输入 1–100 个字。")); return; }
        if (Environment.TickCount64 - _lastMessage < 1500) { Info(Ui.L("请稍后再发送。")); return; }
        _send.IsEnabled = false;
        _sending = true;
        var session = _session;
        var ct = _attempt.Token;
        bool submitted = false;
        try
        {
            Info(Ui.L("正在核对发言权限…"));
            var user = await _account.Profile(true, ct);
            await CheckMemberPermissionAsync(ct);
            if (session != _session || ct.IsCancellationRequested || !CanSend) return;
            var uuid = Guid.NewGuid().ToString();
            var payload = BuildBarrage(uuid, _room, _live.Id, _accid, _account.ImKey, _account.Id, _account.Name, user, text);
            Info(Ui.L("正在发送弹幕…"));
            Task<byte[]> response;
            lock (_queued)
            {
                if (!CanSend) return;
                _lastMessage = Environment.TickCount64;
                submitted = true;
                response = session.RequestAsync(13, 6, payload, ct);
            }
            var receipt = await response;
            if (session != _session || ct.IsCancellationRequested) return;
            _account.EnsureCurrent();
            lock (_queued)
            {
                if (_deliveries.Confirm(uuid, receipt, text, Environment.TickCount64))
                    _queued.Enqueue(new Message(_account.Name, text, SenderId: _account.Id));
            }
            if ((_input.Text ?? "").Trim() == text) _input.Text = "";
            SelectRank(false);
            Info(Ui.L("弹幕已发送"));
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested && e is NimException { Status: 302 or 403 or 417 or 422 })
            {
                _stopReason = Ui.L("当前账号的互动权限已变更。");
                Flush();
            }
            else if (!ct.IsCancellationRequested && session == _session)
                Info(e is InvalidOperationException or PocketException or NimException ? e.Message :
                    submitted ? Ui.L("发送状态不明，请核对后再试。") : Ui.L("无法确认发言权限，弹幕未发送。"));
        }
        finally
        {
            _sending = false;
            UpdateSend();
        }
    }
}
