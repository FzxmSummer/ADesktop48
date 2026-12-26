using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Desktop48.Media;
using Desktop48.Social;
using SkiaSharp;

namespace Desktop48;

public static partial class Images
{
    internal static int PendingPreviewCount => Pending.Count;
    internal static string TestThumbnailName(string url,int width) => DiskName(new Key(url,width));
    private static int _decodeCount;
    private static int _roomDiskReads;
    internal static int TestDiskReads => Volatile.Read(ref _roomDiskReads);
    internal static int TestDecodeCount => Volatile.Read(ref _decodeCount);

    // Called by the offline UI harness after its first purge, in a per-run profile.
    internal static void CheckReuse(StackPanel panel, Action<bool, string> check, Action<Func<bool>> wait)
    {
        if (!StartupProbe.Active || StartupProbe.Preview) throw new InvalidOperationException();
        string FileFor(Key key) => Path.Combine(Folder, DiskName(key));
        int Decodes() => Volatile.Read(ref _decodeCount);
        void Settle() => wait(() => Pending.Count == 0 && Network.CurrentCount == 4 && DiskReads.CurrentCount == 2);
        panel.Children.Clear();
        Settle();

        CheckOrientations(check);
        const int width = 400, count = 4, rounds = 5;
        const long bytes = 4L * width * width;
        var covers = Enumerable.Range(0, count).Select(i => new Key($"https://example.invalid/cover-{i}", width)).ToArray();
        var cold = new Key("https://example.invalid/cold", width);
        var icon = new Key("https://source.48.cn/room/cache-check.jpg", 96, "9000");
        Directory.CreateDirectory(Folder);
        using (var bitmap = new RenderTargetBitmap(new PixelSize(width, width)))
        {
            using (var dc = bitmap.CreateDrawingContext())
                dc.FillRectangle(Brushes.Teal, new Rect(0, 0, width, width));
            using var stream = new MemoryStream();
            bitmap.Save(stream, PngBitmapEncoderOptions.Default);
            var data = stream.ToArray();
            foreach (var key in covers.Append(cold).Append(icon)) File.WriteAllBytes(FileFor(key), data);
        }
        var scan = TrimAsync();
        wait(() => scan.IsCompleted);

        int baseline = Decodes();
        var list = covers.Select(key => Create(key.Url, width)).ToArray();
        var player = covers.Select(key => Create(key.Url, 288)).ToArray();
        // Simulate four stalled HTTP transfers while binding warm images.
        for (int i = 0; i < 4; i++) Network.Wait();
        try
        {
            for (int i = 0; i < count; i++)
            {
                panel.Children.Add(list[i]);
                panel.Children.Add(player[i]);
            }
            wait(() => Pending.Count == 0);
            check(list.All(image => image.Source is Bitmap), "Disk hits complete with every HTTP slot occupied");
        }
        finally { Network.Release(4); }
        Settle();
        int coldDecodes = Decodes() - baseline;
        check(coldDecodes == count && CachedBytes == bytes * count &&
            list.Zip(player).All(pair => pair.First.Source is Bitmap { PixelSize.Width: width } image &&
                image == pair.Second.Source),
            $"List and player share {count * 2} subscriptions across two widths with {coldDecodes} decodes and {CachedBytes} pixel bytes");
        panel.Children.Clear();

        baseline = Decodes();
        int hits = 0;
        for (int round = 0; round < rounds; round++)
        {
            foreach (var cover in covers)
            {
                var image = Create(cover.Url, 288);
                panel.Children.Add(image);
                var first = image.Source;
                SetUrl(image, cover.Url, width);
                SetUrl(image, cover.Url, 288);
                if (first != null && first == image.Source && Pending.Count == 0) hits++;
            }
            panel.Children.Clear();
        }
        Settle();
        check(hits == count * rounds && Decodes() == baseline && CachedBytes == bytes * count,
            $"Scroll back and resize reused {hits}/{count * rounds} covers synchronously with {Decodes() - baseline} additional decodes");
        var thumbnail = new RoomThumbnail();
        panel.Children.Add(thumbnail);
        SetUrl(thumbnail, covers[0].Url, width);
        int clears = 0, swaps = 0;
        thumbnail.PropertyChanged += (_, change) =>
        {
            if (change.Property != Image.SourceProperty) return;
            if (thumbnail.Source == null) clears++;
            else swaps++;
        };
        for (int i = 1; i <= 32; i++)
            SetUrl(thumbnail, covers[i%2].Url, width);
        check(swaps == 32 && clears == 0 && Pending.Count == 0 && Decodes() == baseline,
            $"32 cached room photo swaps have {clears} blank states and {Decodes() - baseline} new decodes");
        panel.Children.Clear();
        SetBackground(true);
        check(CachedBytes == MemoryBudget / bytes * bytes,
            $"Background eviction leaves {CachedBytes} idle pixel bytes under {MemoryBudget}");
        SetBackground(false);

        var failed = new RoomThumbnail();
        panel.Children.Add(failed);
        SetUrl(failed,"https://source.48.cn/offline-missing",480);
        Settle();
        bool retry = failed.Source == null && !string.IsNullOrEmpty(failed.Failure);
        SetUrl(failed,covers[^1].Url,width);
        Settle();
        check(retry && failed.Failure == null && failed.Source != null,
            "An unavailable photo shows retry and clears the error when the row is reused for a cached photo");
        panel.Children.Clear();

        baseline = Decodes();
        var resized = Create(cold.Url, 288);
        panel.Children.Add(resized);
        Settle();
        var smaller = cold with { Width = 288 };
        check(resized.Source is Bitmap { PixelSize.Width: 288 } && Decodes() - baseline == 1 && !File.Exists(FileFor(smaller)),
            "Cold player scales down an indexed list thumbnail offline without writing a duplicate");
        SetUrl(resized, cold.Url, width);
        Settle();
        check(resized.Source is Bitmap { PixelSize.Width: width } && !Cache.ContainsKey(smaller),
            "Growing a cover loads the full requested size and releases its redundant smaller copy");
        panel.Children.Clear();

        // An old disk hint must not bypass the age or decoder checks.
        var expired = new Key("https://example.invalid/expired", width);
        var broken = new Key("https://example.invalid/broken", width);
        File.Copy(FileFor(cold), FileFor(expired));
        File.WriteAllBytes(FileFor(broken), [1, 2, 3]);
        scan = TrimAsync();
        wait(() => scan.IsCompleted);
        File.SetLastWriteTimeUtc(FileFor(expired), DateTime.UtcNow.AddDays(-8));
        baseline = Decodes();
        var stale = Create(expired.Url, 288);
        var invalid = Create(broken.Url, 288);
        panel.Children.Add(stale);
        panel.Children.Add(invalid);
        Settle();
        check(stale.Source == null && invalid.Source == null && Decodes() - baseline == 1,
            "Expired disk candidates are skipped before decoding and corrupt thumbnails are rejected offline");
        panel.Children.Clear();

        var avatar = new Image();
        panel.Children.Add(avatar);
        SetRoomIcon(avatar, icon.Url, icon.RoomOwner);
        Settle();
        bool own = avatar.Source != null;
        SetRoomIcon(avatar, icon.Url, "9001");
        Settle();
        bool other = avatar.Source != null;
        SetUrl(avatar, icon.Url, 72);
        Settle();
        check(own && !other && avatar.Source == null, "Private room photos stay isolated from other accounts and smaller public avatars");
        panel.Children.Clear();

        CheckRoomPhotos(panel, check, wait, Settle);

        // Hold a request until after the purge, then deliver its result out of order.
        var room = new RoomIconCache(icon.RoomOwner);
        room.Set("12", icon.Url, RoomIconCache.Now);
        var saved = room.SaveAsync();
        wait(() => saved.IsCompleted);
        bool persisted = saved.IsCompletedSuccessfully && RoomIconCache.Open(icon.RoomOwner, RoomIconCache.Now).Get("12") == icon.Url;
        var pendingKey = new Key("https://example.invalid/late", 96);
        var late = new Request(pendingKey);
        using var cancellation = late.Cancel;
        Pending.Add(pendingKey, late);
        var target = Create(pendingKey.Url, pendingKey.Width);
        panel.Children.Add(target);
        bool subscribed = late.Readers.Count == 1;
        var purge = TrimAsync(true);
        SetUrl(target, pendingKey.Url, pendingKey.Width);
        Publish(late, new RenderTargetBitmap(new PixelSize(96, 96)));
        wait(() => purge.IsCompleted);
        Settle();
        var staleWrite = Task.Run(() =>
        {
            string temp = Path.Combine(Folder, Path.GetRandomFileName());
            File.WriteAllBytes(temp, [1]);
            try { return CommitFile(temp, FileFor(pendingKey), late.Generation); }
            finally { File.Delete(temp); }
        });
        wait(() => staleWrite.IsCompleted);
        saved = room.SaveAsync();
        wait(() => saved.IsCompleted);
        check(subscribed && persisted && purge.IsCompletedSuccessfully && cancellation.IsCancellationRequested &&
            target.Source == null && CachedBytes == 0 && staleWrite.IsCompletedSuccessfully && !staleWrite.Result &&
            saved.IsCompletedSuccessfully && !Directory.EnumerateFiles(Folder, "*.thumb").Any() &&
            !Directory.EnumerateFiles(Folder, "rooms-*.icons").Any(),
            "Clear rejects a late bitmap, thumbnail commit and old sidebar snapshot without reviving any cached files");
        panel.Children.Clear();
    }

    // There is no socket handler behind this client. Keep the real client's
    // offline guard in FetchAsync in place for all UI requests, including retries.
    private sealed class PhotoHandler(Func<HttpRequestMessage, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            return Task.FromResult(reply(request));
        }
    }

    private static HttpResponseMessage Redirect(HttpStatusCode status, string location) =>
        new(status) { Headers = { Location = new Uri(location, UriKind.RelativeOrAbsolute) } };

    private static async Task<bool> CheckBlockedRedirectsAsync(Uri source)
    {
        foreach (string target in new[]
        {
            "https://source.48.cn.invalid/a", "https://127.0.0.1/a", "https://user@source.48.cn/a",
            "https://source.48.cn:8443/a", "http://source.48.cn/a", "file:///a", "/loop"
        })
        {
            int calls = 0;
            int expected = target == "/loop" ? 6 : 1;
            using var client = new HttpClient(new PhotoHandler(_ => ++calls <= expected
                ? Redirect(HttpStatusCode.Found, target) : new HttpResponseMessage(HttpStatusCode.OK)));
            try
            {
                using var unexpected = await AttachmentHttp.GetAsync(client, source, default);
                return false;
            }
            catch (InvalidDataException) when (calls == expected) { }
        }
        return true;
    }

    private static void CheckRoomPhotos(StackPanel panel, Action<bool,string> check, Action<Func<bool>> wait, Action settle)
    {
        const string source = "https://source.48.cn/room/photo?sig=a%2Fb%2Bc%3D&v=1";
        const string relative = "media?sig=next%2Fpart%3D&v=2";
        const string final = "https://kd48-nosdn.yunxinsvr.com/id==/image?sig=last%2Bpart%3D&v=3";
        var chat = new Key(Normalize(source), 480);
        var album = new Key(Normalize(source + "&album=1"), 150);
        string FileFor(Key key) => Path.Combine(Folder, DiskName(key));
        var seen = new List<string>();
        bool safe = true;
        var download = Task.Run(async () =>
        {
            // Noise keeps this JPEG above the 64 KiB threshold for a file-backed buffer.
            using var pixels = new SKBitmap(1440, 720, SKColorType.Bgra8888, SKAlphaType.Opaque);
            new Random(48).NextBytes(pixels.GetPixelSpan());
            using var encoded = pixels.Encode(SKEncodedImageFormat.Jpeg, 80);
            byte[] jpeg = encoded.ToArray();
            using var client = new HttpClient(new PhotoHandler(request =>
            {
                seen.Add(request.RequestUri!.AbsoluteUri);
                var headers = request.Headers;
                safe &= request.Method == HttpMethod.Get && headers.UserAgent.Count > 0 &&
                    headers.Accept.Any(x => x.MediaType == "image/jpeg") && headers.Authorization == null &&
                    headers.Referrer == null && !headers.Contains("Cookie") && !headers.Contains("token") &&
                    !headers.Contains("pa") && !headers.Contains("appInfo");
                return seen.Count switch
                {
                    1 => Redirect(HttpStatusCode.Found, relative),
                    2 => Redirect(HttpStatusCode.TemporaryRedirect, final),
                    _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(jpeg) }
                };
            }));
            using var photo = await ReadRemoteAsync(client, chat, FileFor(chat), CacheGeneration, default);
            return (jpeg, photo.PixelSize, blocked: await CheckBlockedRedirectsAsync(new Uri(source)));
        });
        wait(() => download.IsCompleted);
        if (!download.IsCompletedSuccessfully)
        {
            check(false, $"Offline room photo request failed: {download.Exception?.GetBaseException().Message ?? "timeout"}");
            return;
        }
        var result = download.Result;
        bool saved = File.Exists(FileFor(chat)) && !File.Exists(FileFor(album));
        check(saved && result.jpeg.Length > 65536 && result.PixelSize == new PixelSize(480, 240) &&
            safe && seen.SequenceEqual([source, "https://source.48.cn/room/" + relative, final]),
            "Room photo follows 302 and 307, keeps each signed URL, sends image headers without credentials and caches a decoded JPEG");
        check(result.blocked, "Room photo rejects external, local, credentialed, alternate-port, insecure and looping redirects");
        if (!saved) return;

        File.Copy(FileFor(chat), FileFor(album));
        foreach (var key in new[] { chat, album })
        {
            var tile = Create(key.Url, key.Width);
            var preview = new Image();
            panel.Children.Add(tile);
            panel.Children.Add(preview);
            settle();
            var original = tile.Source;
            PreviewPhoto(preview, key.Url, 1440);
            panel.Children.Remove(tile);
            settle();
            check(original is Bitmap thumb && thumb.PixelSize.Width == key.Width &&
                ReferenceEquals(preview.Source, original) && tile.Source == null,
                $"Preview keeps the pinned {key.Width}px thumbnail when the original is unavailable and the tile detaches");
            File.WriteAllBytes(FileFor(key with { Width = 1440 }), result.jpeg);
            PreviewPhoto(preview, key.Url, 1440);
            settle();
            check(preview.Source is Bitmap { PixelSize.Width: 1440, PixelSize.Height: 720 },
                $"A retry upgrades the {key.Width}px preview to the full photo");
            panel.Children.Clear();
        }
    }
}
