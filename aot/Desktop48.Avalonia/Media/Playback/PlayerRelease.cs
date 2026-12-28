using LibVLCSharp.Shared;
using VlcMedia = LibVLCSharp.Shared.Media;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private Task ReleasePlayer()
    {
        _manifest?.Dispose();
        _manifest = null;
        _dash?.Dispose();
        _dash=null;
        var old = _player;
        var media = _media;
        _media = null;
        _player = null;
        // An immediate retry must wait for the previous decoder to let go of
        // the surface. Closing again must not schedule another native Stop.
        if (old == null) { media?.Dispose(); return _release; }
        _audioSession = null;
        old.Hwnd = 0;
        _release = DisposeDecoder(old, media, _takingFrame);
        // A seek may retire a stalled decoder and replace its surface. Both
        // native readers must release a staged clip before Windows can delete it.
        if (_roomClip != null)
            _roomReaders = _roomReaders.IsCompleted ? _release : Task.WhenAll(_roomReaders,_release);
        return _release;
    }

    private static Task DisposeDecoder(MediaPlayer old, VlcMedia? media,Task capture)
    {
        var cleanup = Task.Run(async () =>
        {
            // A snapshot worker must finish its native call before the handle is disposed.
            await capture.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try { using (media) using (old) old.Stop(); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                System.Diagnostics.Trace.TraceWarning("Player teardown failed ({0}).", ex.GetType().Name);
            }
        });
        _ = TrackDisposal(cleanup);
        return cleanup;
    }

    // Only UI bookkeeping resumes on the dispatcher. Shutdown and dependent
    // cleanup tasks wait on the worker directly.
    private static async Task TrackDisposal(Task cleanup)
    {
        Disposals.Add(cleanup);
        try { await cleanup; }
        finally { Disposals.Remove(cleanup); }
    }
}
