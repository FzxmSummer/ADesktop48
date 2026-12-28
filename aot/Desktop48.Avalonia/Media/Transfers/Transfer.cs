using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

// All commands and bindings live on the dispatcher. At most one worker owns the
// partial file. Its result is published only AFTER closing IO and releasing the slot.
internal sealed class Transfer(StreamSource source, string folder) : INotifyPropertyChanged
{
    private sealed record Snapshot(string Message, double? Percent = null, string? FileName = null, bool Paused = false, RecycleTarget? Saved = null);
    private enum Intent { Run, Pause, Stop, Remove }
    private static readonly SemaphoreSlim DownloadSlots = new(3, 3);
    private static readonly SemaphoreSlim RecordingSlots = new(3, 3);
    private static readonly char[] InvalidCharacters = Path.GetInvalidFileNameChars();
    private CancellationTokenSource? _cancel;
    private volatile Intent _intent;
    private Snapshot _current = new("等待中");
    private PartialDownload? _partial;
    private long? _total;
    private RangeConditionHeaderValue? _validator;
    private bool _segmented = IsManifest(source.Address);
    private int _generation;
    private static bool IsManifest(Uri uri) => Path.GetExtension(uri.AbsolutePath).ToLowerInvariant() is ".m3u8" or ".mpd";

    public event PropertyChangedEventHandler? PropertyChanged;
    internal event Action? StateChanged;
    public StreamSource Source => source;
    public string Folder => folder;
    public string Title => source.Title;
    public bool IsRecording => source.Live;
    public string Kind => source.Live ? "录制" : "下载";
    public string Detail => Removing ? "正在删除…" : Active && _intent != Intent.Run
        ? _intent == Intent.Pause ? "正在暂停…" : "正在停止…" : _current.Message;
    public string? Result => _current.FileName;
    public double Percent => _current.Percent ?? 0;
    public bool Indeterminate => Active && _current.Percent is null && _intent == Intent.Run;
    internal bool Capturing { get; private set; }
    public bool Active { get; private set; } = true;
    public bool Paused => _current.Paused;
    public bool Removing => _intent == Intent.Remove;
    public bool CanAct => !Removing && (!Active || _intent == Intent.Run);
    public string DeleteTip => Result != null
        ? (Appearance.English ? "Move the saved file to the Recycle Bin" : "将已保存的文件移至回收站")
        : (Appearance.English ? "Discard this task and any partial file" : "删除此任务及未完成的文件");
    public bool CanRemove => !Removing && !(source.Live && Active);
    public bool Finished => !Active && !Paused && !Removing;
    public string ActionText => Active ? (source.Live || _segmented ? "停止" : "暂停") :
        Paused ? (_partial is { Length: > 0 } && _validator == null ? "重新下载" : "继续") :
        Result != null ? "播放" : _segmented && !source.Live ? "重新下载" : "重试";
    public Task Completion { get; private set; } = Task.CompletedTask;
    internal static int FreeSlots => DownloadSlots.CurrentCount;
    internal string? PartialPath => _partial?.Path;

    private void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));

    public void Start()
    {
        if (Removing || _cancel != null || Result != null) return;
        var resume = !Active;
        if (resume)
        {
            Active = true;
            _intent = Intent.Run;
            _current = new("等待中", _current.Percent);
        }
        _cancel = new();
        var token = _cancel.Token;
        int generation = ++_generation;
        Completion = Task.Run(async () =>
        {
            var result = await RunAsync(generation, token);
            Dispatcher.UIThread.Post(() => Finish(generation, result));
        });
        if (resume) { Refresh(); StateChanged?.Invoke(); }
    }

    public void Pause()
    {
        if (!CanAct || !Active) return;
        if (source.Live || _segmented) { Cancel(); return; }
        _intent = Intent.Pause;
        _cancel?.Cancel();
        Refresh();
    }

    public void Cancel()
    {
        if (!Active || Removing) return;
        _intent = Intent.Stop;
        _cancel?.Cancel();
        Refresh();
    }

    // Cleanup also handles a move that won the race with cancellation.
    internal void Remove()
    {
        if (!CanRemove) return;
        _intent = Intent.Remove;
        _cancel?.Cancel();
        Refresh();
        if (_cancel == null) BeginCleanup();
    }

    // Only an isolated diagnostic may simulate a move. The production path always
    // uses the same identity checks and Recycle Bin operation as Resources.
    internal RecycleTarget? SavedTarget => _current.Saved;

    internal void FollowRename(RecycleTarget before, RecycleTarget after)
    {
        if (!Finished || _current.Saved is not { } saved || saved.Volume!=before.Volume ||
            saved.FileId!=before.FileId || saved.Created!=before.Created ||
            !string.Equals(Result,before.File.FileName,StringComparison.OrdinalIgnoreCase)) return;
        _current=_current with { FileName=after.File.FileName, Saved=after };
        Refresh();
    }

    internal Func<string, bool>? RecycleSimulation { private get; set; }

    private async Task RecycleAsync(RecycleTarget? target)
    {
        RecycleResult result;
        try
        {
            result = target == null ? RecycleResult.Unavailable :
                await ResourceRecycle.RunAsync(target, RecycleSimulation).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { result = RecycleResult.Failed; }
        Dispatcher.UIThread.Post(() =>
        {
            Completion = Task.CompletedTask;
            if (result is RecycleResult.Recycled or RecycleResult.IndexError)
            {
                MediaHub.Forget(this);
                DownloadIndex.NotifyChanged();
                if (result == RecycleResult.IndexError && !StartupProbe.Active)
                    AppState.Notify(Appearance.English ? "File recycled. Could not update the resource index." : "文件已回收，资源索引更新失败。");
                return;
            }
            _intent = Intent.Run;
            _current = _current with { Message = "文件已更改、被占用或无法回收，请检查目录。" };
            Refresh();
            StateChanged?.Invoke();
        });
    }

    internal Task ShutdownAsync()
    {
        Cancel();
        var pending = Completion;
        return Task.Run(async () =>
        {
            await pending;
            if (_partial != null) DiscardPartial();
        });
    }

    private void BeginCleanup()
    {
        if (Result != null) { Completion = RecycleAsync(_current.Saved); return; }
        if (_partial == null) { MediaHub.Forget(this); return; }
        Completion = Task.Run(() =>
        {
            bool deleted = DiscardPartial();
            Dispatcher.UIThread.Post(() =>
            {
                Completion = Task.CompletedTask;
                if (deleted) MediaHub.Forget(this);
                else
                {
                    _intent = Intent.Run;
                    _current = new("临时文件被占用，关闭占用后重试删除。", Percent, Paused: true);
                    Refresh();
                    StateChanged?.Invoke();
                }
            });
        });
    }

    private bool DiscardPartial()
    {
        if (_partial != null && !_partial.TryDelete()) return false;
        _partial = null;
        _validator = null;
        _total = null;
        return true;
    }

    private void Finish(int generation, Snapshot result)
    {
        if (generation != _generation) return;
        _cancel?.Dispose();
        _cancel = null;
        Completion = Task.CompletedTask;
        Active = false;
        Capturing=false;
        _current = result;
        if (Removing) { StateChanged?.Invoke(); BeginCleanup(); return; }
        _intent = Intent.Run;
        Refresh();
        StateChanged?.Invoke();
    }

    private void Report(int generation, Snapshot update, bool manifest = false,bool capturing=false)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!Active || generation != _generation || _intent != Intent.Run) return;
            _current = update;
            if (capturing && !Capturing) { Capturing=true; StateChanged?.Invoke(); }
            if (manifest) { _segmented = true; Refresh(); return; }
            if (PropertyChanged is not { } changed) return;
            changed(this, new(nameof(Detail)));
            changed(this, new(nameof(Percent)));
            changed(this, new(nameof(Indeterminate)));
        }, DispatcherPriority.Background);
    }

    private Snapshot PausedState(string? reason = null)
    {
        var size = _partial?.Length ?? 0;
        var text = reason ?? (size > 0 && _validator == null ? "已暂停，服务器无法验证续传" : "已暂停");
        var detail = size == 0 ? text : $"{text}  ·  {Size(size)}" + (_total > 0 ? $" / {Size(_total.Value)}" : "");
        return new(detail, _total > 0 ? Math.Min(100, size * 100d / _total.Value) : 0, Paused: true);
    }

    private async Task<Snapshot> RunAsync(int generation, CancellationToken token)
    {
        var slots = source.Live ? RecordingSlots : DownloadSlots;
        bool acquired = false;
        string? recording = null;
        CommentCapture? capture = null;
        try
        {
            if (_intent != Intent.Run) throw new OperationCanceledException();
            await slots.WaitAsync(token);
            acquired = true;
            token.ThrowIfCancellationRequested();
            Directory.CreateDirectory(folder);
            Report(generation, new("正在连接…", _current.Percent));
            string? format = null;
            if (!source.Live && !_segmented)
                format = await CopyFileAsync(generation, token);
            bool interrupted = false;
            if (format == null)
            {
                token.ThrowIfCancellationRequested();
                if (!DiscardPartial()) throw new IOException();
                if (!source.Live) Report(generation, new("分段视频，停止后需重新下载"), true);
                string candidate = PartialDownload.NewPath(folder);
                using (File.Open(candidate, FileMode.CreateNew, FileAccess.Write)) { }
                recording = candidate;
                try { await RecordAsync(recording, generation, token, c=>capture=c); }
                catch (InvalidDataException) when (source.Live && File.Exists(recording) && new FileInfo(recording).Length > 0)
                {
                    interrupted = true;
                }
                format = ".ts";
            }
            if (!source.Live) token.ThrowIfCancellationRequested();
            var temp = recording ?? _partial!.Path;
            long size = new FileInfo(temp).Length;
            if (size == 0 && token.IsCancellationRequested) throw new OperationCanceledException(token);
            if (size == 0) throw new InvalidDataException("未收到媒体数据，请刷新地址后重试。");
            var title = new string(source.Title.Where(c => !InvalidCharacters.Contains(c)).Take(72).ToArray()).Trim(' ', '.');
            var path = Path.Combine(folder, $"{DateTime.Now:yyyyMMdd_HHmmss_fff}_{title}{format}");
            if (File.Exists(path)) path = Path.Combine(folder, $"{Guid.NewGuid():N}_{title}{format}");
            File.Move(temp, path);
            _partial = null;
            recording = null;
            _validator = null;
            // Bind the row to the finished file before notifying viewers or players.
            var target = ResourceRecycle.CaptureDownload(path, size);
            if (capture!=null) CommentArchive.Store(new FileInfo(path),capture.Finish());
            DownloadIndex.Register(path);
            if (!source.Live && AppState.Settings.ArchiveComments && source.Comments is { } comments)
                _ = CommentArchive.SaveReplayAsync(path,comments);
            var message = interrupted ? "直播中断，已保存录制片段" : "已保存";
            return new($"{message}  ·  {Size(size)}", 100, path, Saved: target);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (_intent == Intent.Pause && recording == null) return PausedState();
            var reason = _intent != Intent.Run ? "已取消" : ex switch
            {
                OperationCanceledException => "连接超时，请重试。",
                HttpRequestException { StatusCode: { } code } => $"服务器返回 {(int)code}，请刷新地址后重试。",
                HttpRequestException => "无法连接服务器，请检查网络。",
                UnauthorizedAccessException => "无权写入文件夹，请在设置中更改下载路径。",
                InvalidDataException => ex.Message,
                IOException => "读写失败，请检查目标文件夹、磁盘空间和网络。",
                _ => $"无法完成任务（{ex.GetType().Name}）。"
            };
            if (_intent == Intent.Run && _partial is { Length: > 0 }) return PausedState(reason);
            if (_intent != Intent.Remove && !DiscardPartial()) return PausedState("临时文件被占用，关闭占用后重试删除。");
            return new(reason);
        }
        finally
        {
            capture?.Dispose();
            if (recording != null)
            {
                // A failed final rename must never discard an otherwise valid live recording.
                try { if (!source.Live || !File.Exists(recording) || new FileInfo(recording).Length == 0) File.Delete(recording); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (acquired) slots.Release();
        }
    }

    private static RangeConditionHeaderValue? Validator(HttpResponseMessage response)
    {
        if (response.Headers.ETag is { IsWeak: false } tag) return new(tag);
        if (response.Headers.ETag == null && response.Content.Headers.LastModified is { } date) return new(date);
        return null;
    }

    // Only append after a matching, complete 206 range and a validator. A server
    // ignoring the range returns the full body, which safely replaces our prefix.
    private async Task<string?> CopyFileAsync(int generation, CancellationToken token)
    {
        long offset = _validator == null ? 0 : _partial?.Length ?? 0;
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, source.Address);
            request.Headers.UserAgent.ParseAdd(StreamSource.Agent);
            request.Headers.Referrer = source.Referer;
            request.Headers.AcceptEncoding.ParseAdd("identity");
            if (offset > 0)
            {
                request.Headers.Range = new(offset, null);
                request.Headers.IfRange = _validator;
            }
            using var response = await MediaHub.Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            var headers = response.Content.Headers;
            var validator = Validator(response);
            var range = headers.ContentRange;
            bool partial = response.StatusCode == HttpStatusCode.PartialContent;
            if (offset > 0 && (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable ||
                partial && (range?.Unit != "bytes" || range.From != offset || range.Length == null ||
                range.To != range.Length - 1 || (_total.HasValue && range.Length != _total) ||
                headers.ContentLength is { } remaining && remaining != range.Length - offset ||
                !Equals(_validator, validator))))
            {
                offset = 0;
                continue;
            }
            response.EnsureSuccessStatusCode();
            if (partial && offset == 0 || !partial && response.StatusCode != HttpStatusCode.OK)
                throw new InvalidDataException("数据不完整，请重试。");
            var type = headers.ContentType?.MediaType?.ToLowerInvariant();
            if (type?.Contains("mpegurl") == true || type == "application/dash+xml" ||
                response.RequestMessage?.RequestUri is { } target && IsManifest(target)) return null;
            if (type is "text/html" or "application/json" || headers.ContentLength == 0)
                throw new InvalidDataException("地址已失效，请刷新列表后重试。");
            await using var input = await response.Content.ReadAsStreamAsync(token);
            token.ThrowIfCancellationRequested();
            _partial ??= new PartialDownload(folder);
            await using var file = _partial.Writer(partial);
            _total = partial ? range!.Length : headers.ContentLength;
            _validator = validator;
            Report(generation, new(!partial && Percent > 0 ? "源文件已变化或不支持续传，正在重新下载" : "正在下载",
                _total > 0 ? file.Position * 100d / _total : null));
            using var stall = CancellationTokenSource.CreateLinkedTokenSource(token);
            var clock = Stopwatch.StartNew();
            var buffer = ArrayPool<byte>.Shared.Rent(65536);
            try
            {
                stall.CancelAfter(30000);
                while (true)
                {
                    int count = await input.ReadAsync(buffer, stall.Token);
                    if (count == 0) break;
                    // Finish the current 64 KiB write before capturing the exact resume position.
                    await file.WriteAsync(buffer.AsMemory(0, count));
                    _partial.Length = file.Position;
                    token.ThrowIfCancellationRequested();
                    if (clock.ElapsedMilliseconds < 400) continue;
                    stall.CancelAfter(30000);
                    var message = _total > 0 ? $"{Size(file.Position)} / {Size(_total.Value)}" : Size(file.Position);
                    Report(generation, new(message, _total > 0 ? file.Position * 100d / _total : null));
                    clock.Restart();
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buffer); }
            if (_total != null && file.Position != _total) throw new InvalidDataException("数据不完整，请重试。");
            return Extension(Path.GetExtension(source.Address.AbsolutePath).ToLowerInvariant(), type);
        }
    }

    private static string Extension(string extension, string? type)
    {
        return extension switch
        {
            ".mp4" or ".mp3" or ".m4a" or ".aac" or ".ts" or ".flv" or ".mkv" or ".webm" or ".wav" or ".flac" or ".ogg" or ".amr"
                or ".opus" or ".mov" or ".m4v" => extension,
            _ => type switch
            {
                "audio/mpeg" => ".mp3",
                "audio/mp4" => ".m4a",
                "audio/aac" or "audio/aacp" or "audio/x-aac" => ".aac",
                "audio/ogg" => ".ogg",
                "audio/opus" => ".opus",
                "audio/amr" => ".amr",
                "audio/wav" or "audio/x-wav" => ".wav",
                "audio/flac" or "audio/x-flac" => ".flac",
                "video/webm" => ".webm",
                "video/quicktime" => ".mov",
                "video/x-flv" => ".flv",
                _ => ".mp4"
            }
        };
    }

    // Remux without transcoding into MPEG-TS. TS is playable after the user ends a recording.
    private async Task RecordAsync(string path, int generation, CancellationToken token, Action<CommentCapture> start)
    {
        using var lease = await MediaHub.AcquireRecorderAsync();
        var engine = lease.Engine;
        token.ThrowIfCancellationRequested();
        // Use the same bounded, paired A/V requests as playback for supported
        // live DASH streams. Close the local endpoint before waiting on VLC.
        using var dash=source.Live ? await DashWindow.TryOpen(source,token).ConfigureAwait(false) : null;
        token.ThrowIfCancellationRequested();
        using var player = new MediaPlayer(engine);
        var input=dash==null ? source : source with { Address=dash.Local,Referer=null };
        using var media = input.Open(engine);
        media.AddOption($":sout=#std{{access=file,mux=ts,dst=\"{path.Replace('\\', '/')}\"}}");
        if (!player.Play(media)) throw new InvalidDataException("无法打开媒体流。");
        try
        {
            var idle = Stopwatch.StartNew();
            long last = 0;
            while (!token.IsCancellationRequested)
            {
                try { await Task.Delay(400, token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                if (player.State == VLCState.Ended) break;
                if (player.State is VLCState.Error or VLCState.Stopped)
                    throw new InvalidDataException("媒体流异常中断，请刷新地址后重试。");
                var size = File.Exists(path) ? new FileInfo(path).Length : 0;
                if (size>0 && last==0 && source.Live && AppState.Settings.ArchiveComments && CommentCapture.Key(source) is { } key)
                    start(new CommentCapture(key));
                if (size > last) idle.Restart();
                if (idle.Elapsed > TimeSpan.FromSeconds(45)) throw new InvalidDataException("长时间未收到数据，请重试。");
                last = size;
                var state = source.Live ? "正在录制" : "分段视频，停止后需重新下载";
                Report(generation, new($"{state}  ·  {Size(size)}", !source.Live && player.Length > 0 ? player.Position * 100d : null),capturing:source.Live && size>0);
            }
        }
        finally { dash?.Dispose(); player.Stop(); }
    }

    private static string Size(long bytes) => bytes >= 1L << 30 ? $"{bytes / 1073741824d:F2} GB" :
        bytes >= 1 << 20 ? $"{bytes / 1048576d:F1} MB" : $"{bytes / 1024d:F0} KB";
}
