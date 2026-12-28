using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LibVLCSharp.Shared;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private Task<bool> _takingFrame=Task.FromResult(false);
    private bool _savingFrame;
    private readonly DispatcherTimer _photoFeedback=new() { Interval=TimeSpan.FromSeconds(2) };

    private void InstallSnapshot()
    {
        VisualButton(Snapshot,Glyph.Camera,Appearance.English ? "Save video frame   F7" : "保存当前画面   F7");
        _photoFeedback.Tick+=(_,_)=> { _photoFeedback.Stop(); FrameTip.IsVisible=false; };
        Snapshot.IsEnabled=false;
    }

    private void FrameFeedback(string message)
    {
        _photoFeedback.Stop();
        FrameText.Text=message;
        FrameTip.IsVisible=true;
        _photoFeedback.Start();
    }

    private async void SnapshotClick(object? sender,RoutedEventArgs e)
    {
        if (_savingFrame || !_ready || _audio || _landingHidden || _closed || _player==null) return;
        _savingFrame=true;
        Snapshot.IsEnabled=false;
        try
        {
            var member=DownloadIndex.Clean(_broadcast?.Host ?? Source.PhotoMember ?? "");
            var root=StartupProbe.Active ? AppState.DataFolder : AppState.DownloadFolder;
            var saved=await CaptureFrameAsync(_player,root,member);
            if (!_closed)
            {
                string group=member.Length>0 ? member : Appearance.English ? "Unsorted" : "未分类";
                FrameFeedback(saved!=null ? (Appearance.English ? $"Saved · {group}" : $"已截图 · {group}") :
                    (Appearance.English ? "No frame. Retry." : "未取得画面，请重试"));
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!_closed) FrameFeedback(Appearance.English ? "Check save folder" : "请检查下载目录");
        }
        finally
        {
            _savingFrame=false;
            if (!_closed) Snapshot.IsEnabled=_ready && !_audio && !_landingHidden;
        }
    }

    // Ask the decoder for its frame at the source size. Windows, overlays and chat are never captured.
    private async Task<string?> CaptureFrameAsync(MediaPlayer player,string root,string member)
    {
        var folder=Path.Combine(root,"截图",member.Length>0 ? ResourceExport.SafeSegment(member) : "未分类");
        var time=DateTime.Now;
        var label=Source.Live ? "直播截图" : Source.Address.IsFile ? "视频截图" : "播放截图";
        var group=member.Length>0 ? ResourceExport.SafeSegment(member)+" · " : "";
        var path=Path.Combine(folder,$"{time:yyyyMMdd_HHmmss_fff}_{group}{label} {time:HH-mm-ss}.png");
        var temp=Path.Combine(folder,$".{Guid.NewGuid():N}.part");
        await Task.Run(()=>Directory.CreateDirectory(folder));
        if (_closed || _player!=player || !_ready || _audio) return null;
        try
        {
            _takingFrame=Task.Run(()=>player.TakeSnapshot(0,temp,0,0));
            if (!await _takingFrame) return null;
            return await Task.Run(async () =>
            {
                // LibVLC queues the snapshot. Don't publish an empty or partially encoded PNG.
                for (int i=0;i<80;i++)
                {
                    if (CompleteFrame(temp))
                    {
                        File.Move(temp,path);
                        if (!DownloadIndex.Register(path,member)) DownloadIndex.NotifyChanged();
                        return path;
                    }
                    await Task.Delay(60).ConfigureAwait(false);
                }
                return null;
            });
        }
        finally
        {
            try { if (File.Exists(temp)) File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static bool CompleteFrame(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if (input.Length<45) return false;
            Span<byte> end=stackalloc byte[8];
            input.Seek(-8,SeekOrigin.End);
            input.ReadExactly(end);
            return end.SequenceEqual(new byte[]{73,69,78,68,174,66,96,130});
        }
        catch (IOException) { return false; }
    }
}
