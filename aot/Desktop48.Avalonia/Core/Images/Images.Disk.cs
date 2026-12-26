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
    // One bit per 16-bit filename prefix (8 KiB) built by the existing startup
    // trim. A collision can only cause an extra stat, never a false cache hit.
    // Exact lookups always work, even if another process writes to the folder.
    private static readonly int[] DiskHints = new int[2048];
    private static volatile bool _indexed;

    private static bool Hint(string name, bool remember)
    {
        if (name.Length < 4 || !ushort.TryParse(name.AsSpan(0, 4), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out var prefix)) return true;
        int mask = 1 << (prefix & 31);
        ref int word = ref DiskHints[prefix >> 5];
        if (remember) Interlocked.Or(ref word, mask);
        return (Volatile.Read(ref word) & mask) != 0;
    }

    private static string DiskName(Key key)
    {
        string prefix = key.RoomOwner == null ? "" : "room|" + key.RoomOwner + "|";
        // Earlier chat JPEGs lost their orientation on disk. Leave sidebar
        // avatars and unrelated feed thumbnails warm.
        if (key.Width is 150 or 480 or 1440) prefix = "upright|" + prefix;
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(prefix + key.Width + "|" + key.Url))) + ".thumb";
    }

    private static async Task<Bitmap?> ReadFileAsync(string file, Key key, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            var cached = new FileInfo(file);
            if (cached.Exists && cached.Length is > 0 and <= MaxDownload && cached.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-7))
            {
                await Decoders.WaitAsync(token);
                try
                {
                    using var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                    if (StartupProbe.Active && key.Url.StartsWith("https://example.invalid/room-cache-", StringComparison.Ordinal))
                        Interlocked.Increment(ref _roomDiskReads);
                    return Decode(input, key.Width, token);
                }
                finally { Decoders.Release(); }
            }
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { }
        return null;
    }

    private static async Task<Bitmap?> ReadCachedAsync(Key key, string file, CancellationToken token)
    {
        if (await ReadFileAsync(file, key, token) is { } exact) return exact;
        int larger = key.DiskAlternative;
        if (larger > 0)
        {
            string name = DiskName(key with { Width = larger });
            if ((!_indexed || Hint(name, false)) &&
                await ReadFileAsync(Path.Combine(Folder, name), key, token) is { } resized)
                return resized; // No second on-disk file or lifetime extension.
        }

        return null;
    }

    private static void Save(Bitmap bitmap, string file, int generation, CancellationToken token)
    {
        string temp = file + "." + Path.GetRandomFileName();
        try
        {
            Directory.CreateDirectory(Folder);
            bitmap.Save(temp, new JpegBitmapEncoderOptions { Quality = 88 });
            if (!token.IsCancellationRequested) CommitFile(temp, file, generation);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        finally
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    // Worker threads only. A clear either deletes the committed file or changes
    // the generation before the writer acquires the lock. Readers never lock.
    internal static bool CommitFile(string temp, string file, int generation)
    {
        lock (DiskCommit)
        {
            if (generation != CacheGeneration) return false;
            File.Move(temp, file, true);
            if (file.EndsWith(".thumb", StringComparison.Ordinal)) Hint(Path.GetFileName(file), true);
            return true;
        }
    }

    public static Task<long> TrimAsync(bool clear = false)
    {
        if (!clear) return Task.Run(() => TrimFiles(false));

        // Install the barrier before new requests can observe the new generation.
        var previous = _clearing;
        var done = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        _clearing = done.Task;
        Interlocked.Increment(ref _generation);
        var cancelled = Pending.Values.ToArray();
        Pending.Clear();
        foreach (var request in cancelled)
        {
            foreach (var reader in request.Readers) reader.Complete(request, null);
            request.Readers.Clear();
            request.Cancel.Cancel();
        }
        foreach (var entry in Cache.Values)
        {
            entry.Removed = true;
            if (entry.Pins == 0) entry.Bitmap.Dispose();
        }
        Cache.Clear();
        Idle.Clear();
        _bytes = 0;
        _ = Task.Run(async () =>
        {
            try
            {
                await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                lock (DiskCommit)
                {
                    Array.Clear(DiskHints);
                    done.SetResult(TrimFiles(true));
                }
            }
            catch (Exception error) { done.SetException(error); }
        });
        return done.Task;
    }

    private static long TrimFiles(bool clear)
    {
        long total = 0;
        try
        {
            var cutoff = DateTime.UtcNow.AddDays(-7);
            var folder = new DirectoryInfo(Folder);
            if (!folder.Exists) { _indexed = true; return 0; }
            var files = folder.EnumerateFiles("*.thumb").Concat(folder.EnumerateFiles("rooms-*.icons"));
            if (!clear) files = files.OrderByDescending(f => f.LastWriteTimeUtc);
            foreach (var file in files)
            {
                try
                {
                    if (clear || total + file.Length > 180L * 1048576 || file.LastWriteTimeUtc < cutoff)
                        file.Delete();
                    else
                    {
                        total += file.Length;
                        Hint(file.Name, true);
                    }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            _indexed = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return total;
    }
}

