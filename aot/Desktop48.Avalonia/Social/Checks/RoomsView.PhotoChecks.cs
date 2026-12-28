using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    // Called only by --check-ui on the existing offscreen room. No dialog, HTTP or file picker.
    internal void CheckPhotoViewer(Action<bool, string> check, Action layout, Action<string> save, Action<Func<bool>> wait)
    {
        if (!Sample || PhotoPanel.IsVisible) throw new InvalidOperationException("Expected the offline room fixture.");
        var row = new ChatMessage("a", 1778013480000, "林晚晴", "1001", "", "", "", SamplePicture, "", "");
        var items = new[] { row, row with { Id = "b", Time = row.Time + 60000 }, row with { Id = "c", Sender = "许知夏" } };
        void Press(Key key) => ClosePhotoButton.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key });
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            OpenPhotos(items, 1, Ui.L("房间相册"));
            save("Photo-viewer");
            var area = PhotoViewport.Bounds.Size;
            check(PhotoPanel.IsEffectivelyVisible && !Thread.IsEnabled && !Sidebar.IsEnabled && !PhotoLoading.IsVisible &&
                LargePhoto.Source != null && PhotoIndex.Text == "2" && PhotoCount.Text == "3" &&
                LargePhoto.Width > 0 && LargePhoto.Width <= area.Width && LargePhoto.Height <= area.Height,
                "Album opens at the selected photo, fits the viewport and blocks the room below");
            check(PreviousPhotoButton.IsEffectivelyVisible && NextPhotoButton.IsEffectivelyVisible &&
                PhotoMore.IsEnabled && SavePhotoButton.Content is StackPanel && PhotoHint.Text?.Contains(Appearance.English ? "zoom" : "缩放") == true,
                "Photo navigation, original save action and localized zoom hint are available");
            Click(PhotoMore);
            check(Math.Abs(photoZoom - 1.25) < .001 && PhotoPercent.Text == "125%", "Toolbar zoom updates the scale");
            Press(Key.Subtract);
            check(Math.Abs(photoZoom - 1) < .001, "Keyboard zoom out reverses a toolbar zoom");
            ZoomAt(2, new Point(area.Width * .58, area.Height * .6));
            save("Photo-zoom");
            check(photoPan.Y < 0 && Math.Abs(photoPan.Y) <= panLimit.Y,
                "Zoom retains an off-center pointer anchor");
            photoPan = new Vector(1e6, -1e6);
            TransformPhoto();
            check(photoPan.X == panLimit.X && photoPan.Y == -panLimit.Y, "Dragging cannot pan the photo out of view");
            Click(PhotoRotateButton);
            save("Photo-rotated");
            check(quarterTurns == 1 && photoZoom == 1 && photoPan == default &&
                LargePhoto.Width <= area.Height + .01 && LargePhoto.Height <= area.Width + .01,
                "Quarter turn refits a landscape image as portrait");
            ZoomAt(100);
            check(photoZoom == MaximumZoom && !PhotoMore.IsEnabled, "Maximum zoom is bounded");
            ZoomAt(.001);
            check(photoZoom == MinimumZoom && !PhotoLess.IsEnabled, "Minimum zoom is bounded");
            Press(Key.D0);
            check(quarterTurns == 1 && photoZoom == 1, "Fit keeps the requested orientation");
            Press(Key.Right);
            check(position == 2 && PhotoTitle.Text == "许知夏" && quarterTurns == 0 && photoZoom == 1,
                "Next image resets rotation and zoom and updates attribution");
            Click(NextPhotoButton);
            check(position == 0, "Last photo wraps to the first");
            Press(Key.Left);
            check(position == 2, "Left arrow wraps to the last photo");
            Press(Key.Escape);
            check(!PhotoPanel.IsVisible && photos.Length == 0 && LargePhoto.Source == null &&
                Thread.IsEnabled && Sidebar.IsEnabled && photoWait?.IsEnabled == false && photoPointer == null,
                "Escape clears the preview, timer and pointer capture, then restores room access");
            OpenPhotos([row], 0, Ui.L("房间相册"));
            layout();
            check(!PreviousPhotoButton.IsVisible && !NextPhotoButton.IsVisible && PhotoIndex.Text == "1",
                "A single photo has no inactive navigation arrows");
            check(quarterTurns == 0 && !RememberDirection.IsEnabled,"Temporary rotation is not saved implicitly");
            Press(Key.R);
            Click(RememberDirection);
            wait(() => !savingDirection);
            HidePhoto();
            PhotoDirections.ReloadForCheck();
            OpenPhotos([row],0,Ui.L("房间相册"));
            layout();
            var tile = new RoomThumbnail { DataContext = new RoomLine(row,null,null,null,false), Source=LargePhoto.Source };
            var album = new PhotoTile { DataContext=tile.DataContext, Source=LargePhoto.Source };
            check(quarterTurns == 1 && tile.RenderTransform != null && album.RenderTransform != null &&
                PhotoDirections.Get(row with { Picture="new-signed-link" }) == 1,
                "Remembered angle survives disk reload and URL renewal in viewer, chat and album");
            tile.DataContext = new RoomLine(items[1],null,null,null,false);
            check(tile.RenderTransform == null,"Recycling does not carry rotation over to the next photo");
            Click(RememberDirection);
            wait(() => !savingDirection);
            PhotoDirections.ReloadForCheck();
            check(quarterTurns == 0 && PhotoDirections.Get(row)==0,"Restoring EXIF removes the remembered rotation");
            Click(ClosePhotoButton);
            check(!PhotoPanel.IsVisible && LargePhoto.Source == null, "Close button releases the single photo");
        }
        finally { HidePhoto(); layout(); }

        var saved = messages.ToArray();
        try
        {
            var photo = row with { Time = DateTimeOffset.Now.ToUnixTimeMilliseconds() - 45000, ImageWidth = 220, ImageHeight = 104 };
            var sticker=photo with { IsSticker=true };
            check(InAlbum(photo) && !InAlbum(sticker),"Room album excludes explicit stickers without hiding small photos");
            albumMode=AlbumMode.Stickers;
            check(InAlbum(sticker) && !InAlbum(photo),"Sticker view selects only sticker messages");
            albumMode=AlbumMode.All;
            check(InAlbum(sticker) && InAlbum(photo),"All images restores stickers and photos");
            albumMode=AlbumMode.Photos;
            var video = photo with { Id = "clip1", Time = photo.Time + 14000, PlayLabel = Ui.L("播放视频"),
                PlayUrl = "https://mp4.48.cn/fixture/video", VideoDuration = "0:19" };
            var noPoster = video with { Id = "clip2", Time = video.Time + 14000, Picture = "", ImageWidth = 200, ImageHeight = 112,
                VideoDuration = "0:08" };
            messages.ReplacePage([Line(photo,null),Line(video,photo),Line(noPoster,video)]);
            QueueScroll();
            save("Room-media");
            var cards = Feed.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("attachment")).ToArray();
            check(cards.Length == 3 && cards.All(b => b.Bounds.Width >= 88 && b.Bounds.Height >= 88 &&
                b.GetVisualDescendants().OfType<RoomThumbnail>().Single() is { } image &&
                (image.Source != null) == ((RoomLine)b.DataContext!).Message.HasPicture),
                "Photo and both videos reserve a full-size button with and without a decoded poster");
            foreach (var card in cards)
            {
                var record = ((RoomLine)card.DataContext!).Message;
                Click(card);
                layout();
                check(record.IsPhoto ? PhotoPanel.IsVisible && photos.Length == 1 && photos[0] == photo :
                    !PhotoPanel.IsVisible && photos.Length == 0 && !InAlbum(record),
                    $"Room attachment {record.Id} routes to its own action and never adds a video poster to the album");
                HidePhoto();
                layout();
            }
            var live = photo with { Id="live", Share=new RoomBroadcast("1001",false,false,0),
                Quote=Ui.L("直播分享"), Body=Appearance.English ? "Evening chat" : "今晚一起聊聊天" };
            var replay = live with { Id="replay", Share=new RoomBroadcast("1002",true,false,0),
                Quote=Appearance.English ? "Shared replay" : "回放分享", Body="", Picture="", Time=live.Time+20000 };
            messages.ReplacePage([Line(live,null),Line(replay,live)]);
            QueueScroll();
            save("Room-shares");
            var shares = Feed.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("attachment")).ToArray();
            foreach (var button in shares) Click(button);
            check(shares.Length == 2 && shares.All(b => b.Bounds.Width >= 180 && b.Bounds.Height >= 88) &&
                !PhotoPanel.IsVisible && !InAlbum(live) && !InAlbum(replay),
                "Live and posterless replay share controls are clickable and excluded from the photo viewer");
        }
        finally
        {
            HidePhoto();
            messages.ReplacePage(saved);
            QueueScroll();
            layout();
        }
    }
}
