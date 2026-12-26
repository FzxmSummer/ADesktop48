using System.ComponentModel;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Desktop48.Members;

namespace Desktop48.Social;

internal sealed class RoomIdentity
{
    public string Team { get; }
    public string Detail { get; }
    public bool HasTeam => Team.Length > 0;
    private readonly Color dayInk, nightInk;
    public SolidColorBrush Ink { get; }
    public SolidColorBrush TeamBrush { get; }
    public SolidColorBrush PortraitRing => HasTeam ? TeamBrush : Outline;
    public SolidColorBrush Tint { get; }
    public SolidColorBrush Outline { get; }
    public LinearGradientBrush Wash { get; }

    internal RoomIdentity(Member? member)
    {
        Detail = member?.TeamLine ?? "";
        string label = member?.Team.Trim() ?? "";
        Team = label.StartsWith("TEAM", StringComparison.OrdinalIgnoreCase) ? label[4..].Trim() : label;
        // As in TeamBadge.vue, use the directory's teamInfo color and brand fallback.
        string hex = MemberDirectory.NormalizeTeamColor(member?.TeamColor);
        if (hex.Length == 0 || !Color.TryParse("#" + hex, out var color))
            color = Color.FromRgb(109, 90, 224);
        Color Alpha(byte alpha) => Color.FromArgb(alpha, color.R, color.G, color.B);
        TeamBrush = new(color);
        Tint = new(Alpha(31));    // 12% fill
        Outline = new(Alpha(77)); // 30% stroke
        // One gradient per team, shared by all rows. The avatar ring uses the exact solid hue.
        Wash = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0.5, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0.5, RelativeUnit.Relative),
            GradientStops = new GradientStops
            {
                new(Alpha(HasTeam ? (byte)42 : (byte)20), 0),
                new(Alpha(HasTeam ? (byte)16 : (byte)10), 0.52),
                new(Alpha(7), 1)
            }
        };
        // Only text needs a contrast adjustment against pale or dark backgrounds.
        double luma = 0.21 * color.R + 0.72 * color.G + 0.07 * color.B;
        double k = Math.Min(1, 105 / Math.Max(luma, 1));
        dayInk = Color.FromRgb((byte)(color.R * k), (byte)(color.G * k), (byte)(color.B * k));
        double mix = Math.Clamp((191 - luma) / Math.Max(255 - luma, 1), 0, 1);
        byte Lift(byte channel) => (byte)Math.Round(channel + (255 - channel) * mix);
        nightInk = Color.FromRgb(Lift(color.R), Lift(color.G), Lift(color.B));
        Ink = new SolidColorBrush(Appearance.Dark ? nightInk : dayInk);
    }

    internal static readonly RoomIdentity Default = new(null);
    internal void ApplyTheme() => Ink.Color = Appearance.Dark ? nightInk : dayInk;
}

public partial class RoomsView
{
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        People.Classes.Set("motion", MainWindow.MotionAllowed());
        Appearance.Changed += UpdateTeamColors;
        UpdateTeamColors();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Appearance.Changed -= UpdateTeamColors;
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateTeamColors()
    {
        RoomIdentity.Default.ApplyTheme();
        foreach (var identity in identities.Values) identity.ApplyTheme();
    }
}

internal sealed class RoomEntry(Peer peer, RoomIdentity identity, bool pinned, bool room) : INotifyPropertyChanged
{
    private static readonly PropertyChangedEventArgs PeerChanged = new(nameof(Peer));
    private static readonly PropertyChangedEventArgs PreviewChanged = new(nameof(Preview));
    public event PropertyChangedEventHandler? PropertyChanged;
    public Peer Peer { get; private set; } = peer;
    public RoomIdentity Identity { get; } = identity;
    public bool Pinned { get; } = pinned;
    public bool Room { get; } = room;
    public bool OnMic { get; private set; }
    internal void SetMic(bool value)
    {
        if (!Room || OnMic==value) return;
        OnMic=value;
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(OnMic)));
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(Hint)));
    }
    public bool IsLive { get; private set; }
    internal void SetLive(bool value)
    {
        if (!Room || IsLive==value) return;
        IsLive=value;
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(nameof(IsLive)));
    }
    // Room icons belong to the chat server. The directory still supplies the
    // official portrait for the member profile and never fills this slot.
    public string SidebarAvatar { get; private set; } = room ? "" : peer.Avatar;
    internal void SetRoomAvatar(string url)
    {
        if (!Room || SidebarAvatar == url) return;
        SidebarAvatar = url;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SidebarAvatar)));
    }

    // Keep the list container, focus and decoded avatar when only the message changes.
    internal void Update(Peer next)
    {
        if (Peer.Id != next.Id || Peer.UserId != next.UserId) return;
        bool previewChanged = Peer.Preview != next.Preview;
        if (!previewChanged && Peer.Unread == next.Unread && Peer.Updated == next.Updated) return;
        Peer = next;
        if (previewChanged) Preview = FormatPreview(next.Preview);
        PropertyChanged?.Invoke(this, PeerChanged);
        if (previewChanged) PropertyChanged?.Invoke(this, PreviewChanged);
    }

    public string PinLabel => Pinned ? Ui.L("取消置顶") : Ui.L("置顶房间");
    public string Hint => !Room ? Peer.Name : OnMic ? $"{Peer.Name}  ·  {Ui.L("上麦中")}" : Appearance.English
        ? $"{Peer.Name}  {Identity.Detail}\nRight-click to {PinLabel.ToLowerInvariant()}"
        : $"{Peer.Name}  {Identity.Detail}\n右键{PinLabel}";
    public string Preview { get; private set; } = FormatPreview(peer.Preview);
    private static string FormatPreview(string text) => string.IsNullOrWhiteSpace(text) ? Ui.L("暂无消息") :
        PocketEmoji.Render(text.Replace('\r', ' ').Replace('\n', ' ').Trim());
}

/// <summary>Derived once per inserted message. Only its immediate successor can need regrouping.</summary>
internal sealed partial class RoomLine
{
    private static IBrush Gradient(string first, string last) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(1, 0.7, RelativeUnit.Relative),
        GradientStops = new GradientStops { new(Color.Parse(first), 0), new(Color.Parse(last), 1) }
    };
    private static readonly IBrush OwnBrush = Gradient("#6247CF", "#5043B8");
    private static readonly IBrush HostRing = Brush.Parse("#28AD93");
    private static readonly IBrush Gold = Brush.Parse("#875008");
    private static readonly IBrush GoldTint = Brush.Parse("#FFEED4");
    private static readonly IBrush Blue = Brush.Parse("#215D96");
    private static readonly IBrush BlueTint = Brush.Parse("#DBF1FF");
    public ChatMessage Message { get; }
    public string DisplayBody { get; }
    public string DisplayQuote { get; }
    public string DisplayPreview => Message.HasBody ? DisplayBody : Message.Preview;
    public bool Own { get; }
    public bool Host { get; }
    public bool CanReply { get; }
    public string Clock { get; }
    public string Divider { get; }
    public bool ShowDivider => Divider != "";
    public bool ShowHeader { get; }
    public HorizontalAlignment Side => Own ? HorizontalAlignment.Right : HorizontalAlignment.Left;
    public int AvatarColumn => Own ? 2 : 0;
    public int ActionColumn => Own ? 0 : 2;
    public CornerRadius Radius => Own ? new(14, 4, 14, 14) : new(4, 14, 14, 14);
    // A bubble ID is not an image URL. Offer a local palette instead of guessing remote asset paths.
    public IBrush Bubble => Own ? OwnBrush : Host ? Skin.ChatHost :
        Message.BubbleId > 0 ? Skin.ChatSpecial((int)(Message.BubbleId % 4)) : Skin.ChatPeer;
    public IBrush Ink => Own ? Brushes.White : Skin.Ink;
    public IBrush LevelColor => Message.Level >= 10 ? Gold : Blue;
    public IBrush LevelTint => Message.Level >= 10 ? GoldTint : BlueTint;
    public IBrush Ring => Message.HasLevel ? LevelColor : Host ? HostRing :
        Own ? Skin.Accent : Message.Vip ? Gold : Skin.CardLine;
    private static readonly IBrush HostFill = Brush.Parse("#2300BD93");
    private static readonly IBrush VipFill = Brush.Parse("#25F99400");
    public IBrush AvatarFill => Host ? HostFill : Message.Vip ? VipFill : Skin.Soft;
    public string Role => Own ? Ui.L("我") : Host ? Ui.L("房主") : Message.IsMember ? (Appearance.English ? "Member" : "成员") : "";
    public bool ShowRole => Role != "";
    public string Avatar { get; }
    public bool HasBubble => Message.HasBody || Message.Voice != null;
    public string DisplayName => Message.Sender;

    internal RoomLine(ChatMessage message, ChatMessage? previous, string? self, string? host, bool allowReplies,
        string? fallbackAvatar = null)
    {
        Message = message;
        DisplayBody = message.Gift == null ? PocketEmoji.Render(message.Body) : message.Body;
        DisplayQuote = PocketEmoji.Render(message.Quote);
        Avatar = message.Avatar.Length > 0 ? message.Avatar : fallbackAvatar ?? "";
        Own = !string.IsNullOrEmpty(self) && self == message.SenderId;
        Host = !Own && !string.IsNullOrEmpty(host) && host == message.SenderId;
        CanReply = allowReplies && !Own && message.Id.Length > 0 && !message.Id.Contains(':');
        var time = Local(message.Time);
        var before = Local(previous?.Time ?? 0);
        Divider = Ui.L(DividerText(time, before, DateTime.Today));
        Clock = time?.ToString("HH:mm") ?? "";
        ShowHeader = previous == null || ShowDivider || message.SenderId.Length == 0 ||
            message.SenderId != previous.SenderId || time == null || before == null ||
            (time - before)?.TotalSeconds >= 90;
    }

    private static DateTime? Local(long value) => value is <= 0 or > 253402300799999 ? null :
        DateTimeOffset.FromUnixTimeMilliseconds(value < 10_000_000_000 ? value * 1000 : value).LocalDateTime;

    internal static string DividerText(DateTime? at, DateTime? before, DateTime today)
    {
        if (at is not { } now) return "";
        if (before is { } last && last.Date == now.Date)
            return now - last > TimeSpan.FromMinutes(5) ? now.ToString("HH:mm") : "";
        if (now.Date == today) return "今天";
        if (now.Date == today.AddDays(-1)) return "昨天";
        if (Appearance.English)
            return now.ToString(now.Year == today.Year ? "MMM d" : "MMM d, yyyy", System.Globalization.CultureInfo.InvariantCulture);
        return now.ToString(now.Year == today.Year ? "M月d日" : "yyyy年M月d日");
    }
}
