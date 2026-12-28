using System.Buffers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using SkiaSharp;

namespace Desktop48.Social;

public partial class RoomsView
{
    private enum AlbumMode { Photos, Stickers, All }
    private AlbumMode albumMode;
    private bool hideSmall;
    private int displayLimit = 9;
    private CancellationTokenSource? saving;
    private static Cursor? albumHand;
    private static Cursor AlbumHand => albumHand ??= new(StandardCursorType.Hand);

    private bool InAlbum(ChatMessage m) => m.IsPhoto && !m.HasPlayer &&
        (albumMode==AlbumMode.All || m.IsSticker==(albumMode==AlbumMode.Stickers)) &&
        (!hideSmall || !m.IsSmallPicture);
    private IEnumerable<ChatMessage> AlbumPhotos() => messages.Select(line => line.Message).Where(InAlbum);

    private sealed class AlbumTile : Border
    {
        private string shown = "";
        internal void ShowThumbnail(bool visible)
        {
            string url = visible && DataContext is RoomLine line ? line.Message.Picture : "";
            if (shown == url) return;
            shown = url;
            SetImage((Image)Child!, url, 150);
        }
    }

    // A WrapPanel keeps every expanded tile attached. Only pin decoded images
    // in the details viewport and the two neighboring rows on either side.
    private void UpdateAlbumViewport()
    {
        if (!Details.IsVisible || Gallery.Children.Count == 0) return;
        double top = DetailsScroll.TranslatePoint(default, Gallery)?.Y ?? 0;
        double cushion = Gallery.ItemHeight * 2;
        double bottom = top + DetailsScroll.Bounds.Height + cushion;
        for (int i = 0; i < Gallery.Children.Count; ++i)
        {
            var tile = (AlbumTile)Gallery.Children[i];
            bool near = tile.Bounds.Height == 0 ? i < 9 :
                tile.Bounds.Bottom > top - cushion && tile.Bounds.Y < bottom;
            tile.ShowThumbnail(near);
        }
    }

    private void ConfigureAlbum()
    {
        string[] labels=Appearance.English ? ["Photos","Stickers","All"] : ["照片","表情","全部"];
        var choices=new StackPanel { Spacing=4,MinWidth=154 };
        var flyout=new Flyout { Content=choices };
        SmallFilter.Flyout=flyout;
        ToolTip.SetTip(SmallFilter,Appearance.English ? "Filter photos and stickers" : "筛选照片、表情和小图");
        AlbumFilterLabel.Text=labels[0];
        foreach (var mode in Enum.GetValues<AlbumMode>())
        {
            var button=new RadioButton { Content=labels[(int)mode],IsChecked=mode==albumMode };
            button.Click+=(_,_)=> { albumMode=mode; Apply(); };
            choices.Children.Add(button);
        }
        var small=new CheckBox { Content=Appearance.English ? "Hide small images" : "隐藏小图" };
        ToolTip.SetTip(small,Ui.L("隐藏短边小于 240 像素的小图"));
        small.Click+=(_,_)=> { hideSmall=small.IsChecked==true; Apply(); };
        choices.Children.Add(new Separator());
        choices.Children.Add(small);

        void Apply()
        {
            displayLimit=9;
            AlbumFilterLabel.Text=labels[(int)albumMode]+(hideSmall ? " ·" : "");
            SmallFilter.Classes.Set("highlight",hideSmall || albumMode!=AlbumMode.Photos);
            flyout.Hide();
            RefreshGallery();
        }
    }

    private void ShowMorePhotos(object? sender, RoutedEventArgs e)
    {
        displayLimit += 12;
        RefreshGallery();
    }

    private void RefreshGallery()
    {
        if (!Details.IsVisible) return;
        // Count the whole album without copying its history. Only expanded tiles need controls.
        int count = 0;
        for (int index = messages.Count - 1; index >= 0; index--)
        {
            var line = messages[index];
            if (!InAlbum(line.Message)) continue;
            int i = count++;
            if (i >= displayLimit) continue;
            Border tile;
            if (i < Gallery.Children.Count)
            {
                tile = (Border)Gallery.Children[i];
                if (tile.DataContext == line) continue;
            }
            else
            {
                var image = new PhotoTile { Stretch = Stretch.UniformToFill };
                tile = new AlbumTile { Child = image, CornerRadius = new CornerRadius(8), Margin = new Thickness(3),
                    ClipToBounds = true, Background = Skin.Soft, Cursor = AlbumHand };
                tile.PointerReleased += ShowImage;
                Gallery.Children.Add(tile);
            }
            tile.DataContext = line;
        }
        while (Gallery.Children.Count > Math.Min(count, displayLimit)) Gallery.Children.RemoveAt(Gallery.Children.Count - 1);
        UpdateAlbumViewport();
        GalleryTitle.Text = (Appearance.English ? "Album" : Ui.L("相册")) + "  " + count;
        NoPhotos.IsVisible = count == 0;
        NoPhotos.Text = hideSmall || albumMode!=AlbumMode.All ? Ui.L("没有符合条件的图片") : Ui.L("当前消息中还没有图片");
        DownloadGallery.IsEnabled = saving != null || count != 0;
        MorePhotos.IsVisible = count > displayLimit;
    }

    private async void SaveGallery(object? sender, RoutedEventArgs e)
    {
        if (saving != null) { saving.Cancel(); return; }
        var snapshot = AlbumPhotos().DistinctBy(x => x.Picture).ToArray();
        if (snapshot.Length > 0) await SavePicturesAsync(snapshot, false);
    }

    private async void SavePhoto(object? sender, RoutedEventArgs e)
    {
        if (photos.Length > 0) await SavePicturesAsync([photos[position]], true);
    }

    private async Task SavePicturesAsync(ChatMessage[] snapshot, bool single)
    {
        if (StartupProbe.Active || saving != null || !mounted || active == null ||
            owner != CurrentOwner() || TopLevel.GetTopLevel(this) is not { } top) return;
        using var operation = new CancellationTokenSource();
        saving = operation;
        var ct = operation.Token;
        bool filter = !single && hideSmall;
        string member = active.Name;
        DownloadLabel.Text = Ui.L("停止");
        SavePhotoButton.IsEnabled = false;
        SaveStatus.IsVisible = false;
        void Status(string text)
        {
            if (saving != operation) return;
            if (single)
            {
                if (photos.Length > 0 && photos[position] == snapshot[0]) PhotoSaveStatus.Text = text;
                return;
            }
            SaveStatus.Text = text;
            SaveStatus.IsVisible = true;
        }
        try
        {
            var folders = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = single ? Ui.L("选择图片保存目录")
                    : (Appearance.English ? $"Save {snapshot.Length} images to folder" : $"选择保存 {snapshot.Length} 张图片的目录"),
                AllowMultiple = false
            });
            if (folders.Count == 0) return;
            using var folder = folders[0];
            ct.ThrowIfCancellationRequested();
            if (folder.TryGetLocalPath() is not { Length: > 0 } path)
            {
                Status(Ui.L("请选择本机目录"));
                return;
            }
            int saved = 0, skipped = 0;
            Status(Ui.L("保存中…"));
            for (int i = 0; i < snapshot.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (owner != CurrentOwner()) return;
                try
                {
                    if (await AlbumDownload.WriteAsync(path, snapshot[i], i + 1, filter, ct, member)) saved++;
                    else skipped++;
                }
                catch (Exception error) when (!ct.IsCancellationRequested && error is
                    HttpRequestException or IOException or InvalidDataException or TaskCanceledException)
                {
                    // One unavailable or malformed file must not discard other photos.
                }
                if (!single) Status($"{i + 1} / {snapshot.Length}");
            }
            int failed = snapshot.Length - saved - skipped;
            if (single) Status(saved > 0 ? Ui.L("已保存") : Ui.L("保存失败"));
            else Status(Appearance.English ? $"Saved {saved} · Skipped {skipped} · Failed {failed}"
                : $"已保存 {saved} 张  ·  跳过 {skipped} 张  ·  失败 {failed} 张");
        }
        catch (OperationCanceledException) { Status(Ui.L("已停止下载")); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { Status(Ui.L("无法保存，请检查文件夹和网络")); }
        finally
        {
            if (saving == operation)
            {
                saving = null;
                DownloadLabel.Text = Ui.L("下载");
                SavePhotoButton.IsEnabled = true;
                DownloadGallery.IsEnabled = AlbumPhotos().Any();
            }
        }
    }
}

/// <summary>Download original images without auth headers, thumbnail recompression or overwrites.</summary>
internal static class AlbumDownload
{
    private const int Limit = 40 * 1024 * 1024;
    private static readonly HttpClient Client = Pocket.NewClient(35, 32);

    internal static async Task<bool> WriteAsync(string folder, ChatMessage message, int number, bool filter, CancellationToken ct, string member)
    {
        var url = ChatMessage.MediaUrl(message.Picture, true);
        if (StartupProbe.Active || !Uri.TryCreate(url, UriKind.Absolute, out var source))
            throw new InvalidDataException();
        if (source.Scheme == Uri.UriSchemeHttp) source = new UriBuilder(source) { Scheme = "https", Port = -1 }.Uri;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(40));
        var token = timeout.Token;
        using var response = await Media.AttachmentHttp.GetAsync(Client,source,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > Limit or 0) throw new InvalidDataException();
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var staged = Path.Combine(folder, "Desktop48-" + Guid.NewGuid().ToString("N") + ".part");
        bool created = false;
        try
        {
            await using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                created = true;
                var buffer = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    int size;
                    while ((size = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
                    {
                        if (file.Position + size > Limit) throw new InvalidDataException();
                        await file.WriteAsync(buffer.AsMemory(0, size), token).ConfigureAwait(false);
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }
            }
            token.ThrowIfCancellationRequested();
            string ext;
            using (var codec = SKCodec.Create(staged) ?? throw new InvalidDataException())
            {
                if (filter && Math.Min(codec.Info.Width, codec.Info.Height) < 240) return false;
                ext = codec.EncodedFormat switch
                {
                    SKEncodedImageFormat.Png => ".png", SKEncodedImageFormat.Jpeg => ".jpg",
                    SKEncodedImageFormat.Gif => ".gif", SKEncodedImageFormat.Webp => ".webp",
                    SKEncodedImageFormat.Bmp => ".bmp", _ => throw new InvalidDataException()
                };
            }
            string nick = new(message.Sender.Where(c => !char.IsControl(c) &&
                !Path.GetInvalidFileNameChars().Contains(c)).Take(32).ToArray());
            string stem = $"ADesktop48_{nick}_{message.Time}_{number:D3}";
            for (int duplicate = 0; duplicate < 1000; duplicate++)
            {
                token.ThrowIfCancellationRequested();
                var target = Path.Combine(folder, stem + (duplicate == 0 ? "" : $"_{duplicate}") + ext);
                try
                {
                    File.Move(staged, target, overwrite: false);
                    created = false;
                    DownloadIndex.Register(target, string.IsNullOrWhiteSpace(member) ? message.Sender : member);
                    return true;
                }
                catch (IOException) when (File.Exists(target)) { }
            }
            throw new IOException();
        }
        finally
        {
            if (created)
            {
                try { File.Delete(staged); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
