using System.Diagnostics;

namespace Desktop48.Media;

internal static partial class FfmpegTools
{
    internal static void Check(Action<bool,string> check)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        check(Installed && Path.IsPathFullyQualified(Folder),"Bundled FFmpeg, FFprobe and notices are present in the application directory");
        bool Reject((string Name,long Bytes,string Sha256) item)
        {
            try
            {
                using var file = Task.Run(()=>OpenVerifiedAsync(item,default)).GetAwaiter().GetResult();
                return false;
            }
            catch (InvalidDataException) { return true; }
            catch (FileNotFoundException) { return true; }
        }
        var sample = Payload[2];
        check(Reject(("missing-binary.exe",sample.Bytes,sample.Sha256)), "Missing tool cannot fall back to PATH or a download");
        check(Reject((sample.Name,1,sample.Sha256)),"An incorrect bundled file length is rejected");
        check(Reject((sample.Name,sample.Bytes,Payload[1].Sha256)),"A changed bundled file fails SHA256 verification");
    }

    // Isolated and completely offline, including the synthetic voice fixture.
    internal static int CheckInstalled()
    {
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),$"Desktop48-ffmpeg-{Environment.ProcessId}")).FullName;
        StartupProbe.Testing(folder);
        using var log = new StreamWriter(Path.Combine(folder,"ffmpeg.txt")) { AutoFlush = true };
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            foreach (var item in Payload)
            {
                using var file = OpenVerifiedAsync(item,timeout.Token).GetAwaiter().GetResult();
                log.WriteLine($"PASS SHA256 {item.Name} {file.Length} bytes");
                if (!item.Name.EndsWith(".exe",StringComparison.Ordinal)) continue;
                var start = new ProcessStartInfo(file.Name)
                {
                    WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,
                    RedirectStandardOutput=true,ArgumentList={ "-version" }
                };
                start.Environment.Remove("FFREPORT");
                using var process = Process.Start(start) ?? throw new InvalidOperationException();
                var output = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(8000)) { process.Kill(); throw new TimeoutException(); }
                var version = output.GetAwaiter().GetResult().Split('\n')[0].Trim();
                if (process.ExitCode != 0 || !version.StartsWith(Path.GetFileNameWithoutExtension(item.Name)+" version 9.1",StringComparison.Ordinal))
                    throw new InvalidDataException();
                log.WriteLine($"PASS {version}");
            }
            var sample=Path.Combine(folder,"metadata sample.mp4");
            using (var converter=OpenConverterAsync(timeout.Token).GetAwaiter().GetResult())
            {
                var start=new ProcessStartInfo(converter.Name)
                {
                    WorkingDirectory=folder,UseShellExecute=false,CreateNoWindow=true,
                    ArgumentList={ "-nostdin","-loglevel","quiet","-f","lavfi","-i","color=s=320x180:r=25:d=2",
                        "-f","lavfi","-i","anullsrc=r=48000:cl=stereo:d=2","-c:v","mpeg4","-c:a","aac",sample }
                };
                using var fixture=Process.Start(start) ?? throw new InvalidOperationException();
                if (!fixture.WaitForExit(8000)) { fixture.Kill(); throw new TimeoutException(); }
                var info=new FileInfo(sample);
                var media=new SavedMedia(sample,FileKind.Video,"",info.Length,info.LastWriteTime);
                var facts=ResourceMetadata.ReadAsync(media,timeout.Token).GetAwaiter().GetResult();
                if (facts?.Dimensions!="320 × 180" || facts.Duration!="00:00:02" || facts.Video?.Contains("25 fps")!=true ||
                    facts.Audio?.Contains("48 kHz")!=true || facts.Bitrate==null)
                    throw new InvalidDataException("Technical metadata: "+facts);
                log.WriteLine("PASS Local video details "+facts);
            }
            Task.Run(()=>Social.VoiceChecks.CheckFilesAsync(convert:true)).GetAwaiter().GetResult();
            log.WriteLine("PASS Bundled FFmpeg converted local Opus silence to 48 kHz PCM, reused it and removed the temporary files");
            return 0;
        }
        catch (Exception ex)
        {
            log.WriteLine("FAIL "+ex.GetType().Name+" "+ex.Message);
            return 2;
        }
    }
}
