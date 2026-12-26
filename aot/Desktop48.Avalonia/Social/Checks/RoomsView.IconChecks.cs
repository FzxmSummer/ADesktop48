using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    internal void CheckRoomIcons(Action<bool,string> check, Action layout)
    {
        if (!Sample || direct || active == null || owner != "9000") throw new InvalidOperationException();
        CheckLiveRows(check,layout);
        CheckMicRows(check,layout);
        var original=active;
        int scope=Scope.SelectedIndex;
        Scope.SelectedIndex=(int)MessageScope.Member;
        var official=new Peer("63","63","袋王",SamplePicture,""){IsRoom=true,Official=true};
        ShowPeer(official);
        layout();
        check(Scope.SelectedIndex==(int)MessageScope.All && RoomAvatar(official)==SamplePicture &&
              !Ask.IsVisible && !Gift.IsVisible && !MemberProfileTools.IsVisible,
              "Official accounts open all messages with an official portrait and no member-only controls");
        ShowPeer(original);
        layout();
        check(Scope.SelectedIndex==(int)MessageScope.Member && Ask.IsVisible && Gift.IsVisible && MemberProfileTools.IsVisible,
              "Leaving an official channel restores the previous member scope and controls");
        Scope.SelectedIndex=scope;
        var current = displayed.Single(x => x.Peer.Id == active.Id);
        var order = displayed.ToArray();
        var first = CustomIcon(JsonElement.Parse("""{"serverIcon":"room/mine.jpg","serverDefaultIcon":"photo.jpg"}"""));
        check(first == "https://source.48.cn/room/mine.jpg" &&
            CustomIcon(JsonElement.Parse("""{"serverDefaultIcon":"photo.jpg"}""")) == null &&
            CustomIcon(JsonElement.Parse("""{"serverIcon":"https://example.invalid/photo.jpg"}""")) == null,
            "Only custom chat server icons can replace the team initial");
        var data = JsonElement.Parse("""{"userTeamServerList":[{"serverId":987654321012345678,"serverIcon":"room/mine.jpg"}]}""");
        check(ServerRows(data).Single().Str("serverId") == "987654321012345678", "Server icon lookup retains exact 64-bit IDs");
        SetRoomIcon(active.UserId, SamplePicture);
        layout();
        check(current.SidebarAvatar == SamplePicture && HeadAvatar.Source != null &&
            People.GetVisualDescendants().OfType<Avalonia.Controls.Image>().Any(i => i.Classes.Contains("sidebarAvatar") && i.Source != null) &&
            ReferenceEquals(People.SelectedItem,current) && displayed.SequenceEqual(order), "Custom room icon updates in place, preserving order and selection");
        RememberRoomIcon(active.UserId, JsonElement.Parse("{}"));
        RememberRoomIcon(active.UserId, JsonElement.Parse("""{"serverIcon":"file:///invalid.jpg"}"""));
        check(current.SidebarAvatar == SamplePicture, "A missing or invalid icon field leaves the cached custom avatar intact");
        RememberRoomIcon(active.UserId, JsonElement.Parse("""{"serverIcon":null}"""));
        layout();
        check(current.SidebarAvatar == "" && !People.GetVisualDescendants().OfType<Avalonia.Controls.Image>().Any(i =>
            i.Classes.Contains("sidebarAvatar") && i.Source != null), "Removing a room icon clears the recycled image");

        const string url = "https://source.48.cn/room/offline.jpg";
        string id = current.Peer.UserId;
        long now = RoomIconCache.Now;
        var cache = new RoomIconCache(owner);
        cache.Set(id, url, now);
        cache.Set("772", "", now);
        cache.Set("773", url + "?token=private", now);
        cache.Set("774", "https://example.invalid/private.jpg", now);
        cache.Set("775", url, now + 120);
        cache.SaveAsync().GetAwaiter().GetResult();
        var fresh = RoomIconCache.Open(owner, now);
        check(fresh.Get(id) == url && fresh.Fresh(id, now + RoomIconCache.HitSeconds - 1) &&
            fresh.Fresh("772", now + RoomIconCache.MissSeconds - 1) &&
            !fresh.Fresh("772", now + RoomIconCache.MissSeconds) &&
            !fresh.Fresh(id, now + RoomIconCache.HitSeconds),
            "Restart restores a six-hour icon and a thirty-minute explicit miss");
        check(!fresh.Fresh("773", now) && !fresh.Fresh("774", now) && !fresh.Fresh("775", now) &&
            RoomIconCache.Open("9001", now).Get(id) == "" && RoomIconCache.Open("", now).Get(id) == "" &&
            RoomIconCache.Open(owner, now + 7 * 86400).Get(id) == "",
            "Room icon index isolates accounts and rejects signed URLs, unknown origins and invalid ages");

        // Seed the same account-scoped thumbnail used by the real header and list.
        // StartupProbe refuses any network fallback, so a bad key cannot silently pass.
        string folder = Directory.CreateDirectory(Path.Combine(AppState.DataFolder, "thumbs")).FullName;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"room|{owner}|96|{url}")));
        using (var bitmap = new RenderTargetBitmap(new PixelSize(48, 48)))
        {
            using (var context = bitmap.CreateDrawingContext())
                context.FillRectangle(Brushes.MediumSeaGreen, new Rect(0, 0, 48, 48));
            bitmap.Save(Path.Combine(folder, hash + ".thumb"), PngBitmapEncoderOptions.Default);
        }
        var previous = roomIcons;
        try
        {
            roomIcons = RoomIconCache.Open(owner, now + RoomIconCache.HitSeconds);
            ApplyRoomIcons();
            Header(current.Peer);
            layout();
            long until = Environment.TickCount64 + 3000;
            while (HeadAvatar.Source == null && Environment.TickCount64 < until)
            {
                Dispatcher.UIThread.RunJobs();
                System.Threading.Thread.Sleep(2);
            }
            var photo = HeadAvatar.Source;
            check(photo is Bitmap { PixelSize.Width: 48 } && current.SidebarAvatar == url &&
                People.GetVisualDescendants().OfType<Image>().Any(i => i.Classes.Contains("sidebarAvatar") && i.Source == photo) &&
                displayed.SequenceEqual(order) && People.SelectedItem == current && !fetchingIcons,
                "A stale local icon renders offline in the sidebar and header using one shared bitmap before refresh");
            Images.SetRoomIcon(HeadAvatar, url, "9001");
            check(HeadAvatar.Source == null, "Changing profile clears the old image even for an identical URL");
            SetRoomImage(HeadAvatar, url);
            check(photo != null && HeadAvatar.Source == photo, "Returning to the original account reuses its own local thumbnail");
        }
        finally
        {
            roomIcons = previous;
            ApplyRoomIcons();
            Header(current.Peer);
            layout();
        }
        var limited = new RoomIconCache();
        for (int i = 1; i <= RoomIconCache.Limit + 1; i++) limited.Set(i.ToString(), url, now - 500 + i);
        check(limited.Get("1") == "" && limited.Get("2") == url && limited.Get((RoomIconCache.Limit + 1).ToString()) == url,
            "The room icon cache evicts the oldest entry at its bound");
    }
}
