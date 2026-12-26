using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Desktop48.Social;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal static class LivePlayback
{
    // The player can outlive the list, its cancellation token and even its login.
    // Keep only the original broadcast identity and a weak session reference.
    internal static Func<CancellationToken,Task<Uri?>> RefreshAddress(Broadcast item, WeakReference<string> login) =>
        async token =>
        {
            if (!login.TryGetTarget(out var original) || !ReferenceEquals(original,Social.Account.Token)) return null;
            var (url,_) = await FeedQuery.StreamAsync(item,token).ConfigureAwait(false);
            return !token.IsCancellationRequested && ReferenceEquals(original,Social.Account.Token) &&
                Uri.TryCreate(url,UriKind.Absolute,out var uri) && uri.Scheme is "https" or "http" &&
                uri.UserInfo.Length == 0 && uri.Host.Length > 0 ? uri : null;
        };

    internal static StreamSource? MemberSource(Broadcast item,string url,Func<CancellationToken,Task<Uri?>>? renew=null)
    {
        var source=StreamSource.FromNetwork(item.FullTitle,url,null,item.IsLive,Images.Normalize(item.Cover));
        return source==null ? null : source with
        {
            MemberLive=item, RenewAddress=renew, BroadcastKey=item.RecordingKey
        };
    }

    public static void Play(Broadcast item, string url, Func<CancellationToken,Task<Uri?>>? renew = null)
    {
        if (MemberSource(item,url,renew) is { } source) MediaHub.OpenPlayer(source);
    }

    public static void RoomGifts(Window owner, string channelId) =>
        Show(owner, new PurchaseTarget(PurchaseKind.Room, channelId, "", ""));

    public static void Question(Window owner, string memberId, string memberName,
        string? initialText = null, Action? submitted = null)
    {
        if (StartupProbe.Active) return;
        if (!LiveAccount.ValidId(memberId) || !long.TryParse(memberId, out _))
        {
            AppState.Notify(Ui.L("成员信息无效。"));
            return;
        }
        var draft = initialText?.Trim();
        if (draft is { Length: > 200 })
        {
            AppState.Notify(Appearance.English ? "Questions can contain up to 200 characters." : "翻牌提问最多 200 字。");
            return;
        }
        Show(owner, new PurchaseTarget(PurchaseKind.Question, "", memberId, memberName), draft, submitted);
    }

    public static void Gifts(Window owner, Broadcast item) =>
        Show(owner, new PurchaseTarget(PurchaseKind.Live, item.Id, item.HostId, item.Host));

    private static void Show(Window owner, PurchaseTarget target, string? initialText = null, Action? submitted = null)
    {
        // The preferences check must precede sign-in, balance and catalog requests.
        // A live player's dialog belongs to the player, even in full screen.
        if (target.Blocked)
        {
            _ = GiftNotice().ShowDialog(owner);
            return;
        }
        if (string.IsNullOrEmpty(Account.Token)) { AppState.SignIn(); return; }
        if (!LiveAccount.ValidId(Account.UserId)) { AppState.Notify(Ui.L("无法确认账号，请重新登录。")); return; }
        _ = new PurchaseWindow(target, initialText, submitted).ShowDialog(owner);
    }

    internal static Window GiftNotice()
    {
        var dialog = new Window
        {
            WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false,
            Title = Appearance.English ? "Gift sending is off" : "送礼功能已关闭",
            Width = Appearance.English ? 460 : 404, SizeToContent = SizeToContent.Height,
            CanResize = false, Background = Skin.Surface
        };
        var ok = ActionButton(Ui.L("确定"), dialog.Close);
        ok.Classes.Add("primary");
        ok.IsDefault = ok.IsCancel = true;
        ok.MinWidth = 80;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        var content = Rows("Auto,Auto", Row("Auto,*", Roundel(Glyph.Gift, 42),
            Paragraph(PlayerSettings.GiftDisabledMessage)), ok);
        content.Margin = new Thickness(22);
        dialog.Content = content;
        return dialog;
    }
}

internal enum PurchaseKind { Live, Room, Question }
internal sealed record PurchaseTarget(PurchaseKind Kind, string Id, string MemberId, string Name)
{
    internal bool Blocked => Kind != PurchaseKind.Question && !PlayerSettings.Current.AllowGiftSending;

    internal void EnsureAllowed()
    {
        if (Blocked) throw new InvalidOperationException(PlayerSettings.GiftDisabledMessage);
    }

    internal void EnsureAllowed(int revision)
    {
        EnsureAllowed();
        if (Kind != PurchaseKind.Question && revision != PlayerSettings.GiftPermissionRevision)
            throw new InvalidOperationException(Appearance.English
                ? "Gift settings changed. Please review your gift again."
                : "送礼设置已更改，请重新核对礼物。");
    }
}

/// <summary>Every interaction is tied to the same authenticated identity for its entire lifetime.</summary>
internal sealed class LiveAccount
{
    private readonly string _token = Account.Token;
    public string Id { get; } = Account.UserId;
    public string Name { get; } = Account.Name;
    public string ImKey { get { EnsureCurrent(); return Pocket.ImKeyFor(_token); } }
    public static bool ValidId(string value) => value.Length is > 0 and <= 32 && value[0] != '0' && value.All(char.IsAsciiDigit);

    public void EnsureCurrent()
    {
        if (_token.Length == 0 || Account.Token != _token || !ValidId(Id) || Id != Account.UserId)
            throw new InvalidOperationException(Ui.L("账号已变化，请重新打开互动面板。"));
    }

    public async Task<JsonElement> Request(string path, JsonObject body, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureCurrent();
        var result = await Pocket.PostVerifiedAsync(path, body, ct, _token);
        ct.ThrowIfCancellationRequested();
        EnsureCurrent();
        return result;
    }

    public async Task<JsonElement> Profile(bool speaking, CancellationToken ct)
    {
        var data = await Request("/user/api/v1/user/info/reload", new() { ["from"] = "appstart" }, ct);
        var user = Account.UserRecord(data);
        RequirePermission(user, Id, speaking);
        return user;
    }

    internal static void RequirePermission(JsonElement user, string owner, bool speaking)
    {
        if (!ValidId(owner) || user.Str("userId", "id") != owner) throw new InvalidOperationException(Ui.L("服务端账号与登录账号不一致。"));
        if (user.Str("verification") is not ("true" or "1")) throw new InvalidOperationException(Ui.L("请先在口袋48 App 内完成实名认证。"));
        if (speaking && user.Str("commentStatus") != "99") throw new InvalidOperationException(Ui.L("当前账号暂时无法发言，请在口袋48 App 内查看权限。"));
    }

    internal static decimal Amount(string value)
    {
        if (value.Length is 0 or > 28 || !char.IsAsciiDigit(value[0]) || !char.IsAsciiDigit(value[^1]) ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var n) || n < 0)
            throw new InvalidOperationException(Ui.L("暂时无法确认鸡腿余额。"));
        return n;
    }

    public async Task<decimal> Balance(CancellationToken ct)
    {
        var data = await Request("/user/api/v1/user/money", new() { ["token"] = _token }, ct);
        return data.At("moneyTotal").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? Amount(data.Str("moneyPay")) + Amount(data.Str("moneyFree")) : Amount(data.Str("moneyTotal"));
    }

    internal static string InteractionRoom(JsonElement data)
    {
        foreach (string key in new[] { "chatroomId","chatRoomId","roomId" })
        {
            var id=data.Str(key).Trim();
            if (ValidId(id)) return id;
        }
        return "";
    }

    public async Task<LiveDetail> Detail(string liveId, string memberId, CancellationToken ct)
    {
        if (!ValidId(liveId) || !ValidId(memberId)) throw new InvalidDataException(Ui.L("直播信息无效。"));
        var data = await Request("/live/api/v1/live/getLiveOne", new() { ["liveId"] = liveId, ["type"] = 1, ["userId"] = "0" }, ct);
        var meta=Broadcast.Parse(data,false,false);
        string owner=meta.HostId;
        if (data.Str("liveId") is { Length: > 0 } id && id != liveId || data.Str("review") is not ("false" or "0" or "") ||
            owner != memberId || data.Str("playStreamPath").Length == 0)
            throw new InvalidOperationException(Ui.L("本场直播已结束或主播信息已变化，请重新打开。"));
        return new LiveDetail(liveId, owner, meta.Host, InteractionRoom(data),
            data.Str("crm"), data.Num("liveType") == 5 ? 7 : 0, data.Str("playStreamPath"), data.Str("onlineUserNum"));
    }
}

internal sealed record LiveDetail(string Id, string MemberId, string Name, string RoomId, string Crm,
    int Code, string Stream, string Online);
