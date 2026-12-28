using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Desktop48.Social;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private bool _probeBiliPlayer, _probeRadio, _radioAudioOnly;
    private int _probeCommentCount;

    // Only --check-bili-player opts into reading public comments. Never write
    // signed media URLs or message bodies to the diagnostic log.
    internal static int CheckOnline(string signal,long roomId=0)
    {
        var dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"Desktop48-online-{Environment.ProcessId}")).FullName;
        StartupProbe.Testing(dir);
        using var log = new StreamWriter(Path.Combine(dir,"online.txt")) { AutoFlush = true };
        try
        {
            var address = signal switch
            {
                "mic-input" => "Room mic via redirected input",
                "radio" or "radio-audio" or "mic" => "Pocket48 public radio",
                "bili" => $"https://live.bilibili.com/{roomId}",
                "live" => "https://livesim2.dashif.org/livesim2/testpic4_8s/Manifest300.mpd",
                "replay" => "https://livesim2.dashif.org/vod/testpic4_8s/Manifest300.mpd",
                "hls" => "https://devstreaming-cdn.apple.com/videos/streaming/examples/bipbop_16x9/gear1/prog_index.m3u8",
                _ => throw new ArgumentException(nameof(signal))
            };
            log.WriteLine($"{DateTimeOffset.UtcNow:O} {signal} {address}");
            StreamSource? network=null;
            if (signal is "radio" or "radio-audio" or "mic") network=CheckRadioSource(log);
            if (signal=="bili")
            {
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var room=BiliLiveApi.RoomAsync(roomId,null,timeout.Token).GetAwaiter().GetResult();
                if (!room.Live) throw new InvalidOperationException("Offline");
                var routes=BiliLiveApi.RoutesAsync(room.Id,null,timeout.Token).GetAwaiter().GetResult();
                network=new StreamSource("Bilibili",routes[0],true,new Uri(room.Link)) { BiliRoom=room.Id };
            }
            Program.Configure().SetupWithoutStarting();
            PlayerSettings.Current = new PlayerPreferences(Volume: 2,MicVolume: 2);
            if (signal=="mic-input")
            {
                using var reader=new StreamReader(Console.OpenStandardInput());
                if (!Uri.TryCreate(reader.ReadLine(),UriKind.Absolute,out var supplied) ||
                    supplied.Scheme is not ("rtmp" or "rtmps") || !supplied.Host.EndsWith(".48.cn",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                network=new StreamSource("Room",supplied,true);
                PlayerSettings.Current=new PlayerPreferences(Volume:25,MicVolume:90);
            }
            if (signal is "mic" or "mic-input")
            {
                RoomsView.CheckMicOnline(network!.Address,log);
                return 0;
            }
            var source = network ?? new StreamSource("Online test signal",new Uri(address),signal == "live",PreferHighQuality:signal == "replay");
            var view = new PlayerWindow(source)
            {
                _probeRadio=signal is "radio" or "radio-audio", _radioAudioOnly=signal=="radio-audio",
                _probeBiliPlayer=signal=="bili", ShowActivated = false, ShowInTaskbar = false, WindowDecorations = WindowDecorations.None,
                WindowStartupLocation = WindowStartupLocation.Manual, Width = 960, Height = 640
            };
            try { view.ExerciseOnline(log); }
            finally
            {
                if (!view._closed) view.Close();
                if (view._probeBiliPlayer) NativeVideoChecks.Pump(view._biliWorker,5000,"chat shutdown");
                NativeVideoChecks.Pump(Task.WhenAll(Disposals.ToArray()),23000,"network decoder shutdown");
            }
            log.WriteLine("PASS Closed and released the network decoder");
            return 0;
        }
        catch (Exception ex) { log.WriteLine("FAIL "+(signal is "radio" or "radio-audio" or "mic" or "mic-input" ? ex.GetType().Name+" "+ex.StackTrace : signal=="bili" ? ex.GetType().Name+" "+(ex is InvalidOperationException or BiliLiveApi.Problem ? ex.Message.Split('?')[0] : "") : ex.ToString())); return 2; }
        finally { MediaHub.Shutdown(); }
    }

    private static StreamSource CheckRadioSource(StreamWriter log)
    {
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var live=new FeedQuery(false,false).ReadAsync("0",stop.Token).GetAwaiter().GetResult();
        var radio=live.Items.FirstOrDefault(b=>b.Radio && b.IsLive && b.Personal);
        if (radio==null) throw new InvalidOperationException("No public radio on air");
        var detail=Pocket.PostAsync("/live/api/v1/live/getLiveOne",
            new System.Text.Json.Nodes.JsonObject { ["liveId"]=radio.Id,["type"]=1,["userId"]="0" },
            stop.Token,"").GetAwaiter().GetResult();
        var cold=RoomBroadcast.Resolve(radio with { HostId="",Host="",Avatar="",IsLive=false },detail,false);
        var warm=RoomBroadcast.Resolve(radio,detail,false);
        log.WriteLine($"detail.user={detail.At("user").ValueKind} detail.userInfo={detail.At("userInfo").ValueKind}");
        if (!cold.IsLive || !cold.Personal || !cold.Radio || cold.HostId!=radio.HostId || cold.HostId!=warm.HostId)
            throw new InvalidOperationException("Radio host mismatch");
        log.WriteLine("PASS Room share without cached host, room header and live feed resolve the same radio host");
        var (url,_)=FeedQuery.StreamFrom(cold,detail);
        return LivePlayback.MemberSource(cold,url) ?? throw new InvalidOperationException("Missing address");
    }

    // The picture and audio are the real network signal. Simulate only the social
    // events. StartupProbe prevents a chat connection and the Send button stays off.
    private void ExerciseLiveEmoji(StreamWriter log)
    {
        if (!StartupProbe.Active || !Source.Live) throw new InvalidOperationException();
        CheckOverlays(log);
        SetBroadcast(new Broadcast("9000","DASH-IF","直播测试","101","","","直播","",0,false,true,false,false,"SNH48"));
        SetChatOpen(true);
        NativeClipChecks.Flush(this);
        var chat=(LiveChatPanel)ChatHost.Child!;
        string? last=null;
        chat.LineArrived+=line=>last=line.Body;
        chat.LoadPreview();
        NativeClipChecks.Flush(this);
        if(last!="期待下次的舞台❤️😁" || _feed.Count==0) throw new InvalidOperationException("Emoji did not reach overlay");
        var input=chat.GetVisualDescendants().OfType<TextBox>().Single();
        var trigger=input.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="LiveEmoji");
        if(!trigger.IsEffectivelyVisible || trigger.Bounds.Width<24 || trigger.Flyout is not Flyout flyout)
            throw new InvalidOperationException("Missing live chat picker");
        var path=Path.GetDirectoryName(((FileStream)log.BaseStream).Name)!;
        void SaveChat(string file)
        {
            NativeClipChecks.Flush(this);
            using var shot=new RenderTargetBitmap(PixelSize.FromSize(chat.Bounds.Size,1));
            shot.Render(chat);
            shot.Save(Path.Combine(path,file+".png"),PngBitmapEncoderOptions.Default);
        }
        input.Text="晚上好";
        input.CaretIndex=2;
        flyout.ShowAt(trigger);
        NativeClipChecks.Flush(this);
        if(flyout.Content is not Control panel || !flyout.IsOpen) throw new InvalidOperationException("Picker did not open");
        var buttons=panel.GetVisualDescendants().OfType<Button>().Where(b=>b.Name=="EmojiChoice").ToArray();
        if(buttons.Length!=40) throw new InvalidOperationException($"Unexpected choices {buttons.Length}");
        buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        NativeClipChecks.Flush(this);
        if(input.Text!="晚上😊好" || flyout.IsOpen || input.CaretIndex!=4)
            throw new InvalidOperationException("Incorrect emoji position or dismissal");
        SaveChat("Live-emoji");
        input.Text=new string('字',99);
        input.CaretIndex=99;
        SaveChat("Live-limit");
        if(EmojiPicker.Insert(input,"😁") || input.Text.Length!=99 ||
            trigger.TranslatePoint(default,input) is not { } pos || pos.X+trigger.Bounds.Width>input.Bounds.Width)
            throw new InvalidOperationException("Invalid live emoji length or bounds");
        log.WriteLine("PASS Live picker opened a page of 40 choices, inserted at caret, dismissed, respected 100 limit and rendered Pocket tags");
        input.Clear();
        SetChatOpen(false);
    }

    private void ExerciseOnline(StreamWriter log)
    {
        var total = Stopwatch.StartNew();
        NativeClipChecks.ShowOffscreen(this);
        NativeVideoChecks.Pump(InitializePlayer(),22000,"creating network player");
        string State() => $"elapsed={total.ElapsedMilliseconds}ms state={_player?.State} time={_player?.Time}ms frames={_media?.Statistics.DisplayedPictures} audio={_media?.Statistics.PlayedAudioBuffers} track={_player?.AudioTrack} muted={_player?.Mute} volume={_player?.Volume} jump={_jump?.Target} reopened={_jump?.Reopened}";
        void Until(Func<bool> done,string action)
        {
            long start = total.ElapsedMilliseconds, next = start+3200;
            do
            {
                Dispatcher.UIThread.RunJobs();
                Tick(null,EventArgs.Empty);
                if (_retryJump != null || Retry.IsVisible && !_busy || total.ElapsedMilliseconds-start > 42000)
                    throw new InvalidOperationException($"{action} {State()} {Notice.Text}");
                if (done()) return;
                if (total.ElapsedMilliseconds > next)
                {
                    next+=3200;
                    log.WriteLine("  "+State());
                }
                NativeVideoChecks.Pump(Task.Delay(72),2000,action);
            } while (true);
        }
        bool Output() => !_busy && _ready && _jump == null && !_landingHidden &&
            _player is { Mute:false, AudioTrack:>=0, Volume:>0 } &&
            _media?.Statistics.DisplayedPictures > 2 && _media.Statistics.PlayedAudioBuffers > 0;
        if (_probeRadio)
        {
            Until(()=>_ready && _media?.Statistics.PlayedAudioBuffers>2,"online radio audio");
            if (_radioAudioOnly && !_audio) throw new InvalidOperationException("Audio-only presentation failed");
            if (!_showComments || !CommentsButton.IsVisible || !Options.IsVisible || ChatHost.IsVisible ||
                ChatHost.Child is not LiveChatPanel radio || _broadcast?.HostId!=Source.MemberLive?.HostId)
                throw new InvalidOperationException("Radio interaction not attached");
            // Real radio playback, synthetic interaction only. No account or user messages.
            radio.LoadPreview();
            Until(()=>
            {
                if (_audio) NativeClipChecks.Flush(this);
                return _feed.Count>0 && (_audio ? Canvas.IsVisible && Canvas.Bounds.Width>70 : _layer!=null);
            },"radio comments");
            NativeClipChecks.Flush(this);
            if (_audio && (!Canvas.IsEffectivelyVisible || Canvas.Bounds.Height<64 ||
                Canvas.Bounds.Bottom>ControlsBar.Bounds.Y+1)) throw new InvalidOperationException("Invalid audio canvas");
            log.WriteLine($"PASS online radio audio={_media!.Statistics.PlayedAudioBuffers} audioOnly={_audio} sample overlay={_feed.Count} sidebar closed");
            ToggleComments(null,new RoutedEventArgs());
            Until(()=>_feed.Empty && !Canvas.IsVisible && _layer==null,"disable radio overlay");
            ToggleComments(null,new RoutedEventArgs());
            radio.LoadPreview();
            Until(()=>_feed.Count>0 && (_audio ? Canvas.IsVisible : _layer!=null),"enable radio overlay");
            log.WriteLine("PASS radio overlay off and on, no account, no chat subscription");
            return;
        }
        Until(() => Output() && (Source.Live || Seek.IsEnabled && _timelineLength > 900000),"network start");
        log.WriteLine($"PASS Buffered DASH={_dash!=null} Network audio and video ready length={_timelineLength}ms "+State());
        void Advance(long duration)
        {
            var current = _player!;
            var video = _media!;
            long start = current.Time, frames = video.Statistics.DisplayedPictures, audio = video.Statistics.PlayedAudioBuffers;
            Until(() => Output() && current == _player && current.Time-start >= duration &&
                video.Statistics.DisplayedPictures-frames >= duration/100 && video.Statistics.PlayedAudioBuffers-audio > 4,
                "continuous audio and video");
            log.WriteLine($"PASS A/V advanced {current.Time-start}ms, +{video.Statistics.DisplayedPictures-frames} displayed, +{video.Statistics.PlayedAudioBuffers-audio} audio buffers "+State());
        }
        if (Source.Live)
        {
            if (_player!.Time>86_400_000 && Clock.Text?.Length>8)
                throw new InvalidOperationException("Absolute live clock shown as elapsed time");
            if (Seek.IsVisible) throw new InvalidOperationException("Linear live must not expose a replay slider");
            if (_probeBiliPlayer)
            {
                Until(()=>_probeCommentCount>0 && _layer!=null && _feed.Flight.Active.Count>0,"Bilibili overlay");
                if (!_feed.Top || !NativeVideoChecks.IsTopBand(Video.Ready.Result,_layer!.Handle))
                    throw new InvalidOperationException("Incorrect native overlay bounds");
                var first=_feed.Flight.Active[0];
                double x=first.X;
                Advance(5000);
                if (_feed.Animate && first.X>=x-40) throw new InvalidOperationException("Comments stopped moving");
                log.WriteLine($"PASS Native full-width top band, first message displacement {first.X-x:0} DIP, motion={_feed.Animate}");
                log.WriteLine($"PASS {_probeCommentCount} public comments delivered to video overlay");
                var worker=_biliWorker;
                ToggleComments(null,new RoutedEventArgs());
                Until(()=>worker.IsCompleted && _layer==null,"WebSocket shutdown");
                if (_biliChat!=null || !_feed.Empty || _layer!=null || _showComments || !worker.IsCompletedSuccessfully)
                    throw new InvalidOperationException("Chat did not close");
                log.WriteLine("PASS Disabled chat, released connection, cleared overlay");
                int previous=_probeCommentCount;
                ToggleComments(null,new RoutedEventArgs());
                Until(()=>_probeCommentCount>previous && _layer!=null && _feed.Flight.Active.Count>0,"Bilibili chat reconnect");
                log.WriteLine("PASS New message rendered after re-enabling chat");
                return;
            }
            ExerciseLiveEmoji(log);
            NativeClipChecks.Flush(this);
            var decoder=_player;
            var placement=ClientSize;
            var position=Position;
            var pinned=Topmost;
            var panel=ChatHost.Child;
            MiniClick(null,new RoutedEventArgs());
            NativeClipChecks.Flush(this);
            if (_mini==null || !ChatHost.IsVisible || ChatHost.Child!=panel || !Topmost || Stage.Bounds.Width<240 ||
                !Mini.IsVisible || !Snapshot.IsEnabled || Math.Abs(ChatHost.Bounds.Width-MiniSide)>1)
                throw new InvalidOperationException($"Mini layout {ClientSize} {Stage.Bounds} chat={ChatHost.IsVisible} snapshot={Snapshot.IsEnabled}");
            log.WriteLine($"PASS Mini live layout {ClientSize}, video stage {Stage.Bounds.Size} and chat {ChatHost.Bounds.Size}");
            Advance(1500);
            SnapshotClick(null,new RoutedEventArgs());
            Until(()=>!_savingFrame,"saving snapshot");
            var photo=DownloadIndex.Read([AppState.DataFolder],default).SingleOrDefault(f=>f.Member=="直播测试" && f.Kind==FileKind.Photo);
            if (photo==null || !CompleteFrame(photo.FileName)) throw new InvalidOperationException("Snapshot was not saved: "+FrameText.Text);
            using (var png=new Bitmap(photo.FileName))
            {
                if (png.PixelSize.Width<100 || png.PixelSize.Height<100) throw new InvalidOperationException("Snapshot size");
                log.WriteLine($"PASS Native video frame {png.PixelSize} archived under member");
            }
            SetChatOpen(false);
            NativeClipChecks.Flush(this);
            SetChatOpen(true);
            NativeClipChecks.Flush(this);
            LeaveMini();
            NativeClipChecks.Flush(this);
            if (_mini!=null || ChatHost.IsVisible || ChatHost.Child!=panel || _player!=decoder ||
                Math.Abs(ClientSize.Width-placement.Width)>1 || Math.Abs(ClientSize.Height-placement.Height)>1 ||
                Topmost!=pinned || Math.Abs(Position.X-position.X)>2 || Math.Abs(Position.Y-position.Y)>2)
                throw new InvalidOperationException($"Restore {placement} {position} -> {ClientSize} {Position}");
            log.WriteLine("PASS Mini toggle preserves decoder, chat session, size, position and pin state");
            Advance(18000);
            return;
        }
        void Land(string phase,Action input)
        {
            var mark = total.ElapsedMilliseconds;
            input();
            var pending = _jump ?? throw new InvalidOperationException("No jump submitted");
            Until(Output,phase);
            long time = _player!.Time;
            if (time < pending.Target-2500 || time > pending.Target+10500)
                throw new InvalidOperationException($"Landed on a different segment {pending.Target} " + State());
            log.WriteLine($"PASS {phase} target={pending.Target}ms confirmed={time}ms wait={total.ElapsedMilliseconds-mark}ms "+State());
            Advance(2100);
        }
        Land("pointer drag",() => ExercisePointer(.71,true,log));
        Land("pointer click backwards",() => ExercisePointer(.14,false,log));
        if (_timelineLength > 2430000) Land("40:19",() => RequestJump(2419000,_timelineLength));
        Land("rapid keyboard skips",() => { JumpKey(Key.Right); JumpKey(Key.Right); });
        PlayClick(this,new RoutedEventArgs());
        Until(() => _player?.State == LibVLCSharp.Shared.VLCState.Paused,"pause");
        PlayClick(this,new RoutedEventArgs());
        Until(Output,"resume");
        Advance(9200);
    }
}
