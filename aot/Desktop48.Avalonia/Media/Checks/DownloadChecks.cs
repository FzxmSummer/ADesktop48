using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Media;

// Explicit diagnostic command only. Loopback payloads are deterministic bytes.
// No remote media, account or real download directory is accessed.
internal static class DownloadChecks
{
    public static int Run(bool english = false)
    {
        var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"Desktop48-downloads-{Environment.ProcessId}")).FullName;
        var folder = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        StartupProbe.Testing(folder);
        if (english) File.WriteAllText(Path.Combine(folder, "appearance.json"), """{"English":true,"Dark":true}""");
        using var log = new StreamWriter(Path.Combine(root, "downloads.txt")) { AutoFlush = true };
        void Check(bool ok, string name)
        {
            log.WriteLine((ok ? "PASS " : "FAIL ") + name);
            if (!ok) throw new InvalidOperationException(name);
        }
        try
        {
            Program.Configure().SetupWithoutStarting();
            using var server = new Fixture();
            Transfer New(string route, string name = "周末剧场 · 公演回放")
            {
                var item = new Transfer(new StreamSource(name, server.Uri(route), false), folder);
                MediaHub.Register(item);
                item.Start();
                return item;
            }
            void Partial(Transfer t, long size = 262144)
            {
                Wait(() => !t.Active || (t.PartialPath is { } path && File.Exists(path) && new FileInfo(path).Length >= size));
                if (!t.Active) throw new InvalidOperationException("Before pause: " + t.Detail);
            }
            void Remove(Transfer t)
            {
                t.Remove();
                Wait(() => !MediaHub.Transfers.Contains(t));
            }
            string[] Parts() => Directory.GetFiles(folder, "*.part");
            foreach (var mode in new[] { "range", "ignore", "changed", "invalid", "noTag", "reject" })
            {
                server.LastRange = -1;
                server.Fast = false;
                var t = New(mode);
                Partial(t);
                t.Pause();
                Wait(() => t.Paused && server.Open == 0);
                var path = t.PartialPath!;
                using var guard = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None);
                var length = guard.Length;
                guard.Dispose();
                Check(length > 0 && t.Percent is > 0 and < 100 && !MediaHub.HasActiveTasks &&
                    MediaHub.HasPendingTasks && Transfer.FreeSlots == 3 && t.Completion == Task.CompletedTask,
                    mode + " pause releases connection, file, slot and worker");
                MediaHub.ClearHistory();
                Check(MediaHub.Transfers.Contains(t), "Clear history preserves paused task");
                server.Fast = true;
                t.Start();
                t.Start();
                Wait(() => !t.Active);
                Check(t.Result is { } file && server.Match(file, mode == "changed") && Parts().Length == 0 &&
                    server.LastRange == (mode == "noTag" ? -1 : length), mode + " verified byte for byte after resume or safe restart: " + t.Detail);
                var result = t.Result!;
                if (mode == "range")
                {
                    var bin = Path.Combine(Directory.CreateDirectory(Path.Combine(folder,"test-bin")).FullName, "recycled.bin");
                    var current = ResourceRecycle.CaptureDownload(result,new FileInfo(result).Length);
                    Check(t.SavedTarget != null && current == t.SavedTarget, $"Saved identity {t.SavedTarget != null}, current {current != null}, equal {current == t.SavedTarget}");
                    Check(CommentArchive.Store(new FileInfo(result),[new(260,"test")]),"Save a comment for the completed transfer");
                    Check(ResourceRecycle.Rename(current!,"../escape",out _)==RenameStatus.Invalid &&
                        ResourceRecycle.Rename(current!,"con",out _)==RenameStatus.Invalid && File.Exists(result),
                        "Rename rejects paths and reserved device names");
                    var renamed=ResourceRecycle.Rename(current!,"已更名",out var next);
                    Check(renamed==RenameStatus.Success && next!=null,"Rename a completed file in place: "+renamed);
                    t.FollowRename(current!,next!);
                    Check(t.Result==next!.File.FileName && !File.Exists(result) && t.SavedTarget==ResourceRecycle.Inspect(next.File) &&
                        CommentArchive.Available(new FileInfo(t.Result)) && !File.Exists(CommentArchive.Address(result)),
                        "Saved identity, transfer playback path and comment archive follow rename");
                    result=t.Result!;
                    t.RecycleSimulation = path => { log.WriteLine("Authorized test file"); File.Move(path, bin); return true; };
                    Remove(t);
                    Check(File.Exists(bin) && !File.Exists(result) && new FileInfo(Path.Combine(folder,"downloads.jsonl")).Length == 0,
                        "Delete moves the saved file and removes the index entry");
                    File.Delete(bin);
                }
                else
                {
                    if (mode == "changed")
                    {
                        File.Move(result,result+".old");
                        File.WriteAllText(result,"replacement");
                        t.RecycleSimulation = _ => throw new InvalidOperationException();
                        t.Remove();
                        Wait(() => !t.Removing);
                        Check(File.ReadAllText(result) == "replacement" && MediaHub.Transfers.Contains(t),
                            "Delete refuses a replacement at a completed download path");
                        File.Delete(result+".old");
                    }
                    MediaHub.ClearHistory();
                    Check(!MediaHub.Transfers.Contains(t) && File.Exists(result), "Clear history preserves the saved file");
                    File.Delete(result);
                }
            }
            server.Fast = false;
            var group = Enumerable.Range(0, 3).Select(i => New("range", $"离线回放 · 第 {i+1} 场")).ToArray();
            foreach (var t in group) Partial(t);
            var queued = New("queue");
            queued.Pause();
            Wait(() => queued.Paused);
            Check(Transfer.FreeSlots == 0 && queued.PartialPath == null, "Queued pause does not open a file");
            Remove(queued);
            int lastCount = -1;
            void Observe() => lastCount = MediaHub.Transfers.Count(x => x.Active);
            MediaHub.ActivityChanged += Observe;
            var dismissed = New("queue-remove");
            Remove(dismissed);
            MediaHub.ActivityChanged -= Observe;
            Check(lastCount == 3, "Removing a waiting transfer immediately corrects the activity badge");
            foreach (var t in group) t.Pause();
            Wait(() => group.All(t => t.Paused) && server.Open == 0);
            Check(Transfer.FreeSlots == 3 && Parts().Length == 3, "All three slots returned while paused");
            var windows = Enumerable.Range(0, 6).Select(_ => OpenAndClose()).ToList();
            Render(root, group[2], Check);
            foreach (var t in group) if (MediaHub.Transfers.Contains(t)) Remove(t);
            Check(Parts().Length == 0, "Paused task removal clears its own partial file");

            var busy = New("busy");
            Partial(busy);
            busy.Pause();
            Wait(() => busy.Paused);
            using (var locked = File.OpenRead(busy.PartialPath!))
            {
                busy.Remove();
                Wait(() => !busy.Removing);
                Check(busy.Paused && busy.CanRemove && MediaHub.Transfers.Contains(busy), "Sharing violation keeps a retryable row");
            }
            Remove(busy);
            var changed = New("range");
            Partial(changed);
            changed.Pause();
            Wait(() => changed.Paused);
            var replaced = changed.PartialPath!;
            File.Move(replaced, replaced + ".old");
            File.WriteAllText(replaced, "not a download");
            Remove(changed);
            Check(File.ReadAllText(replaced) == "not a download", "Replacement file at old path is untouched");
            File.Delete(replaced);
            File.Delete(replaced + ".old");
            var racing = New("range");
            Partial(racing);
            racing.Pause();
            Remove(racing);
            var running = New("range");
            Partial(running);
            Remove(running);
            Wait(() => server.Open == 0);
            Check(Parts().Length == 0 && MediaHub.Transfers.Count == 0 && Transfer.FreeSlots == 3, "Delete while pausing and running leaves no orphan");
            var quit = New("quit");
            Partial(quit);
            quit.Pause();
            Wait(() => quit.Paused);
            quit.ShutdownAsync().GetAwaiter().GetResult();
            Remove(quit);
            Check(Parts().Length == 0, "Confirmed exit clears paused temporary data");

            for (int i = 0; i < 115; i++)
            {
                var empty = new Transfer(new StreamSource($"Sample {i}", server.Uri("cancel"), false), folder);
                MediaHub.Register(empty);
                empty.Cancel();
                empty.Start();
            }
            Wait(() => !MediaHub.HasActiveTasks);
            Check(MediaHub.Transfers.Count == MediaHub.HistoryLimit, "Finished history bounded at 100");
            Render(root, MediaHub.Transfers[0], Check, true);
            MediaHub.ClearHistory();
            Check(!MediaHub.EngineCreated, "Direct downloads never initialize LibVLC");
            Stress(root, folder, server, Check, log);
            Check(windows.All(x => !x.IsAlive), $"Repeated task panels retained: {windows.Count(x => x.IsAlive)} of 6");
            var first = MediaHub.AcquireRecorderAsync().GetAwaiter().GetResult();
            var second = MediaHub.AcquireRecorderAsync().GetAwaiter().GetResult();
            first.Dispose();
            Check(first.Engine == second.Engine && second.Engine.NativeReference != 0, "Concurrent remux jobs share a live engine");
            second.Dispose();
            Check(!MediaHub.EngineCreated && second.Engine.NativeReference == 0, "Last remux releases transfer-only LibVLC");
            using (var recording = MediaHub.AcquireRecorderAsync().GetAwaiter().GetResult())
                Check(recording.Engine == MediaHub.GetEngineAsync().GetAwaiter().GetResult(), "A player joins a recording safely");
            Check(MediaHub.EngineCreated && MediaHub.GetEngineAsync().Result.NativeReference != 0, "Recorder teardown preserves active playback engine");
            return 0;
        }
        catch (Exception ex)
        {
            log.WriteLine(ex);
            foreach (var t in MediaHub.Transfers.Take(5)) log.WriteLine($"{t.Title}: {t.Detail} {t.PartialPath}");
            return 2;
        }
        finally { MediaHub.Shutdown(); }
    }

    private static void Wait(Func<bool> ready)
    {
        var watch = Stopwatch.StartNew();
        do
        {
            Dispatcher.UIThread.RunJobs();
            if (ready()) return;
            Thread.Sleep(2);
        } while (watch.ElapsedMilliseconds < 6000);
        throw new TimeoutException("Download check");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference OpenAndClose()
    {
        var window=new TasksPanel();
        using var host=new EmbeddableControlRoot { Content=window,Width=TasksPanel.PanelWidth,Height=430 };
        host.Prepare();
        window.UpdateLayout();
        host.Content=null;
        Dispatcher.UIThread.RunJobs();
        return new WeakReference(window);
    }

    private static void Render(string dir, Transfer t, Action<bool, string> check, bool many = false)
    {
        var root=new TasksPanel();
        int w=TasksPanel.PanelWidth, h=470;
        var frame = new Border { Child = root, Background = Skin.Canvas, Width = w, Height = h };
        using var surface = new EmbeddableControlRoot { Content = frame, Width = w, Height = h };
        surface.Prepare();
        void Layout()
        {
            for (int i = 0; i < 4; i++) { Dispatcher.UIThread.RunJobs(); root.UpdateLayout(); }
        }
        void Click(string label, Transfer? row = null)
        {
            var button = root.GetVisualDescendants().OfType<Button>().First(b => b.IsEffectivelyVisible &&
                b.Content as string == Ui.L(label) && (row == null || b.DataContext == row));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
        }
        Layout();
        if (many)
        {
            var count = root.GetVisualDescendants().OfType<ProgressBar>().Count();
            check(count is > 0 and < 12, $"Virtualized transfer history: {count} of 100 rows realized");
        }
        using var image = new RenderTargetBitmap(new PixelSize(w,h));
        image.Render(frame);
        image.Save(Path.Combine(dir, many ? "History.png" : "Paused.png"), PngBitmapEncoderOptions.Default);
        if (!many)
        {
            string path = t.PartialPath!;
            Click("删除", t);
            Wait(() => !MediaHub.Transfers.Contains(t));
            check(!File.Exists(path), "One click removes only the selected task");
        }
        surface.Content = null;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Cycle(string folder, Fixture server)
    {
        var t = new Transfer(new StreamSource("Offline", server.Uri("range"), false), folder);
        MediaHub.Register(t);
        t.Start();
        Wait(() => t.PartialPath is { } path && File.Exists(path) && new FileInfo(path).Length >= 262144);
        t.Pause();
        Wait(() => t.Paused && server.Open == 0);
        t.Remove();
        Wait(() => !MediaHub.Transfers.Contains(t));
        return new WeakReference(t);
    }

    private static void Stress(string root, string folder, Fixture server, Action<bool,string> check, StreamWriter log)
    {
        using var process = Process.GetCurrentProcess();
        using var csv = new StreamWriter(Path.Combine(root, "memory.csv"));
        csv.WriteLine("Stage,Cycles,WorkingSetMiB,PrivateMiB,ManagedMiB,Handles,OpenConnections,FreeSlots,PartFiles");
        void Sample(string stage, int cycle)
        {
            process.Refresh();
            var line = FormattableString.Invariant($"{stage},{cycle},{process.WorkingSet64/1048576d:F2},{process.PrivateMemorySize64/1048576d:F2},{GC.GetTotalMemory(false)/1048576d:F2},{process.HandleCount},{server.Open},{Transfer.FreeSlots},{Directory.GetFiles(folder, "*.part").Length}");
            csv.WriteLine(line);
            log.WriteLine(line);
        }
        // A forced collection is used only to detect roots after all samples,
        // never to keep the shipping application or the reported cycles small.
        for (int i = 0; i < 8; i++) Cycle(folder, server);
        Sample("warm", 0);
        var refs = new List<WeakReference>();
        for (int i = 1; i <= 50; i++)
        {
            refs.Add(Cycle(folder, server));
            if (i % 10 == 0) Sample("removed", i);
        }
        var download = new Transfer(new StreamSource("Offline", server.Uri("large"), false), folder);
        MediaHub.Register(download);
        download.Start();
        Wait(() => download.PartialPath is { } path && File.Exists(path) && new FileInfo(path).Length >= 16777216);
        Sample("running", 50);
        var elapsed = Stopwatch.StartNew();
        download.Pause();
        Wait(() => download.Paused && server.Open == 0);
        log.WriteLine($"PauseMs={elapsed.Elapsed.TotalMilliseconds:F1}");
        Sample("paused", 50);
        download.Remove();
        Wait(() => !MediaHub.Transfers.Contains(download));
        Sample("removedLarge", 50);
        check(Transfer.FreeSlots == 3 && server.Open == 0 && !Directory.EnumerateFiles(folder, "*.part").Any() &&
              MediaHub.Transfers.Count == 0, "50 pause/delete cycles plus large download release files, slots and connections");
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Sample("diagnosticGC", 50);
        int alive = refs.Count(r => r.IsAlive);
        check(alive == 0, $"{alive} of 50 removed workers retained after diagnostic GC");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[] _data = Enumerable.Range(0, 65536).Select(i => (byte)(i % 239)).ToArray();
        private readonly byte[] _changed = new byte[65536];
        public volatile bool Fast;
        public long LastRange = -1;
        public int Open;
        private const int Size = 4 * 1024 * 1024 + 917;

        public Fixture()
        {
            _listener.Start();
            _ = Task.Run(Accept);
        }
        public Uri Uri(string route) => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/{route}.mp4");

        private async Task Accept()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                    _ = Serve(await _listener.AcceptTcpClientAsync(_stop.Token));
            }
            catch (Exception) when (_stop.IsCancellationRequested) { }
        }

        private async Task Serve(TcpClient client)
        {
            Interlocked.Increment(ref Open);
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII);
                var route = (await reader.ReadLineAsync())!.Split(' ')[1].Split('.')[0][1..];
                int offset = 0;
                bool validated = false;
                while (await reader.ReadLineAsync() is { Length: > 0 } line)
                {
                    if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                        offset = int.Parse(line[13..^1]);
                    if (line == "If-Range: \"a\"") validated = true;
                }
                if (offset > 0 && validated) LastRange = offset;
                bool change = route == "changed" && Fast;
                bool reject = route == "reject" && offset > 0;
                if (route == "ignore" || reject) offset = 0;
                int length = route == "large" ? Size * 16 : Size;
                int start = route == "invalid" ? offset + 123 : offset;
                string status = reject ? "416 Range Not Satisfiable" : offset > 0 ? "206 Partial Content" : "200 OK";
                string tag = route == "noTag" ? "" : change ? "ETag: \"b\"\r\n" : "ETag: \"a\"\r\n";
                string range = offset > 0 ? $"Content-Range: bytes {start}-{length-1}/{length}\r\n" : "";
                await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\n{tag}{range}Content-Length: {length-offset}\r\nConnection: close\r\n\r\n"));
                var block = change ? _changed : _data;
                while (offset < length && !_stop.IsCancellationRequested)
                {
                    int n = Math.Min(block.Length - offset % block.Length, length - offset);
                    await stream.WriteAsync(block.AsMemory(offset % block.Length, n));
                    offset += n;
                    if (!Fast) await Task.Delay(2);
                }
            }
            catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException) { }
            finally { client.Dispose(); Interlocked.Decrement(ref Open); }
        }

        public bool Match(string path, bool changed)
        {
            using var stream = File.OpenRead(path);
            if (stream.Length != Size) return false;
            var block = changed ? _changed : _data;
            var actual = new byte[block.Length];
            while (stream.Position < stream.Length)
            {
                int count = (int)Math.Min(block.Length, stream.Length - stream.Position);
                stream.ReadExactly(actual.AsSpan(0, count));
                if (!actual.AsSpan(0, count).SequenceEqual(block.AsSpan(0, count))) return false;
            }
            return true;
        }

        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }
}
