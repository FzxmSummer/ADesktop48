using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Desktop48.Members;
using FluentIcons.Common;

namespace Desktop48.Social;

public partial class RoomsView
{
    private sealed record Overview(string Name, string Cover, string Fans, string Guards, string Following, string Guarding)
    {
        public static Overview Read(JsonElement details)
        {
            var server = details.At("chatServerInfo");
            var visitor = details.At("visitorInfo");
            bool official = server.Str("serverOwner") == "63";
            string cover = server.Str("serverBgWallImg");
            return new(server.Str("serverName"),
                cover.Length > 1 ? ChatMessage.MediaUrl(cover, true) : "",
                server.Str("fansNum"), official ? "" : server.Str("guardNum"),
                visitor.Str("visitorFollowDays"), official ? "" : visitor.Str("visitorCardMonthDays"));
        }
    }

    private CancellationTokenSource? infoLife;
    private Overview? overview;
    private bool followBusy;

    // Channel discovery and the details card consume the same authorized response.
    // Retain only the fields shown in this room; never keep the raw response or login.
    private async Task<IReadOnlyList<RoomChannel>> GetRoomChannelsAsync(RoomChannel main, CancellationToken ct)
    {
        if (StartupProbe.Active || Account.Token == "") return [main];
        var details = await Pocket.PostAsync("/im/api/seine/server/detail",
            new JsonObject { ["serverId"] = Account.ApiId(main.ServerId) }, ct);
        ct.ThrowIfCancellationRequested();
        if (main != room || owner != CurrentOwner()) return [main];
        overview = Overview.Read(details);
        if (active != null) RememberRoomIcon(active.UserId, details.At("chatServerInfo"));
        if (Details.IsVisible && active != null) ShowOverview(active);
        return details.At("channelInfoList").Items()
            .Select(x => new RoomChannel(main.ServerId, x.Str("channelId"), x.Str("channelName")))
            .Where(x => x.Id.Length > 0 && x.Name.Length > 0).Append(main).DistinctBy(x => x.Id)
            .OrderByDescending(x => x.Id == main.Id).ToList();
    }

    private void ResetDetails()
    {
        if (infoLife != null && !StartupProbe.Active) MemberFlags.Changed -= FollowChanged;
        Cancel(ref infoLife);
        Cancel(ref saving);
        followBusy = false;
        overview = null;
        BioBox.IsVisible = FollowHint.IsVisible = MorePhotos.IsVisible = SaveStatus.IsVisible = false;
        BioChevron.Icon = Icon.ChevronRight;
        MemberBio.Text = FanCount.Text = GuardCount.Text = FollowDays.Text = GuardDays.Text = ServerTitle.Text = "";
        SavePhotoButton.IsEnabled = true;
        DownloadLabel.Text = Ui.L("下载");
        displayLimit = 9;
        SetImage(DetailCover, null, 480);
    }

    private void PrepareDetails(Peer peer)
    {
        infoLife = new();
        if (Sample) overview = new(Appearance.English ? $"{peer.Name}’s room" : $"{peer.Name}的房间",
            SamplePicture, "14,717", "39", "417", "30");
        else if (!StartupProbe.Active) MemberFlags.Changed += FollowChanged;
        if (Details.IsVisible) ShowDetails(peer);
    }

    private void ShowDetails(Peer peer)
    {
        MemberProfileTools.IsVisible=!peer.Official;
        var member = directoryById.GetValueOrDefault(peer.UserId);
        var birth = Sample ? "05-31" : member?.Birthday ?? "";
        var joined = Sample ? "2025-09-01" : member?.Joined ?? "";
        string sign = member?.Profile.Split('\n').FirstOrDefault(line => line.StartsWith("星座 ", StringComparison.Ordinal))?[2..].Trim() ?? "";
        DetailTeam.Text = Fallback(member?.Group);
        Birthday.Text = Fallback(DateLabel(birth, true));
        JoinDate.Text = Fallback(DateLabel(joined, false));
        StarSign.Text = Fallback(Ui.L(sign.Length > 0 ? sign : Zodiac(Birthday.Text ?? "")));
        string profile = Sample ? "昵称    小晴\n期数    十二期生" : Fallback(member?.Profile);
        MemberBio.Text = Appearance.English ? string.Join('\n', profile.Split('\n').Select(line =>
            line.IndexOf("    ", StringComparison.Ordinal) is > 0 and var split
                ? Ui.L(line[..split]) + line[split..]
                : line)) : profile;
        if (BioBox.IsVisible) SetImage(DetailAvatar, peer.Avatar, 96);
        ShowOverview(peer);
        UpdateFollow();
        RefreshGallery();
        if (!StartupProbe.Active && !MemberFlags.PocketReady && infoLife != null)
            _ = RefreshFlagsAsync(infoLife.Token);
    }

    private static string Fallback(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;

    internal static string DateLabel(string raw, bool birthday)
    {
        if (raw.Length == 0) return "";
        string date = raw.Trim().Replace('.', '-').Replace('/', '-').Replace('年', '-').Replace('月', '-').TrimEnd('日');
        if (long.TryParse(date, out var stamp) && stamp is > 0 and <= 4102444800000 && date.Length is 10 or 13)
            return DateTimeOffset.FromUnixTimeMilliseconds(date.Length == 10 ? stamp * 1000 : stamp)
                .ToOffset(TimeSpan.FromHours(8)).ToString(birthday ? "MM-dd" : "yyyy-MM-dd");
        if (birthday && date.Count(c => c == '-') == 1) date = "2000-" + date;
        return DateTime.TryParse(date, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed)
            ? parsed.ToString(birthday ? "MM-dd" : "yyyy-MM-dd") : raw;
    }

    internal static string Zodiac(string date)
    {
        if (!DateTime.TryParseExact("2000-" + date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var birthday))
            return "";
        ReadOnlySpan<int> limits = [20, 19, 21, 20, 21, 22, 23, 23, 23, 24, 23, 22];
        string[] signs = ["摩羯座", "水瓶座", "双鱼座", "白羊座", "金牛座", "双子座", "巨蟹座", "狮子座", "处女座", "天秤座", "天蝎座", "射手座"];
        int month = birthday.Month - 1;
        return signs[(month + (birthday.Day >= limits[month] ? 1 : 0)) % signs.Length];
    }

    private void ShowOverview(Peer peer)
    {
        var data = overview;
        ServerTitle.Text = data?.Name is { Length: > 0 } name ? name : peer.Name;
        SetImage(DetailCover, data?.Cover, 480);
        CoverPanel.Cursor = data?.Cover.Length > 0 ? AlbumHand : null;
        FanCount.Text = data?.Fans ?? "";
        GuardCount.Text = data?.Guards ?? "";
        FanStat.IsVisible = FanCount.Text.Length > 0;
        GuardStat.IsVisible = !peer.Official && GuardCount.Text.Length > 0;
        FollowingDays.IsVisible = data?.Following.Length > 0;
        GuardingDays.IsVisible = !peer.Official && data?.Guarding.Length > 0;
        DayStrip.IsVisible = FollowingDays.IsVisible || GuardingDays.IsVisible;
        FollowDays.Text = Appearance.English ? $"Following {data?.Following} d" : $"关注 {data?.Following} 天";
        GuardDays.Text = Appearance.English ? $"Guard {data?.Guarding} d" : $"连续守护 {data?.Guarding} 天";
    }

    private void PreviewCover(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || overview is not { Cover.Length: > 0 } card || active == null) return;
        OpenPhotos([new("cover", 0, card.Name, active.Id, "", "", "", card.Cover, "", "")], 0,
            Appearance.English ? "Room cover" : "房间封面");
        e.Handled = true;
    }

    private void ToggleBio(object? sender, RoutedEventArgs e)
    {
        BioBox.IsVisible = !BioBox.IsVisible;
        BioChevron.Icon = BioBox.IsVisible ? Icon.ChevronDown : Icon.ChevronRight;
        SetImage(DetailAvatar, BioBox.IsVisible ? active?.Avatar : null, 96);
    }

    private async Task RefreshFlagsAsync(CancellationToken ct)
    {
        try
        {
            await MemberFlags.RefreshAsync(ct);
            if (!ct.IsCancellationRequested) UpdateFollow();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested) FollowNotice(Ui.L("口袋关注同步失败，请稍后刷新。"));
        }
    }

    private void FollowChanged()
    {
        if (!Dispatcher.UIThread.CheckAccess()) { Dispatcher.UIThread.Post(FollowChanged); return; }
        if (!mounted || active == null || infoLife == null || owner != CurrentOwner()) return;
        if (Details.IsVisible) UpdateFollow();
        ApplySearch();
    }

    private void UpdateFollow()
    {
        if (active == null) return;
        bool pocket = Sample || MemberFlags.IsPocketFollowed(active.UserId);
        bool local = !Sample && MemberFlags.IsLocalFollowed(active.UserId);
        bool ready = Sample || MemberFlags.PocketReady;
        PocketState.Text = !ready ? Ui.L("口袋未同步") : pocket ? Ui.L("口袋已关注") : Ui.L("口袋未关注");
        LocalState.Text = local ? Ui.L("本地已关注") : Ui.L("本地未关注");
        PocketAction.Content = pocket ? Ui.L("取关") : Ui.L("关注");
        LocalAction.Content = local ? Ui.L("取关") : Ui.L("关注");
        PocketAction.Classes.Set("on", pocket);
        LocalAction.Classes.Set("on", local);
        PocketAction.IsEnabled = ready && !followBusy;
        LocalAction.IsEnabled = !followBusy;
    }

    private void FollowNotice(string text)
    {
        FollowHint.Text = text;
        FollowHint.IsVisible = text.Length != 0;
    }

    private void FollowLocal(object? sender, RoutedEventArgs e)
    {
        if (StartupProbe.Active || followBusy || active == null || owner != CurrentOwner()) return;
        try
        {
            FollowNotice("");
            MemberFlags.ToggleLocalFollow(active.UserId);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { FollowNotice(Ui.L("无法更改本地关注，请检查目录权限。")); }
    }

    private async void FollowPocket(object? sender, RoutedEventArgs e)
    {
        if (StartupProbe.Active || followBusy || infoLife == null || active == null || owner != CurrentOwner() || !MemberFlags.PocketReady) return;
        var ct = infoLife.Token;
        followBusy = true;
        UpdateFollow();
        FollowNotice("");
        try
        {
            await MemberFlags.TogglePocketFollowAsync(active.UserId, ct);
            if (ct.IsCancellationRequested) return;
            // The original follow-days reading is stale after an account change.
            if (overview != null) overview = overview with { Following = "" };
            FollowingDays.IsVisible = false;
            DayStrip.IsVisible = GuardingDays.IsVisible;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested) FollowNotice(Ui.L("关注状态未确认，请刷新后核对。"));
        }
        finally
        {
            if (!ct.IsCancellationRequested) { followBusy = false; UpdateFollow(); }
        }
    }
}
