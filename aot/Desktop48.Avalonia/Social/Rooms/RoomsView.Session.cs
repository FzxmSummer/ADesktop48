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

public partial class RoomsView : UserControl
{
    private readonly bool direct;
    private string? requestedUser;
    private readonly DispatcherTimer poll = new();
    private readonly DispatcherTimer searchDelay = new() { Interval = TimeSpan.FromMilliseconds(110) };
    private readonly List<Peer> peers = [];
    private readonly ObservableCollection<RoomEntry> displayed = [];
    private bool sortOnPreview;
    private readonly MessageRows messages = [];
    private readonly Dictionary<string, Member> directoryById = [];
    private IReadOnlyList<Member>? directorySource;
    private readonly Dictionary<(string Group, string Team, string Color), RoomIdentity> identities = [];
    private RoomPins pins = new();
    private static bool Sample => StartupProbe.Active && !StartupProbe.Preview;
    private readonly HashSet<string> messageIds = [];
    private readonly HashSet<ulong> serverIds = [];
    private CancellationTokenSource? listSource, channelSource, threadSource, chatSource;
    private Peer? active, resume;
    private string? owner;
    private RoomChannel? room;
    private RoomChat? chat;
    private string? chatChannel;
    private ChatMessage? reply;
    private PendingDraft? pending;
    internal sealed record PendingDraft(string Id, string OwnerId, string Text, string? ReplyId)
    {
        internal bool Matches(ChatMessage row) => row.Id == Id && row.SenderId == OwnerId;
        internal bool Unedited(string? draft, ChatMessage? quote) => Text == draft && ReplyId == quote?.Id;
    }
    private long older, morePeers;
    private bool binding, reading, nearBottom = true, mounted, sending;
    private bool ActiveWindow => mounted && IsEffectivelyVisible && !PhotoPanel.IsVisible &&
        TopLevel.GetTopLevel(this) is Window { IsActive:true, IsVisible:true, WindowState:not WindowState.Minimized };
    private bool FollowingLive => Date.SelectedDate == null && Scope.SelectedIndex != (int)MessageScope.Essence;

    public RoomsView() : this(false) { }

    public RoomsView(bool messages, string? userId = null)
    {
        direct = messages;
        requestedUser = userId;
        owner = CurrentOwner();
        InitializeComponent();
        // TextBox consumes Enter in its built-in multi-line handler. Route the shortcut first.
        Draft.AddHandler(KeyDownEvent, DraftKey, RoutingStrategies.Tunnel);
        ChannelSlot.IsVisible = Ask.IsVisible = Gift.IsVisible = !direct;
        if (!direct)
        {
            ConfigureChannels();
            ConfigureAlbum();
            ConfigureMicVolume();
            PhotoPanel.PropertyChanged += (_,e) =>
            {
                if (mounted && e.Property==IsVisibleProperty) VisibilityChanged(null,EventArgs.Empty);
            };
            DetailsScroll.ScrollChanged += (_, _) => UpdateAlbumViewport();
            Gallery.SizeChanged += (_, _) => UpdateAlbumViewport();
        }
        AskLabel.Text = Appearance.English ? "Ask" : "翻牌";
        if (direct) ConfigureQuestions();
        else Draft.InnerRightContent=EmojiPicker.Create(Draft, inline:true);
        // Keep the baseline height fixed even when a translated placeholder would wrap.
        Draft.Height = 40;
        Draft.TextChanged += (_, _) => Draft.Height = string.IsNullOrEmpty(Draft.Text) ? 40 : double.NaN;
        Feed.ItemsSource = this.messages;
        People.ItemsSource = displayed;
        AutomationProperties.SetLiveSetting(ListLoading, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(ThreadLoading, AutomationLiveSetting.Polite);
        AutomationProperties.SetName(ListLoading, direct ? Ui.L("正在载入会话…") : Ui.L("正在载入成员…"));
        AutomationProperties.SetName(ThreadLoading, Ui.L("正在获取消息…"));
        // A delayed initial preview must never move the row the user is about to choose.
        People.AddHandler(PointerPressedEvent, (_, _) => sortOnPreview = false, RoutingStrategies.Tunnel);
        People.AddHandler(PointerWheelChangedEvent, (_, _) => sortOnPreview = false, RoutingStrategies.Tunnel);
        People.AddHandler(KeyDownEvent, (_, _) => sortOnPreview = false, RoutingStrategies.Tunnel);
        PageName.Text = direct ? Ui.L("消息中心") : Ui.L("成员房间");
        Search.PlaceholderText = direct ? Ui.L("搜索会话") : Ui.L("搜索成员、昵称或拼音");
        Symbol.Icon = direct ? FluentIcons.Common.Icon.Mail : FluentIcons.Common.Icon.ChatMultiple;
        Date.DisplayDateEnd = DateTime.Today;
        Scope.SelectedIndex = 0;
        ScopeBox.IsVisible = Date.IsVisible = PinHead.IsVisible = ConnectionDot.IsVisible = !direct;
        SizeChanged += (_, _) => FitDetails();
        ConfigureFeedScroll();
        FitDetails();
        poll.Interval = TimeSpan.FromSeconds(direct ? 25 : 8);
        poll.Tick += Poll;
        searchDelay.Tick += (_, _) =>
        {
            searchDelay.Stop();
            if (mounted && peers.Count != 0) ApplySearch();
        };
        KeyDown += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F && !PhotoPanel.IsVisible)
            {
                Search.Focus();
                Search.SelectAll();
                e.Handled = true;
                return;
            }
            if (!PhotoPanel.IsVisible) return;
            if (e.Key == Key.Escape) HidePhoto();
            else if (e.Key is Key.Left or Key.Right) MovePhoto(e.Key == Key.Right ? 1 : -1);
            else return;
            e.Handled = true;
        };
        AttachedToVisualTree += (_, _) => SetPageActive(true);
        DetachedFromVisualTree += (_, _) => SetPageActive(false);
    }

    internal void SetPageActive(bool active)
    {
        if (mounted == active) return;
        mounted = active;
        SetLivePage(active);
        SetMicPage(active);
        if (active)
        {
            if (!SameSession) ForgetNavigation();
            Account.Changed += Changed;
            SocialUnread.Previews += ReceivePreviews;
            SocialUnread.Conversations += ReceiveDirect;
            SocialUnread.Changed += CountsChanged;
            if (suspended) ResumeRooms();
            else Reload();
        }
        else
        {
            Entrance.Settle(People);
            VoicePlayback.Deactivate();
            searchDelay.Stop();
            Account.Changed -= Changed;
            SocialUnread.Previews -= ReceivePreviews;
            SocialUnread.Conversations -= ReceiveDirect;
            SocialUnread.Changed -= CountsChanged;
            Cancel(ref listSource);
            ListLoading.IsVisible = false;
            if (!direct && peers.Count != 0 && SameSession)
            {
                SuspendRooms();
                return;
            }
            // Private conversations do not enter the room cache.
            if (this.active != null) resume = this.active with { Preview = "", Unread = 0 };
            ResetThread();
            peers.Clear();
            directoryById.Clear();
            displayed.Clear();
            recent.Clear();
            Title.Text = ListNote.Text = "";
        }
    }

    internal void SelectMember(string userId)
    {
        if (direct || string.IsNullOrWhiteSpace(userId) || owner != CurrentOwner() ||
            (!Sample && MemberFlags.IsBlocked(userId))) return;
        requestedUser = userId;
        resume = null;
        if (!mounted || peers.Count == 0) return;
        sortOnPreview = false;
        if (peers.FirstOrDefault(p => p.UserId == userId) is not { } peer) return;
        Search.Clear();
        if (active?.Id != peer.Id) ShowPeer(peer);
        ApplySearch();
        if (People.SelectedItem is RoomEntry selected) People.ScrollIntoView(selected);
    }

    private static void Cancel(ref CancellationTokenSource? source)
    {
        var old = source;
        source = null;
        old?.Cancel();
        old?.Dispose();
    }

    private void ResetThread(bool switching = false)
    {
        ResetMicHeader();
        ResetDetails();
        poll.Stop();
        Cancel(ref channelSource);
        Cancel(ref threadSource);
        StopChat();
        active = null;
        room = null;
        SetImage(HeadAvatar, null, 96);
        SetImage(DetailAvatar, null, 160);
        HeadInitial.Text = DetailInitial.Text = DetailName.Text = DetailTeam.Text = "";
        ConnectionDot.Fill = Avalonia.Media.Brushes.Silver;
        binding = true;
        Date.SelectedDate = null;
        ResetChannels();
        binding = false;
        bool guest = !Sample && Account.Token.Length == 0;
        if (!switching || guest)
        {
            ClearMessages();
            Thread.IsVisible = false;
            Welcome.IsVisible = true;
        }
        Login.IsVisible = guest;
        MarkAll.IsVisible = !guest;
        Search.IsEnabled = RefreshPeople.IsEnabled = !(guest && direct);
        Greeting.Text = guest
            ? direct ? Ui.L("登录后查看消息") : Ui.L("登录后进入房间")
            : direct ? Ui.L("选择一条会话") : Ui.L("选择一个房间");
        Instruction.Text = guest
            ? direct ? Ui.L("查看你的私信、语音和翻牌记录。") : Ui.L("查看成员发言和精华消息，参与房间里的交流。")
            : direct ? Ui.L("点击左侧会话，查看历史消息和翻牌记录。") : Ui.L("搜索成员或从左侧进入房间。右键可以置顶常看的房间。");
    }

    private void ClearMessages() => ResetMessages(null);

    private void ResetMessages(RecentRoom? saved)
    {
        VoicePlayback.Stop();
        ThreadLoading.IsVisible = false;
        InvalidateScroll();
        ClearUnreadAnchor();
        cachedMain = Sample ? null : saved?.Main;
        HidePhoto();
        messageIds.Clear();
        serverIds.Clear();
        roomGifts.Clear();
        if (saved!=null)
        {
            foreach (var line in saved.Rows)
            {
                var row=line.Message;
                messageIds.Add(row.Id);
                if (row.ServerMessageId>0) serverIds.Add(row.ServerMessageId);
                if (row.Gift!=null) roomGifts.Accept(row.Gift,row.Id,row.Time);
            }
        }
        messages.ReplacePage(saved?.Rows ?? []);
        if (saved==null || !Details.IsVisible) Gallery.Children.Clear();
        GalleryTitle.Text = Ui.L("房间相册");
        NoPhotos.IsVisible = true;
        if (Details.IsVisible && saved==null) RefreshGallery();
        ReleaseHistoryCapacity();
        EmptyThread.Text = "";
        older = saved?.Older ?? 0;
        Previous.IsEnabled = older>0;
        Progress.Text = saved==null ? "" : HistoryProgress();
        historyMisses = emptyHistoryPages = 0;
        historyFailed = false;
        reading = false;
        nearBottom = true;
        LatestLabel.Text = Ui.L("最新");
        Latest.Classes.Remove("highlight");
    }

    private static string? CurrentOwner() => Sample ? "9000" : Account.Token.Length == 0 ? "" :
        Account.UserId is "" or "0" ? null : Account.UserId;

    private void ForgetNavigation()
    {
        ResetMicSession();
        ClearRoomIcons();
        suspended = false;
        recent.Clear();
        login.SetTarget(Sample ? "" : Account.Token);
        owner = CurrentOwner();
        active = null;
        Title.Text = "";
        resume = null;
        requestedUser = null;
        binding = true;
        try
        {
            Search.Clear();
            Scope.SelectedIndex = 0;
        }
        finally { binding = false; }
    }

    private void Changed()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(Changed); return; }
        if (!mounted) return;
        ForgetNavigation();
        Reload();
    }

    private void Reload()
    {
        if (!mounted) return;
        Cancel(ref listSource);
        if (active != null && owner != null && owner == CurrentOwner())
            resume = active with { Preview = "", Unread = 0 };
        ResetThread();
        peers.Clear();
        recent.Clear();
        previewsAt = 0;
        sortOnPreview = !direct && !Sample;
        directorySource = null;
        directoryById.Clear();
        identities.Clear();
        CountLabel.Text = "";
        morePeers = 0;
        MorePeers.IsVisible = ListNote.IsVisible = false;
        displayed.Clear();
        ListLoading.IsVisible = false;
        EmptyList.IsVisible = true;
        ListNote.Text = "";
        if (Sample) { listSource = new(); LoadSample(); return; }
        if (StartupProbe.Active || direct && Account.Token.Length == 0)
        {
            EmptyList.Text = direct ? Ui.L("登录后显示会话列表") : Ui.L("暂无成员");
            return;
        }
        pins = new();
        listSource = new();
        EmptyList.IsVisible = false;
        ListLoading.IsVisible = true;
        _ = LoadListAsync(listSource.Token);
    }

    private int memberScope;
    private void ShowPeer(Peer peer)
    {
        if (active?.Official!=true) memberScope=Scope.SelectedIndex;
        int scope=peer.Official ? (int)MessageScope.All : memberScope;
        var saved=TakeRoom(peer,scope);
        RememberRoom();
        ResetThread(switching: true);
        binding=true;
        try { Scope.SelectedIndex=scope; }
        finally { binding=false; }
        active = peer;
        Ask.IsVisible=Gift.IsVisible=!direct && !peer.Official;
        if (!Sample && Account.Token.Length == 0)
        {
            Greeting.Text = peer.Name;
            Instruction.Text = Ui.L("登录口袋48 后，查看这位成员的房间消息和历史记录。");
            return;
        }
        Thread.IsVisible = true;
        Welcome.IsVisible = false;
        Title.Text = peer.Name;
        BeginThread(saved);
        Header(peer);
    }

    private void FilterChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!binding && active != null && (Sample || Account.Token.Length > 0)) BeginThread();
    }

    private long ThreadCursor() => Date.SelectedDate is { } date
        ? new DateTimeOffset(date.Date.AddDays(1)).ToUnixTimeMilliseconds() : 0;

    private void BeginThread(RecentRoom? saved = null)
    {
        if (!mounted || active == null || (!Sample && Account.Token.Length == 0)) return;
        poll.Stop();
        Cancel(ref threadSource);
        threadSource = new();
        ResetMessages(saved);
        if (!FollowingLive) StopChat();
        else UpdateComposer();
        bool cached = saved!=null;
        if (cached) QueueScroll();
        if (Sample) { SampleMessages(active, cached); return; }
        LiveStatus.Text = direct ? Ui.L("私信记录") : !FollowingLive ? Ui.L("历史消息") :
            Ui.L("正在连接实时消息…");
        if (cached) _ = RefreshVisibleRoomAsync(threadSource.Token);
        else _ = ReadAsync(ThreadCursor(), threadSource.Token, first: true);
    }

    private async Task LoadChannelsAsync(RoomChannel main, CancellationToken ct)
    {
        try
        {
            var options = await GetRoomChannelsAsync(main, ct);
            if (!ct.IsCancellationRequested && room == main && mounted) SetChannels(options);
        }
        catch (Exception) { /* Channel discovery is optional. */ }
    }

    private static string Error(Exception ex) => ex switch
    {
        PocketException { Status: 401003 or 401004 or 401005 } => Ui.L("登录已过期，请重新登录口袋48。"),
        PocketException { Status: 403 } => Ui.L("暂时没有查看此频道的权限。"),
        PocketException or NimException or InvalidOperationException when ex.Message.Length < 160 => ex.Message,
        _ => Ui.L("暂时无法连接，请检查网络后重试。")
    };

    private void OpenAttachment(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: RoomLine { Message: var row } }) return;
        e.Handled = true;
        if (row.Share is { } share) OpenRoomBroadcast(share.Target(row), share);
        else if (row.IsPhoto)
        {
            if (sender is Button button && button.GetVisualDescendants().OfType<RoomThumbnail>().FirstOrDefault() is { Source:null } thumbnail)
                SetImage(thumbnail,row.Picture,480);
            OpenChatPhoto(row);
        }
        else if (!StartupProbe.Active && row.HasVideo)
        {
            VoicePlayback.Stop();
            MediaHub.PlayRoomVideo($"{row.Sender} · {row.TimeLabel}", row.PlayUrl, row.Picture);
        }
    }
}
