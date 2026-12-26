using System.Buffers;
using Avalonia.Interactivity;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    // This task owns only files created by CacheClipAsync. Keep it from the
    // beginning of the download so a close cannot lose a just-written file.
    private Task<string>? _roomClip;
    private string? RoomFile => _roomClip is { IsCompletedSuccessfully: true } clip ? clip.Result : null;
    private Task _roomReaders = Task.CompletedTask;
    private bool OpeningRoomClip => Source.RoomVideo && !_ready && _jump == null && !SegmentedReplay;
    private static readonly Lazy<HttpClient> RoomClient = new(() => Pocket.NewClient(35,128));
    private const int MaxClipBytes = 128 * 1024 * 1024;

    internal void RetryRoomClip()
    {
        if (Source.RoomVideo && !_busy && !_closed && Retry.IsVisible) PlayClick(this,new RoutedEventArgs());
    }

    private static string ClipError() => Appearance.English
        ? "This video could not be loaded. Refresh the room or retry."
        : "暂时无法加载这条视频，请刷新房间或重试。";

    // Some attachment servers ignore Range requests. VLC can report Ended at
    // time zero for an MP4 whose index follows its last frame. Only on a failed
    // first open, stage one bounded file and let the demuxer seek locally.
    private async Task BufferRoomClipAsync()
    {
        if (_closed || _busy || !OpeningRoomClip || _roomClip != null) return;
        _busy = true;
        _ticker.Stop();
        Loading(Appearance.English ? "Buffering video…" : "正在缓冲聊天视频…");
        using var operation = _opening = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        try
        {
            var release = ReleasePlayer();
            var token = operation.Token;
            var address = Source.Address;
            _roomClip = Task.Run(() => CacheClipAsync(address,token), token);
            await _roomClip;
            if (_closed) return;
            await release.WaitAsync(TimeSpan.FromSeconds(8),token);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed) Finished(ClipError(),true);
            return;
        }
        finally { _opening = null; _busy = false; }
        if (!_closed) await InitializePlayer();
    }

    private static async Task<string> CacheClipAsync(Uri address,CancellationToken token)
    {
        if (!(StartupProbe.Active && !StartupProbe.Preview && address.IsLoopback) && !AttachmentHttp.Trusted(address))
            throw new InvalidDataException();
        using var response = await AttachmentHttp.GetAsync(RoomClient.Value,address,token,video:true).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        long? length = response.Content.Headers.ContentLength;
        if (length is 0 or > MaxClipBytes) throw new InvalidDataException();
        await using var source = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var path = Path.Combine(Path.GetTempPath(),$"Desktop48-clip-{Guid.NewGuid():N}.mp4");
        bool created = false;
        var block = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            await using var file = new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                65536,FileOptions.Asynchronous | FileOptions.SequentialScan);
            created = true;
            await source.ReadExactlyAsync(block.AsMemory(0,12),token).ConfigureAwait(false);
            // Never save HTML errors or playlists as executable local media.
            if (!IsClipHeader(block)) throw new InvalidDataException();
            await file.WriteAsync(block.AsMemory(0,12),token).ConfigureAwait(false);
            int count;
            while ((count = await source.ReadAsync(block.AsMemory(),token).ConfigureAwait(false)) > 0)
            {
                if (file.Position+count > MaxClipBytes) throw new InvalidDataException();
                await file.WriteAsync(block.AsMemory(0,count),token).ConfigureAwait(false);
            }
            if (length.HasValue && file.Position != length.Value) throw new InvalidDataException();
            token.ThrowIfCancellationRequested();
            return path;
        }
        catch
        {
            if (created) DeleteClip(path);
            throw;
        }
        finally { ArrayPool<byte>.Shared.Return(block); }
    }

    private static bool IsClipHeader(ReadOnlySpan<byte> data) => data.Length >= 12 &&
        (data[4..8].SequenceEqual("ftyp"u8) || data[4..8].SequenceEqual("moov"u8) ||
         data[4..8].SequenceEqual("mdat"u8) || data[..4] is [0x1a,0x45,0xdf,0xa3]);

    private static void DeleteClip(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void ReleaseRoomClip()
    {
        if (_roomClip is not { } clip) return;
        var readers = _roomReaders;
        _roomClip = null;
        _roomReaders = Task.CompletedTask;
        // Shutdown waits synchronously on the dispatcher. Download cancellation,
        // decoder teardown and file removal must all finish without pumping it.
        _ = TrackDisposal(Task.Run(async () =>
        {
            string file;
            try { file = await clip.ConfigureAwait(false); }
            // CacheClipAsync removes its partial file when the write fails.
            catch (Exception ex) when (ex is not OutOfMemoryException) { return; }
            await readers.ConfigureAwait(false);
            DeleteClip(file);
        }));
    }
}
