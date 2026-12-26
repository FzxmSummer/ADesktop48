using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Avalonia.Media.Imaging;
using Desktop48.Media;

namespace Desktop48;

// Read one local frame for a visible video. Never hand a playlist, URL or
// remotely resolved source to the converter. Reuse the regular thumbnail budget.
internal static class VideoCovers
{
    private static readonly SemaphoreSlim Slot=new(1,1);
    private static FileStream? converter;
    private static readonly Timer Idle=new(_=>Release(),null,Timeout.Infinite,Timeout.Infinite);
    private static void Release()
    {
        if(!Slot.Wait(0)) return;
        try { converter?.Dispose(); converter=null; }
        finally { Slot.Release(); }
    }

    internal static string CachePath(SavedMedia media)
    {
        var key=Encoding.UTF8.GetBytes($"video1|{media.FileName}|{media.Bytes}|{media.Date.ToUniversalTime().Ticks}");
        return Path.Combine(AppState.DataFolder,"thumbs",Convert.ToHexString(SHA256.HashData(key))+".thumb");
    }

    private static bool Current(SavedMedia media)
    {
        var file=new FileInfo(media.FileName);
        return DownloadIndex.Local(media.FileName) && file.Exists && file.Length==media.Bytes &&
            file.LastWriteTime==media.Date && (file.Attributes & (FileAttributes.Offline|FileAttributes.ReparsePoint))==0;
    }

    internal static async Task<Bitmap?> ReadAsync(SavedMedia media,CancellationToken ct)
    {
        try
        {
            if(media.Kind!=FileKind.Video || media.Bytes<128 || !Current(media)) return null;
            string path=CachePath(media);
            int generation=Images.CacheGeneration;
            await Images.PendingClear.WaitAsync(ct).ConfigureAwait(false);
            Bitmap? Cached()
            {
                try
                {
                    var info=new FileInfo(path);
                    if(info.Exists && info.Length is >0 and <524288 && !info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                        return new Bitmap(new MemoryStream(File.ReadAllBytes(path)));
                }
                catch(Exception e) when(e is not OutOfMemoryException) { }
                return null;
            }
            if(Cached() is { } hit) return hit;
            // Do not launch FFmpeg for rows passing rapidly through the viewport.
            await Task.Delay(135,ct).ConfigureAwait(false);
            await Slot.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if(Cached() is { } warm) return warm;
                if(!Current(media)) return null;
                converter??=await FfmpegTools.OpenConverterAsync(ct).ConfigureAwait(false);
                using var bounded=CancellationTokenSource.CreateLinkedTokenSource(ct);
                bounded.CancelAfter(TimeSpan.FromSeconds(7));
                var bytes=await Frame(converter.Name,media.FileName,bounded.Token).ConfigureAwait(false);
                if(bytes==null || !Current(media) || ct.IsCancellationRequested) return null;
                var result=new Bitmap(new MemoryStream(bytes));
                string tmp=path+"."+Path.GetRandomFileName();
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    File.WriteAllBytes(tmp,bytes);
                    Images.CommitFile(tmp,path,generation);
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
                finally { try { File.Delete(tmp); } catch(IOException) { } catch(UnauthorizedAccessException) { } }
                return result;
            }
            finally
            {
                Idle.Change(8000,Timeout.Infinite);
                Slot.Release();
            }
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { return null; }
    }

    private static async Task<byte[]?> Frame(string executable,string file,CancellationToken ct)
    {
        var format=Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".ts" or ".mts"=>"mpegts", ".mp4" or ".m4v" or ".mov"=>"mov",
            ".flv"=>"flv", ".mkv" or ".webm"=>"matroska", ".avi"=>"avi", ".wmv"=>"asf", _=>null
        };
        if(format==null) return null;
        var info=new ProcessStartInfo(executable) { CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true };
        string[] args=["-hide_banner","-nostdin","-loglevel","quiet","-max_alloc","67108864",
            "-protocol_whitelist","file","-threads","1","-probesize","3000000","-analyzeduration","3000000",
            "-f",format,"-i",file,"-map","0:v:0","-an","-sn","-dn","-filter_threads","1",
            "-vf","scale=360:360:force_original_aspect_ratio=decrease,thumbnail=8","-frames:v","1",
            "-c:v","mjpeg","-threads","1","-q:v","5","-f","image2pipe","pipe:1"];
        foreach(var arg in args) info.ArgumentList.Add(arg);
        ct.ThrowIfCancellationRequested();
        using var process=Process.Start(info);
        if(process==null) return null;
        try
        {
            using var output=new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(output,ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            return process.ExitCode==0 && output.Length is >0 and <524288 ? output.ToArray() : null;
        }
        finally
        {
            if(!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync().ConfigureAwait(false);
            }
        }
    }
}
