using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Desktop48.Media;
using SkiaSharp;

namespace Desktop48;

internal sealed record ResourceMetadata(DateTime Created,string? Dimensions=null,string? Duration=null,
    string? Video=null,string? Audio=null,string? Bitrate=null)
{
    // Only the visible details sheet requests technical metadata. The library scan never probes media.
    internal static async Task<ResourceMetadata?> ReadAsync(SavedMedia item,CancellationToken ct)
    {
        var file=new FileInfo(item.FileName);
        if (!DownloadIndex.Local(file.FullName) || !file.Exists || file.Length!=item.Bytes || file.LastWriteTime!=item.Date ||
            (file.Attributes & (FileAttributes.Offline | FileAttributes.ReparsePoint))!=0) return null;
        var basic=new ResourceMetadata(file.CreationTime);
        try
        {
            if (item.Kind==FileKind.Photo)
            {
                using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                using var codec=SKCodec.Create(stream);
                if (codec==null) return basic;
                var info=codec.Info;
                bool rotated=(int)codec.EncodedOrigin>=5;
                return basic with { Dimensions=rotated ? $"{info.Height} × {info.Width}" : $"{info.Width} × {info.Height}" };
            }
            if (file.Length<128) return basic;
            using var bounded=CancellationTokenSource.CreateLinkedTokenSource(ct);
            bounded.CancelAfter(TimeSpan.FromSeconds(6));
            var token=bounded.Token;
            using var probe=await FfmpegTools.OpenProbeAsync(token).ConfigureAwait(false);
            var start=new ProcessStartInfo(probe.Name) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true };
            string[] args=["-v","quiet","-max_alloc","67108864","-protocol_whitelist","file",
                "-format_whitelist","mov,mp4,m4a,3gp,3g2,mj2,matroska,webm,mpegts,avi,asf,flv,amr,mp3,wav,flac,aac,ogg,aiff",
                "-probesize","3000000","-analyzeduration","3000000","-threads","1",
                "-show_entries","format=duration,bit_rate:stream=codec_type,codec_name,width,height,avg_frame_rate,sample_rate,channels:stream_disposition=attached_pic:stream_side_data=rotation",
                "-of","json","-i",file.FullName];
            start.Environment.Remove("FFREPORT");
            foreach (var arg in args) start.ArgumentList.Add(arg);
            token.ThrowIfCancellationRequested();
            using var process=Process.Start(start);
            if (process==null) return basic;
            try
            {
                using var json=await JsonDocument.ParseAsync(process.StandardOutput.BaseStream,cancellationToken:token).ConfigureAwait(false);
                await process.WaitForExitAsync(token).ConfigureAwait(false);
                return process.ExitCode==0 ? basic.Parse(json.RootElement) : basic;
            }
            finally
            {
                if (!process.HasExited) { process.Kill(); await process.WaitForExitAsync().ConfigureAwait(false); }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return basic; }
    }

    internal ResourceMetadata Parse(JsonElement root)
    {
        static string Field(JsonElement element,string key) =>
            element.TryGetProperty(key,out var value) ? value.ToString() : "";
        static double Number(string s) => double.TryParse(s,CultureInfo.InvariantCulture,out var n) && double.IsFinite(n) ? n : 0;
        string? dimensions=null,duration=null,video=null,audio=null,rate=null;
        if (root.TryGetProperty("format",out var format))
        {
            double seconds=Number(Field(format,"duration"));
            if (seconds is >0 and <1e9)
            {
                var span=TimeSpan.FromSeconds(seconds);
                duration=$"{(int)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
            }
            double bits=Number(Field(format,"bit_rate"));
            if (bits>0) rate=bits>=1e6 ? $"{bits/1e6:0.##} Mbps" : $"{bits/1000:0.#} kbps";
        }
        if (root.TryGetProperty("streams",out var streams))
            foreach (var stream in streams.EnumerateArray())
            {
                string codec=Field(stream,"codec_name").ToUpperInvariant();
                if (Field(stream,"codec_type")=="video" && video==null)
                {
                    if (stream.TryGetProperty("disposition",out var d) && Field(d,"attached_pic")=="1") continue;
                    var w=Number(Field(stream,"width"));
                    var h=Number(Field(stream,"height"));
                    if (stream.TryGetProperty("side_data_list",out var sides) &&
                        sides.EnumerateArray().Any(s=>Math.Abs(Number(Field(s,"rotation")))%180==90)) (w,h)=(h,w);
                    if (w>0 && h>0) dimensions=$"{w} × {h}";
                    video=codec;
                    if (Field(stream,"avg_frame_rate").Split('/') is [var a,var b] && Number(b)>0 &&
                        Number(a)/Number(b) is >0 and <1000) video+=$"  ·  {Number(a)/Number(b):0.##} fps";
                }
                if (Field(stream,"codec_type")=="audio" && audio==null)
                {
                    audio=codec;
                    if (Number(Field(stream,"sample_rate")) is >0 and var hz) audio+=$"  ·  {hz/1000:0.###} kHz";
                    if (Number(Field(stream,"channels")) is >0 and var channels) audio+=$"  ·  {channels} ch";
                }
            }
        return this with { Dimensions=dimensions,Duration=duration,Video=video,Audio=audio,Bitrate=rate };
    }
}
