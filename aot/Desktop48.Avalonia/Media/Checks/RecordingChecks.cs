using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Members;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    // Explicit, isolated recording of DASH-IF's moving test pattern. All output
    // is confined to this run's temporary profile. Never open the user's files.
    internal static int CheckRecording()
    {
        var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"Desktop48-recording-"+Environment.ProcessId)).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(dir,Guid.NewGuid().ToString("N"))).FullName;
        StartupProbe.Testing(folder);
        AppState.Settings.Downloads=Directory.CreateDirectory(Path.Combine(folder,"clips")).FullName;
        using var log=new StreamWriter(Path.Combine(dir,"recording.txt")) { AutoFlush=true };
        try
        {
            StartupProbe.EnablePublicPortraits();
            Program.Configure().SetupWithoutStarting();
            var window=new MainWindow();
            var root=(Control)window.Content!;
            window.Content=null;
            using var host=new EmbeddableControlRoot { Content=root, Width=1220,Height=760 };
            host.Prepare();
            void LayoutNow()
            {
                root.Measure(new Size(1220,760));
                root.Arrange(new Rect(0,0,1220,760));
                Dispatcher.UIThread.RunJobs();
                root.UpdateLayout();
            }
            void WaitFor(Func<bool> ready,string step,int seconds=20)
            {
                var timer=Stopwatch.StartNew();
                do
                {
                    LayoutNow();
                    if(ready()) {log.WriteLine("PASS "+step);return;}
                    Thread.Sleep(24);
                }while(timer.Elapsed.TotalSeconds<seconds);
                throw new TimeoutException(step);
            }
            void Snap(string name)
            {
                LayoutNow();
                using var bmp=new RenderTargetBitmap(new PixelSize(1220,760));
                bmp.Render(root);
                bmp.Save(Path.Combine(dir,name+".png"),PngBitmapEncoderOptions.Default);
            }
            void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); LayoutNow(); }
            Button Find(string name)=>root.GetVisualDescendants().OfType<Button>().First(b=>b.Name==name);
            LayoutNow();
            var card=root.GetVisualDescendants().OfType<FeedCard>().First();
            var source=new StreamSource("DASH-IF · 直播测试信号",new Uri("https://livesim2.dashif.org/livesim2/testpic4_8s/Manifest300.mpd"),true)
            { BroadcastKey="member:"+card.EntryId };
            var player=new PlayerWindow(source);
            try
            {
                // Exercise the player control, then stop the same job from its feed card.
                Click(player.Save);
                var task=MediaHub.Transfers.Single();
                WaitFor(()=>task.Capturing || !task.Active,"Test stream responded",52);
                if(!task.Capturing) throw new InvalidOperationException(task.Detail);
                log.WriteLine("PASS Recording received bytes");
                MediaHub.Download(source with { Address=new Uri(source.Address+"?renewed=1") });
                if(MediaHub.Transfers.Count!=1) throw new InvalidOperationException("duplicate");
                log.WriteLine("PASS Same broadcast cannot start a second recording with a refreshed URL");
                // DASH-IF muxes its audio fragment before the first video fragment.
                var elapsed=Stopwatch.StartNew();
                WaitFor(()=>elapsed.Elapsed.TotalSeconds>=12 || !task.Active,"Waited for video fragments");
                if(!task.Active) throw new InvalidOperationException(task.Detail);
                Snap("Recording");
                Click(Find("DownloadTasks"));
                Snap("Tasks");
                Click(Find("DownloadTasks"));
                Click(card.GetVisualChildren().OfType<Button>().Last());
                WaitFor(()=>!task.Active,"Feed stop finalized the player recording");
                if(task.Result==null || !File.Exists(task.Result)) throw new InvalidOperationException(task.Detail);
                log.WriteLine($"PASS TS bytes {new FileInfo(task.Result).Length}");
                // A temporary group label exercises real directory matching. The
                // clip remains the public test pattern, never a member recording.
                if(!DownloadIndex.Register(task.Result,"乔诗然")) throw new InvalidOperationException("fixture index");
                Click(Find("ResourcesButton"));
                bool Ready(string id)=>root.GetVisualDescendants().OfType<Image>().Any(x=>x.Name==id && x.Source!=null);
                WaitFor(()=>Ready("VideoCover"),"Extracted a frame from the saved TS",15);
                WaitFor(()=>Ready("MemberAvatar"),"Resolved a public member portrait in the resource list",45);
                Snap("Resources");
                var file=DownloadIndex.Read([AppState.DownloadFolder],default).Single();
                var cache=VideoCovers.CachePath(file);
                var date=File.GetLastWriteTimeUtc(cache);
                if(!File.Exists(cache) || VideoCovers.CachePath(file with { Bytes=file.Bytes+1 })==cache)
                    throw new InvalidOperationException("cache invalidation");
                Click(Find("ResourceLayout"));
                WaitFor(()=>Ready("VideoCover"),"Grid reuses the saved cover");
                if(File.GetLastWriteTimeUtc(cache)!=date) throw new InvalidOperationException("unnecessary extraction");
                Snap("Grid");
                Click(Find("ResourcesButton"));
                log.WriteLine("PASS Local thumbnails reused and released when leaving resources");
            }
            finally { player.OnClosed(null,EventArgs.Empty); }
            return 0;
        }
        catch(Exception e) { log.WriteLine("FAIL "+e); return 1; }
        finally { MediaHub.Shutdown(); }
    }
}
