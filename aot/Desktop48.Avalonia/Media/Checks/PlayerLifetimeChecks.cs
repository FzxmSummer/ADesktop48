using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    // --check-player only. Keep using the production window, native host, decoder,
    // and teardown code, but the input is a generated, silent clip on local disk.
    private static void CheckPlayerLifetime(string dir, StreamWriter log)
    {
        if (!StartupProbe.Active || StartupProbe.Preview) throw new InvalidOperationException();
        var path = Path.Combine(dir, $"lifetime-{Guid.NewGuid():N}.y4m");
        try
        {
            NativeVideoChecks.WriteClip(path, 320, 192);
            var source = new StreamSource("Offline", new Uri(Path.GetFullPath(path)), false,
                Comments: new Uri("https://example.invalid/comments"));
            using var process = Process.GetCurrentProcess();
            for (int cycle = 0; cycle < 3; cycle++)
            {
                var window = new PlayerWindow(source)
                {
                    ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
                    WindowStartupLocation = WindowStartupLocation.Manual, Width = 720, Height = 460
                };
                try { window.CheckDecoderCycle(cycle, log); }
                finally
                {
                    if (!window._closed) window.Close();
                    WaitFor(() => window._release.IsCompleted && Disposals.Count == 0, "native cleanup");
                }
                // Diagnostic snapshots only. Device caches and GC timing vary by
                // machine, so the assertions use actual handles and native pointers.
                process.Refresh();
                log.WriteLine($"After close {cycle + 1}: handles={process.HandleCount}, " +
                    $"private={process.PrivateMemorySize64 / 1048576d:F1} MiB, managed={GC.GetTotalMemory(false) / 1048576d:F1} MiB");
            }
        }
        finally { File.Delete(path); }
    }

    private static void WaitFor(Func<bool> done, string phase)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            if (clock.ElapsedMilliseconds > 9000) throw new TimeoutException($"Timed out waiting for {phase}.");
            NativeVideoChecks.Pump(Task.Delay(12), 1000, phase);
            Dispatcher.UIThread.RunJobs();
        }
    }

    private void CheckDecoderCycle(int cycle, StreamWriter log)
    {
        var root = NativeClipChecks.ShowOffscreen(this);
        if (!Video.Ready.IsCompletedSuccessfully) throw new InvalidOperationException("Native viewport did not open.");
        var output = Video.Ready.Result;
        void WaitForPlayback(Task initialization)
        {
            WaitFor(() => initialization.IsCompleted, "initialization");
            initialization.GetAwaiter().GetResult();
            WaitFor(() =>
            {
                Tick(null, EventArgs.Empty);
                if (_player == null) throw new InvalidOperationException("Failed to start the offline decoder.");
                return _ready && _player.State == VLCState.Playing && _media?.Statistics.DisplayedPictures > 0;
            }, "first displayed frame");
        }
        WaitForPlayback(InitializePlayer());
        if (cycle == 0)
        {
            PlayClick(null, new RoutedEventArgs());
            WaitFor(() => _player?.State == VLCState.Paused, "pause");
            Tick(null, EventArgs.Empty);
            if (_ticker.IsEnabled || _edge.IsEnabled || _player == null || _media == null)
                throw new InvalidOperationException("Pause must retain the decoder and sleep the playback timers.");
            PlayClick(null, new RoutedEventArgs());
            WaitFor(() => _player?.State == VLCState.Playing, "resume");
            log.WriteLine("PASS Paused local video resumes with the same decoder and sleeps its polling timers");
        }
        if (cycle < 2)
        {
            var retired = _player!;
            var previous = _media!;
            if (cycle == 0)
            {
                // Seek near EOF and let the real VLC end-of-input path run.
                retired.Position = .94f;
                WaitFor(() => { Tick(null, EventArgs.Empty); return _player == null; }, "end of playback");
            }
            else Finished("Offline failure", true);
            if (_player != null || _media != null || !Retry.IsVisible || _comments != null ||
                _frames.IsEnabled || _ticker.IsEnabled || _edge.IsEnabled || _orbit.IsEnabled)
                throw new InvalidOperationException("Retry screen retained playback resources.");
            if (cycle == 0) WaitFor(() => _release.IsCompleted, "decoder release while the window is open");
            if (cycle == 0 && (retired.NativeReference != 0 || previous.NativeReference != 0))
                throw new InvalidOperationException("Finished playback retained native resources until replay.");
            WaitForPlayback(RestartPlayer());
            if (retired.NativeReference != 0 || previous.NativeReference != 0 || ReferenceEquals(retired, _player))
                throw new InvalidOperationException("Retry opened a second decoder before teardown finished.");
            log.WriteLine($"PASS {(cycle == 0 ? "End of playback" : "Failure and immediate retry")} releases both native objects");
        }
        var decoder = _player!;
        var media = _media!;
        _seeking = true;
        Close();
        EndSeek();
        WaitFor(() => _release.IsCompleted && !NativeVideoChecks.IsWindow(output), "window and surface disposal");
        if (!_closed || NativeVideoChecks.IsWindow(root) || _player != null || _media != null ||
            decoder.NativeReference != 0 || media.NativeReference != 0 || _comments != null || _layer != null ||
            _frames.IsEnabled || _ticker.IsEnabled || _edge.IsEnabled || _orbit.IsEnabled)
            throw new InvalidOperationException("Closing during seek retained a decoder, timer, or native window.");
        log.WriteLine($"PASS Player close cycle {cycle + 1} releases decoder, media, timers, comments and HWNDs");
    }
}
