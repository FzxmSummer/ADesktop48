using System.Buffers;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Desktop48.Media;
using Desktop48.Social;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using SkiaSharp;

namespace Desktop48;

public static partial class Images
{
    private static async Task FetchAsync(Request request)
    {
        Bitmap? bitmap = null;
        SemaphoreSlim? held = null;
        var token = request.Cancel.Token;
        try
        {
            await PendingClear.WaitAsync(token).ConfigureAwait(false);
            // Cache hits never queue behind HTTP. Retain the winning slot until
            // publication so a busy UI cannot accumulate decoded native bitmaps.
            await DiskReads.WaitAsync(token).ConfigureAwait(false);
            held = DiskReads;
            string file = Path.Combine(Folder, DiskName(request.Key));
            bitmap = await Task.Run(() => ReadCachedAsync(request.Key, file, token), token).ConfigureAwait(false);
            if (bitmap == null)
            {
                held.Release();
                held = null;
                if (StartupProbe.Active && !StartupProbe.Preview)
                    throw new InvalidDataException("Offline thumbnail cache miss.");
                await Network.WaitAsync(token).ConfigureAwait(false);
                held = Network;
                bitmap = await ReadRemoteAsync(Client, request.Key, file, request.Generation, token).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !token.IsCancellationRequested)
        {
            // Never surface a signed URL, raw server body or local path.
            bool en = Appearance.English;
            request.Failure = ex switch
            {
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.Unauthorized }
                    => en ? "Access denied. Refresh the room." : "图片访问受限，请刷新房间后重试",
                HttpRequestException { StatusCode: System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Gone }
                    => en ? "The image is no longer available." : "服务器上找不到这张图片",
                OperationCanceledException => en ? "Image request timed out." : "图片加载超时",
                _ => en ? "Could not load the image." : "暂时无法加载这张图片"
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { /* A detached row no longer needs it. */ }

        try
        {
            await Dispatcher.UIThread.InvokeAsync(() => Publish(request, bitmap), DispatcherPriority.Background);
        }
        finally
        {
            request.Cancel.Dispose();
            held?.Release();
        }
    }

    private static void Publish(Request request, Bitmap? bitmap)
    {
        if (!Pending.TryGetValue(request.Key, out var current) || current != request)
        {
            bitmap?.Dispose();
            return;
        }
        Pending.Remove(request.Key);
        Entry? entry = null;
        if (bitmap != null && request.Readers.Count != 0 && request.Generation == _generation)
        {
            // Keep the bitmap alive if the first subscriber detaches in its callback.
            entry = new Entry(request.Key, bitmap) { Pins = 1 };
            Cache.Add(request.Key, entry);
            _bytes += entry.Bytes;
            if (request.Key.RoomOwner == null)
            {
                foreach (int width in SharedWidths)
                {
                    if (width >= request.Key.Width) break;
                    var smaller = request.Key with { Width = width };
                    if (request.Key.Covers(smaller) && Cache.TryGetValue(smaller, out var old) && old.Pins == 0)
                        Drop(old);
                }
            }
        }
        else bitmap?.Dispose();
        foreach (var reader in request.Readers.ToArray())
            reader.Complete(request, request.Generation == _generation ? entry : null);
        request.Readers.Clear();
        if (entry != null) Release(entry);
        Evict();
    }

    private static async Task<Bitmap> ReadRemoteAsync(HttpClient client, Key key, string file, int generation, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        var uri = new Uri(key.Url);
        int limit = key.Width is 150 or 480 or 1440 && AttachmentHttp.Trusted(uri) ? MaxRoomPhoto : MaxDownload;
        using var response = await AttachmentHttp.GetAsync(client, uri, timeout.Token);
        response.EnsureSuccessStatusCode();
        var length = response.Content.Headers.ContentLength;
        if (length > limit || length == 0) throw new InvalidDataException();
        await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var buffer = CreateBuffer(length);
        await CopyBoundedAsync(source, buffer, timeout.Token,limit);
        buffer.Position = 0;
        await Decoders.WaitAsync(token);
        try
        {
            var bitmap = Decode(buffer, key.Width, token);
            if (!token.IsCancellationRequested && generation == Volatile.Read(ref _generation))
                Save(bitmap, file, generation, token);
            return bitmap;
        }
        finally { Decoders.Release(); }
    }

    // A large or unbounded HTTP body is streamed to a private delete-on-close file, not an LOH array.
    private static Stream CreateBuffer(long? length)
    {
        if (length is > 0 and <= 65536) return new MemoryStream((int)length);
        try
        {
            Directory.CreateDirectory(Folder);
            return new FileStream(Path.Combine(Folder, Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.ReadWrite,
                FileShare.None, 65536, FileOptions.DeleteOnClose | FileOptions.Asynchronous | FileOptions.SequentialScan);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new MemoryStream(); }
    }

    private static async Task CopyBoundedAsync(Stream source, Stream target, CancellationToken token,int limit=MaxDownload)
    {
        var block = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            int count;
            while ((count = await source.ReadAsync(block.AsMemory(), token)) > 0)
            {
                if (target.Position + count > limit) throw new InvalidDataException();
                await target.WriteAsync(block.AsMemory(0, count), token);
            }
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
    }

    private static Bitmap Decode(Stream data, int width, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (StartupProbe.Active) Interlocked.Increment(ref _decodeCount);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException();
        var original = codec.Info;
        if (original.Width <= 0 || original.Height <= 0 || original.Width > 32768 || original.Height > 32768)
            throw new InvalidDataException();
        // Prefer the codec's subsampled JPEG/WebP decode. Limit full-size PNG/GIF allocations too.
        var origin = codec.EncodedOrigin;
        bool swap = OrientedBitmap.SwapsAxes(origin);
        double scale = Math.Min(1, Math.Min((double)width / (swap ? original.Height : original.Width),
            2560d / (swap ? original.Width : original.Height)));
        int w = Math.Max(1, (int)Math.Round(original.Width * scale));
        int h = Math.Max(1, (int)Math.Round(original.Height * scale));
        var sampled = codec.GetScaledDimensions((float)scale);
        if (sampled.Width < 1 || sampled.Height < 1 || (long)sampled.Width * sampled.Height > 8_388_608)
            throw new InvalidDataException();
        var info = new SKImageInfo(sampled.Width, sampled.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var decoded = SKBitmap.Decode(codec, info) ?? throw new InvalidDataException();
        token.ThrowIfCancellationRequested();
        using var resized = sampled.Width == w && sampled.Height == h ? null :
            decoded.Resize(new SKSizeI(w, h), new SKSamplingOptions(SKFilterMode.Linear));
        token.ThrowIfCancellationRequested();
        return OrientedBitmap.Create(resized ?? decoded,origin);
    }

}
