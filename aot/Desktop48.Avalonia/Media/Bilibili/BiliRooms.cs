using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Desktop48.Media;

public partial class BiliView
{
    private static readonly Dictionary<long, string> Groups = new()
    {
        [63727] = "SNH48", [383045] = "BEJ48", [391199] = "GNZ48",
        [6015846] = "CKG48", [27848865] = "CGT48"
    };
    private readonly List<long> Saved = StartupProbe.Active ? [] : AppState.Settings.BiliRooms;
    private readonly Dictionary<long, Room> rooms = [];
    private CancellationTokenSource? resolving, adding;
    private long opening;
    private DateTime refreshed;
    private const int PageSize = 24;
    private int pageIndex;
    private Room[] matches = [];

    internal sealed record Room(long Id, string Title, string Cover, string Status, bool Live,
        string Streamer = "", string Avatar = "", string Area = "", long Online = 0,
        bool Rerun = false, bool Unknown = false)
    {
        internal string Group => Streamer.Length > 0 ? Streamer : Groups.GetValueOrDefault(Id, Ui.L("B 站直播"));
        internal string Meta => Group + "  ·  " + (Area.Length > 0 ? Area : RoomLabel(Id));
        internal string Link => $"https://live.bilibili.com/{Id}";
    }

    private static string RoomLabel(long id) => Appearance.English ? $"Room {id}" : $"直播间 {id}";

    internal static bool RoomNumber(string text, out long id) =>
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    private static bool TryRoomId(string? input, out long id)
    {
        string value = (input ?? "").Trim();
        if (RoomNumber(value, out id)) return true;
        if (value.StartsWith("live.bilibili.com/", StringComparison.OrdinalIgnoreCase)) value = "https://" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") ||
            uri.Host != "live.bilibili.com" || !uri.IsDefaultPort || uri.UserInfo.Length != 0) return false;
        string path = uri.AbsolutePath.Trim('/');
        if (path.StartsWith("blanc/", StringComparison.OrdinalIgnoreCase)) path = path[6..];
        return RoomNumber(path, out id);
    }

    private static string HttpsImage(string text)
    {
        text = text.Trim();
        if (text.StartsWith("//", StringComparison.Ordinal)) text = "https:" + text;
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) text = "https://" + text[7..];
        return text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? Images.Normalize(text) : "";
    }

    private static long Audience(JsonElement item)
    {
        var value = item.Num("online");
        if (value > 0) return value;
        string text = item.Str("text_small").Trim();
        long unit = text.EndsWith('亿') ? 100000000 : text.EndsWith('万') ? 10000 : 1;
        if (unit != 1) text = text[..^1].TrimEnd();
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
            && amount > 0 && amount <= long.MaxValue / unit ? (long)(amount * unit) : 0;
    }

    internal static Room Describe(JsonElement item, long id, long state)
    {
        var host = item.Str("uname","nickname");
        var face = HttpsImage(item.Str("face"));
        string cover = HttpsImage(item.Str("room_cover","cover","user_cover","keyframe","cover_from_user"));
        var title = item.Str("title", "roomname").Trim();
        if (title.Length == 0) title = host.Length > 0 ? host : RoomLabel(id);
        return new Room(id, title, cover.Length > 0 ? cover : face,
            state switch { 1 => Ui.L("直播中"), 2 => Ui.L("轮播中"), _ => Ui.L("未开播") },
            state == 1, host, face, item.Str("area_name_v2","area_name","area_v2_name"),
            state == 1 ? Audience(item) : 0, state == 2);
    }

    private static async Task<Room?> ReadRoomAsync(long id, CancellationToken ct)
    {
        if (StartupProbe.Active) return SampleRoom(id);
        try { return await BiliLiveApi.RoomAsync(id,null,ct); }
        catch (BiliLiveApi.Problem) { return null; }
    }

    private IEnumerable<long> ListedIds() => (section == Section.Favorites ? Saved.AsEnumerable() :
        Saved.Concat(Groups.Keys)).Where(id => id > 0).Distinct();

    private async Task RefreshAsync(CancellationToken ct)
    {
        // A cancelled page cannot publish old results. Bound both queued tasks and concurrent HTTP requests.
        var ids = ListedIds().ToArray();
        for (int i=0; i<ids.Length; i+=3)
        {
            ct.ThrowIfCancellationRequested();
            var batch = ids.Skip(i).Take(3).ToArray();
            var results = await Task.WhenAll(batch.Select(id => ReadRoomAsync(id, ct)));
            ct.ThrowIfCancellationRequested();
            for (int j=0; j<batch.Length; j++)
            {
                var id = batch[j];
                if (!Groups.ContainsKey(id) && !Saved.Contains(id)) continue;
                var old = rooms.GetValueOrDefault(id) ?? new Room(id, RoomLabel(id), "", "", false);
                rooms[id] = results[j] ?? old with
                {
                    Live = false, Rerun = false, Online = 0, Unknown = true, Status = Ui.L("状态未知")
                };
            }
            if (i == 0 && ids.Length > batch.Length && matches.Length == 0)
            {
                Display();
                skeleton.IsVisible = false;
            }
        }
        if (section == Section.All) refreshed = DateTime.UtcNow;
    }

    private void PreviousPage(object? sender, RoutedEventArgs e) { resolving?.Cancel(); pageIndex--; RenderPage(); ScrollTop(); }
    private void NextPage(object? sender, RoutedEventArgs e) { resolving?.Cancel(); pageIndex++; RenderPage(); ScrollTop(); }

    private void RenderPage()
    {
        FitCards(Bounds.Width);
        int pages = Math.Max(1, (matches.Length + PageSize - 1) / PageSize);
        pageIndex = Math.Clamp(pageIndex, 0, pages - 1);
        Pager.IsVisible = pages > 1;
        Earlier.IsEnabled = pageIndex > 0;
        Later.IsEnabled = pageIndex + 1 < pages;
        Number.Text = $"{pageIndex+1} / {pages}";
        var page = matches.Skip(pageIndex * PageSize).Take(PageSize).ToArray();
        // Unchanged cards keep image references, focus and hover across refreshes.
        while (Cards.Children.Count > page.Length) Cards.Children.RemoveAt(Cards.Children.Count - 1);
        for (int i=0; i<page.Length; ++i)
        {
            var room = page[i];
            if (i < Cards.Children.Count && Cards.Children[i] is RoomTile tile && tile.Data == room)
            {
                tile.Saved(IsSaved(room.Id));
                continue;
            }
            var next = new RoomTile(room, IsSaved(room.Id), Open, Web, ChangeFavorite);
            if (i < Cards.Children.Count) Cards.Children[i] = next;
            else Cards.Children.Add(next);
        }
    }

    private void Display()
    {
        matches = section == Section.Following ? followed : ListedIds()
            .Where(rooms.ContainsKey).Select(id => rooms[id]).DistinctBy(room => room.Id)
            .OrderByDescending(room => room.Live).ThenByDescending(room => room.Rerun).ToArray();
        RenderPage();
    }

    private void ShowEmpty(string message, string action)
    {
        EmptyText.Text = message;
        EmptyAction.Content = action;
        Empty.IsVisible = true;
    }

    private void ShowCount()
    {
        Empty.IsVisible = false;
        int count = matches.Length;
        if (count == 0)
        {
            bool favorites = section == Section.Favorites;
            Report(favorites ? (Appearance.English ? "Favorites are stored on this device." : "收藏仅保存在本机。")
                : Ui.L("正在开播的关注列表"));
            ShowEmpty(favorites ? Ui.L("暂无收藏，输入房间号即可添加。") : Ui.L("当前没有关注的直播间开播。"),
                favorites ? Ui.L("添加收藏") : Ui.L("刷新状态"));
            return;
        }
        int errors = matches.Count(r => r.Unknown);
        int live = matches.Count(r => r.Live);
        string summary = section == Section.Following
            ? Appearance.English ? $"Following · {live} live" : $"B 站关注  ·  {live} 间正在直播"
            : Appearance.English ? $"{live} live  ·  {count} rooms" : $"正在直播 {live} 间  ·  共 {count} 间";
        if (errors > 0) summary += Appearance.English ? $"  ·  {errors} unavailable" : $"  ·  {errors} 间状态获取失败";
        Report(summary, errors > 0, retry: errors > 0);
    }

    private void CancelActions()
    {
        resolving?.Cancel();
        adding?.Cancel();
        resolving = adding = null;
        Add.IsEnabled = true;
    }

    private void InputKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || !Add.IsEnabled) return;
        e.Handled = true;
        AddClick(sender,e);
    }

    private async void AddClick(object? sender, RoutedEventArgs e)
    {
        if (active == null || !Add.IsEnabled || !Listings.IsVisible) return;
        if (!TryRoomId(Input.Text, out var id))
        {
            Report(Ui.L("请输入有效的房间号或 live.bilibili.com 直播间链接。"), true);
            return;
        }
        using var request = adding = CancellationTokenSource.CreateLinkedTokenSource(active.Token);
        var token = request.Token;
        Add.IsEnabled = false;
        var value = Input.Text;
        try
        {
            var room = await ReadRoomAsync(id, token);
            if (token.IsCancellationRequested) return;
            if (room == null)
            {
                Report(Ui.L("未能读取房间信息，请检查房间号或稍后重试。"), true);
                return;
            }
            if (value == Input.Text) Input.Clear();
            if (IsSaved(room.Id)) { Report(Ui.L("这个直播间已经收藏。")); return; }
            pageIndex = 0;
            ChangeFavorite(room);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested) Report(Ui.L("未能读取房间信息，请检查房间号或稍后重试。"), true);
        }
        finally
        {
            if (adding == request)
            {
                adding = null;
                Add.IsEnabled = true;
            }
        }
    }

    private bool SameRoom(long saved, long id) => saved == id || rooms.GetValueOrDefault(saved)?.Id == id;
    private bool IsSaved(long id) => Saved.Any(saved => SameRoom(saved,id));
    private void ChangeFavorite(Room room)
    {
        if (active == null) return;
        var previous = Saved.ToArray();
        bool removing = Saved.RemoveAll(id => SameRoom(id,room.Id)) > 0;
        if (!removing) Saved.Insert(0, room.Id);
        if (!StartupProbe.Active && !AppState.Save())
        {
            Saved.Clear();
            Saved.AddRange(previous);
            Report(Ui.L("未能将变更保存到磁盘，请检查文件权限。"), true);
            return;
        }
        if (!removing) rooms[room.Id] = room;
        else if (!Groups.ContainsKey(room.Id)) rooms.Remove(room.Id);
        Display();
        ShowCount();
        if (matches.Length > 0) Report($"{(removing ? Ui.L("已取消收藏") : Ui.L("已收藏"))}  ·  {room.Title}");
    }

    private void Web(Room room)
    {
        if (active == null) return;
        if (resolving != null) { resolving.Cancel(); ShowCount(); }
        if (StartupProbe.Active) { sampleAction = "web/" + room.Id; return; }
        try { Process.Start(new ProcessStartInfo(room.Link) { UseShellExecute = true }); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Report(Appearance.English ? $"Could not open your browser. Visit {room.Link}" : $"无法启动浏览器，请访问 {room.Link}", true);
        }
    }

    // Update the selected card in place, including cached offline cards. A
    // manual refresh can reorder rooms, a playback click must not move them.
    private void UpdateCard(Room previous,Room current)
    {
        if (previous == current) return;
        foreach (long key in rooms.Where(pair => pair.Value.Id == previous.Id).Select(pair => pair.Key).ToArray())
            rooms[key] = current;
        for (int i=0;i<followed.Length;i++)
            if (followed[i].Id == previous.Id) followed[i] = current;
        for (int i=0;i<matches.Length;i++)
            if (matches[i].Id == previous.Id) matches[i] = current;
        RenderPage();
    }

    private async void Open(Room room)
    {
        if (active == null || resolving is { IsCancellationRequested: false } && opening == room.Id) return;
        resolving?.Cancel();
        opening = room.Id;
        using var request = resolving = CancellationTokenSource.CreateLinkedTokenSource(active.Token);
        var token = request.Token;
        try
        {
            if (StartupProbe.Active)
            {
                sampleAction = (room.Rerun ? "web/" : room.Live ? "play/" : "check/") + room.Id;
                return;
            }
            Report(Ui.L("正在获取播放地址…"));
            var playback = await BiliPlayback.ResolveAsync(room,account,token);
            if (token.IsCancellationRequested || request != resolving) return;
            UpdateCard(room,playback.Room);
            ShowCount();
            if (playback.Room.Rerun) Web(playback.Room);
            else if (playback.Room.Live) playback.Play();
            else Report(Appearance.English ? "This room is currently offline." : "该直播间当前未开播。");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!token.IsCancellationRequested && request == resolving)
                Report(ex is BiliLiveApi.Problem ? ex.Message : BiliLiveApi.ConnectionError, true);
        }
        finally { if (resolving == request) resolving = null; }
    }
}
