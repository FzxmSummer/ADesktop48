using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Media;

namespace Desktop48.Social;

public partial class RoomsView
{
    private void CheckMicRows(Action<bool,string> check,Action layout)
    {
        var request=RoomMic.Request(new("987654321012345676","987654321012345679","main"));
        check(request["channelId"]!.GetValue<long>()==987654321012345679 && request["serverId"]!.GetValue<long>()==987654321012345676 &&
              request["operateCode"]!.GetValue<int>()==2,"Room voice query keeps both exact 64-bit IDs and uses listener mode");
        var payload=JsonElement.Parse("""{"streamUrl":"rtmp://example.org/room/test","voiceUserList":[{"userId":1001,"voiceStatus":true},{"userId":1002,"voiceStatus":false}]}""");
        check(RoomMic.Address(payload,"1001")?.Scheme=="rtmp" && RoomMic.Address(payload,"1002")==null &&
              RoomMic.Address(payload,"1003")==null,"Room mic verifies the actual speaking member, not the viewer permission");
        check(RoomMic.Address(JsonElement.Parse("""{"streamUrl":"rtmp://example.org/test","voiceUserList":[]}"""),"1001")==null &&
              RoomMic.Address(JsonElement.Parse("""{"streamUrl":"file:///test"}"""),"1001")==null &&
              RoomMic.Address(JsonElement.Parse("""{"streamUrl":"http://localhost/test"}"""),"1001")==null,
              "Empty mic rosters and local media addresses cannot start a listener");
        check(RoomMic.IsSignal("""{"messageType":"TEAM_VOICE"}""") && RoomMic.IsSignal("""{"msgType":"VOICE_OPERATE"}""") &&
              !RoomMic.IsSignal("""{"messageType":"TEXT","text":"TEAM_VOICE"}""") && !RoomMic.IsSignal("{TEAM_VOICE"),
              "Only structured room voice notifications invalidate status");
        var mic=People.GetVisualDescendants().OfType<RoomLiveIndicator>().Where(x=>x.Mic && x.IsEffectivelyVisible).ToArray();
        check(mic.Length>0 && mic.All(x=>x.DataContext is RoomEntry {OnMic:true} && x.Children.Count==3 && !x.Running),
              "Teal headphones coexist with unread counts and respect reduced motion");
        var saved=micCurrent;
        var before=Feed.Bounds;
        var wasLive=WatchRoomLive.IsVisible;
        var order=displayed.ToArray();
        micCurrent=new(CurrentChannel,true,0);
        UpdateMicHeader();
        layout();
        check(ListenMic.IsVisible && MicLabel.Text==Ui.L("上麦中") && ListenMic.Bounds.Width>35,
              "On-mic entry appears alongside the room title");
        var previous=PlayerSettings.Current;
        MicVolume.Value=37;
        check(MicVolumePanel.IsVisible && micVolume==37 && MicVolumeLabel.Text=="37%" &&
              PlayerSettings.Current.Volume==previous.Volume && PlayerSettings.Current.MicVolume==37 &&
              new PlayerPreferences().MicVolume==90,"Room volume changes independently of video gain and starts at 90%");
        MicVolume.Value=previous.MicVolume;
        micCurrent=micCurrent with { Active=false };
        UpdateMicHeader();
        layout();
        check(!ListenMic.IsVisible && wasLive==WatchRoomLive.IsVisible && Feed.Bounds==before && displayed.SequenceEqual(order),
              "Ending a mic session does not change live status, room order or message viewport");
        micCurrent=saved;
        UpdateMicHeader();
        layout();
    }

    // Exercise the real listener on a public online source, with synthetic routing only.
    // Never connect a personal room or store signed URLs in the diagnostics.
    internal static void CheckMicOnline(Uri address,StreamWriter log)
    {
        var view=new RoomsView();
        var host=new Window { Content=view,Width=1040,Height=630,ShowActivated=false,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Position=new Avalonia.PixelPoint(-30000,-30000) };
        void Wait(Func<bool> done,int ms)
        {
            var timer=Stopwatch.StartNew();
            while (!done())
            {
                if (timer.ElapsedMilliseconds>=ms) throw new TimeoutException();
                Dispatcher.UIThread.RunJobs();
                NativeVideoChecks.Pump(Task.Delay(20),1000,"room audio");
            }
        }
        try
        {
            host.Show();
            Wait(()=>view.ListenMic.IsVisible,3500);
            var channel=view.CurrentChannel!;
            var member=view.active!.UserId;
            var late=new TaskCompletionSource<Uri?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled=view.PlayMicAsync(channel,member,(_,_,_)=>late.Task);
            view.ListenMic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            late.SetResult(address);
            Wait(()=>cancelled.IsCompleted,2000);
            if (MicListener.Running || view.hasAudio || MediaHub.EngineCreated) throw new InvalidOperationException();
            log.WriteLine("PASS Cancelling before a delayed stream reply creates no decoder");
            var paused=Stopwatch.StartNew();
            for (int i=0;i<3;i++)
            {
                var started=Stopwatch.StartNew();
                int requests=0;
                var playing=view.PlayMicAsync(channel,member,(_,_,_)=> i==1 && ++requests==1
                    ? Task.FromException<Uri?>(new IOException("simulated network drop")) : Task.FromResult<Uri?>(address));
                Wait(()=>view.hasAudio || playing.IsCompleted,36000);
                if (!view.hasAudio || !view.MicVolumePanel.IsVisible || !view.ListenMic.IsVisible || view.MicLabel.Text!=Ui.L("正在收听"))
                    throw new InvalidOperationException();
                log.WriteLine($"PASS {address.Scheme} audio buffers reached the in-room listener at {view.micVolume}%, pass {i+1} in {started.ElapsedMilliseconds} ms");
                if (i==0)
                {
                    Wait(()=>paused.ElapsedMilliseconds>=10300 || playing.IsCompleted,11000);
                    if (!view.hasAudio || playing.IsCompleted) throw new InvalidOperationException();
                }
                if (i==0) view.ListenMic.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else if (i==1)
                {
                    if (requests!=2) throw new InvalidOperationException();
                    view.SetMicResult(member,new(channel,false,Environment.TickCount64));
                    if (view.ListenMic.IsVisible || !view.MicNote.IsVisible) throw new InvalidOperationException();
                }
                else
                {
                    view.ShowPeer(view.peers.First(p=>p.UserId!=member));
                    view.SetPageActive(false);
                    if (!MicListener.Audible || playing.IsCompleted || view.hasAudio) throw new InvalidOperationException();
                    paused.Restart();
                    MicListener.Toggle();
                    if (MicListener.Current==null) throw new InvalidOperationException();
                }
                Wait(()=>playing.IsCompleted,11000);
                playing.GetAwaiter().GetResult();
                if (MicListener.Running || view.hasAudio || MediaHub.EngineCreated) throw new InvalidOperationException();
                log.WriteLine(i==0 ? "PASS Stop button released audio and engine" :
                    i==1 ? "PASS Retried failed address query once, host leaving the mic released audio and engine" :
                    "PASS Listening survived room and page changes, footer toggle released audio");
            }
            Wait(()=>MicListener.Current==null,11500);
            if (paused.ElapsedMilliseconds<9900 || MicListener.Running || MediaHub.EngineCreated)
                throw new InvalidOperationException();
            log.WriteLine($"PASS Resume target cleared after {paused.ElapsedMilliseconds} ms without restarting audio");
        }
        finally { MicListener.Stop(); host.Close(); }
    }
}
