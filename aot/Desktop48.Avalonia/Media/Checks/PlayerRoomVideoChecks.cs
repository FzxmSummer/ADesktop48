using Avalonia.Controls;
using LibVLCSharp.Shared;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    internal static int CheckRoomVideo(ushort port)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"Desktop48-roomvideo-{Environment.ProcessId}")).FullName;
        StartupProbe.Testing(dir);
        using var log = new StreamWriter(Path.Combine(dir,"roomvideo.txt")) { AutoFlush = true };
        try
        {
            Program.Configure().SetupWithoutStarting();
            if (IsClipHeader("<html>404 Not Found</html>"u8) || IsClipHeader("#EXTM3U\nfile:///C:/"u8))
                throw new InvalidDataException("Unexpected media type accepted.");
            log.WriteLine("PASS HTML errors and playlists cannot be staged as local videos");
            var source = new StreamSource("Room video",new Uri($"http://127.0.0.1:{port}/room/clip?sig=test%2B15"),false)
                { RoomVideo = true };
            PlayerWindow CreateWindow() => new(source)
            {
                ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
                WindowStartupLocation = WindowStartupLocation.Manual, Width = 740, Height = 540
            };
            static void CheckClosed(PlayerWindow player, string? file)
            {
                player.Close();
                // Match MediaHub.Shutdown: no dispatcher pump before the wait.
                if (!Task.WhenAll(Disposals.ToArray()).Wait(TimeSpan.FromSeconds(3)) ||
                    !player._release.IsCompleted || File.Exists(file))
                    throw new InvalidOperationException("Room clip cleanup depended on the dispatcher or left a file");
                WaitFor(()=>Disposals.Count == 0,"cleanup list bookkeeping");
            }
            var window = CreateWindow();
            string WaitForClip()
            {
                WaitFor(() =>
                {
                    window.Tick(null,EventArgs.Empty);
                    if (window.Retry.IsVisible) throw new InvalidOperationException(window.Notice.Text);
                    return window._ready && window._player is { Time:>0, State:VLCState.Playing } &&
                        window._media?.Statistics.DisplayedPictures > 0;
                },"opening a room clip without HTTP byte ranges");
                if (window.RoomFile is not { } file || !File.Exists(file) || window.Source.Address != source.Address)
                    throw new InvalidOperationException("Expected local playback with the original download URL retained");
                return file;
            }
            string? path = null;
            try
            {
                NativeClipChecks.ShowOffscreen(window);
                var start = window.InitializePlayer();
                WaitFor(()=>start.IsCompleted,"player startup");
                start.GetAwaiter().GetResult();
                path = WaitForClip();
                log.WriteLine($"PASS Missing byte range support recovered, staged {new FileInfo(path).Length} bytes");
                var player = window._player!;
                long time = player.Time, frames = window._media!.Statistics.DisplayedPictures;
                WaitFor(()=>player.Time > time && window._media.Statistics.DisplayedPictures > frames,"room video progress");
                log.WriteLine($"PASS Video clock {time} -> {player.Time} ms, displayed frames {frames} -> {window._media.Statistics.DisplayedPictures}");
                var failed = path;
                window.Finished("Simulated local decode error",true);
                if (window.RoomFile != null || !window.Retry.IsVisible)
                    throw new InvalidOperationException("A failed local file would be reused");
                window.RetryRoomClip();
                path = WaitForClip();
                if (path == failed) throw new InvalidOperationException("Retry reused the failed file");
                WaitFor(()=>!File.Exists(failed),"failed clip cleanup");
                log.WriteLine("PASS Decoder failure discarded the staged file and retry reopened the original URL");
            }
            finally { CheckClosed(window,path); }
            log.WriteLine("PASS Immediate shutdown removed the playing file without pumping the dispatcher");

            // Let the worker finish, but close before the UI continuation can
            // take ownership of the downloaded file or create a decoder.
            var closing = CreateWindow();
            string? staged = null;
            try
            {
                NativeClipChecks.ShowOffscreen(closing);
                _ = closing.BufferRoomClipAsync();
                if (closing._roomClip is not { } clip || !clip.Wait(TimeSpan.FromSeconds(5)))
                    throw new TimeoutException("Room clip download waited for the dispatcher");
                staged = clip.Result;
                if (!File.Exists(staged)) throw new InvalidOperationException("Missing staged clip");
            }
            finally { CheckClosed(closing,staged); }
            log.WriteLine("PASS Immediate shutdown removed the completed download before its UI continuation");
            return 0;
        }
        catch (Exception ex) { log.WriteLine(ex); return 2; }
        finally { MediaHub.Shutdown(); }
    }
}
