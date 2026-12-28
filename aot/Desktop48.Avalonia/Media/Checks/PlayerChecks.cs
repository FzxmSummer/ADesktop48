using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Embedding;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    // Explicit offline checks only. The visual fixture uses the same chat parser callbacks and drawing
    // code as the HWND layer. NativeVideoChecks independently plays a generated, silent clip.
    // Render window chrome only. No media URL is opened, and no chat subscription is started.
    internal static void CheckTheme(string output,Action<bool,string> check)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        var sample=FollowBubble.Sample();
        var player=new PlayerWindow(new StreamSource("Preview",new Uri("https://example.invalid"),true));
        bool initial=Appearance.Dark;
        try
        {
            player.SetBroadcast(sample.Live! with { Host=sample.Name });
            player.Content=null;
            player.Stage.Children.Remove(player.Video);
            using var surface=new EmbeddableControlRoot { Content=player.Layout,Width=790,Height=710 };
            surface.Prepare();
            var chat=(LiveChatPanel)player.ChatHost.Child!;
            player.SetChatOpen(true);
            chat.LoadPreview();
            var compact=MiniSize(9d/16,new Size(1440,860),true);
            player._mini=new(default,new Size(790,710),new Size(248,280),WindowState.Normal,false,true,0);
            player.MiniButton();
            player.TopBar.Height=MiniHeader;
            chat.SetCompact(true);
            player.Compact(compact.Width);
            surface.Width=compact.Width;
            surface.Height=compact.Height;
            player.Layout.Measure(compact);
            player.Layout.Arrange(new Rect(compact));
            for (int i=0;i<4;i++) { Dispatcher.UIThread.RunJobs(); player.Layout.UpdateLayout(); }
            using (var mini=new RenderTargetBitmap(PixelSize.FromSize(compact,1)))
            {
                mini.Render(player.Layout);
                mini.Save(Path.Combine(output,"Player-mini.png"),PngBitmapEncoderOptions.Default);
            }
            check(player.Stage.Bounds.Width>=248 && player.ChatHost.Bounds.Width==MiniSide &&
                player.Screen.TranslatePoint(new Point(player.Screen.Bounds.Width,0),player.Layout)?.X<=player.Stage.Bounds.Width+1 &&
                player.Heading.Bounds.Width>100 && chat.Bounds.Height>340,
                "Portrait mini window fits player tools, conversation and header");
            check(MiniCorner(new PixelRect(100,150,1600,900),default,1.5,new Size(500,400))==new PixelPoint(926,426),
                "Mini player uses scaled work area and monitor origin");
            player._mini=null;
            player.TopBar.Height=56;
            player.MiniButton();
            chat.SetCompact(false);
            player.Compact(790);
            surface.Width=790;
            surface.Height=710;
            foreach (var dark in new[]{initial,!initial})
            {
                Appearance.SetDark(dark);
                player.Layout.Measure(new Size(790,710));
                player.Layout.Arrange(new Rect(0,0,790,710));
                for (int i=0;i<3;i++) { Dispatcher.UIThread.RunJobs(); player.Layout.UpdateLayout(); }
                check(player.Layout.Background==Skin.Surface && player.Heading.Foreground==Skin.Ink &&
                    chat.Background==Skin.Surface && player.ChatHost.Child==chat &&
                    player.Clock.Foreground==Skin.Ink && (Skin.Surface.Color.R<128)==dark &&
                    player.ControlsBar.Background is LinearGradientBrush bar &&
                    (bar.GradientStops[0].Color.R<128)==dark,
                    $"Open player follows {(dark ? "dark" : "light")} palette in place, retaining the chat panel");
                using var bitmap=new RenderTargetBitmap(new PixelSize(790,710));
                bitmap.Render(player.Layout);
                bitmap.Save(Path.Combine(output,dark ? "Player-dark.png" : "Player-light.png"),PngBitmapEncoderOptions.Default);
                var bounds=player.Stage.Bounds;
                chat.SelectRank(true);
                for (int i=0;i<3;i++) { Dispatcher.UIThread.RunJobs(); player.Layout.UpdateLayout(); }
                check(player.Stage.Bounds==bounds && chat.Bounds.Width>250 && player.Popularity.Text=="",
                    "Switching to contributions keeps video bounds and avoids duplicate metrics");
                using var rank=new RenderTargetBitmap(new PixelSize(790,710));
                rank.Render(player.Layout);
                rank.Save(Path.Combine(output,dark ? "Contributions-dark.png" : "Contributions-light.png"),PngBitmapEncoderOptions.Default);
                chat.SelectRank(false);
                player.Layout.UpdateLayout();
            }
        }
        finally
        {
            Appearance.SetDark(initial);
            player.OnClosed(null,EventArgs.Empty);
        }
    }

    internal static int CheckPlayer(bool english = false)
    {
        var dir = Path.Combine(Path.GetTempPath(), "Desktop48-player-" + Environment.ProcessId);
        Directory.CreateDirectory(dir);
        StartupProbe.Testing(dir);
        if (english) File.WriteAllText(Path.Combine(dir, "appearance.json"),
            """{"English":true,"Dark":true,"FontName":"Microsoft YaHei UI"}""");
        using var log = new StreamWriter(Path.Combine(dir,"player.txt")) { AutoFlush = true };
        try
        {
            Program.Configure().SetupWithoutStarting();
            CheckJumpSamples(log);
            CheckAudioState(log);
            CheckPlaybackHealth(log);
            var item = new Broadcast("9000","晚风与星光","林晚晴","101","","","直播","1,264 人气",0,false,true,false,false,"SNH48");
            var player = new PlayerWindow(new StreamSource(item.FullTitle, new Uri("https://example.invalid/preview"),true));
            player.SetBroadcast(item);
            try { player.CheckLayout(dir, log); }
            finally { player.OnClosed(null, EventArgs.Empty); }
            var replay = new PlayerWindow(new StreamSource("竖屏回放", new Uri("https://example.invalid/replay.m3u8"), false,
                Comments: new Uri("https://example.invalid/comments"), PreferHighQuality:true));
            try { replay.CheckReplayBar(dir, log); }
            finally { replay.OnClosed(null, EventArgs.Empty); }
            NativeClipChecks.Run(log);
            CheckNativeBar(log, live:true);
            CheckNativeBar(log, live:false);
            NativeVideoChecks.Run(dir, log);
            CheckPlayerLifetime(dir, log);
            return 0;
        }
        catch (Exception ex) { log.WriteLine(ex); return 2; }
        finally { MediaHub.Shutdown(); }
    }

    private void CheckReplayBar(string dir, StreamWriter log)
    {
        Content = null;
        Stage.Children.Remove(Video);
        var scene = new Border { Child = new Fixture(), HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true };
        Stage.Children.Insert(Stage.Children.Count-1, scene);
        using var surface = new EmbeddableControlRoot { Content = Layout, Width=960, Height=680, RequestedThemeVariant=ThemeVariant.Dark };
        surface.Prepare();
        ReadyForPlayback(false,9d/16);
        SetResolution(720,1280);
        if (!_showComments || _comments?.Count != 2 || _feed.Count != 1 || !CommentsButton.Classes.Contains("on"))
            throw new InvalidOperationException("The first replay comment was not loaded automatically.");
        log.WriteLine("PASS Replay loads its timed overlay on first frame without input");
        ToggleComments(null, new RoutedEventArgs());
        if (!PlayerSettings.Read().LiveComments || PlayerSettings.Read().ReplayComments || !_feed.Empty ||
            _comments != null || _commentRequest != null || _layer != null)
            throw new InvalidOperationException("Replay visibility leaked into live settings.");
        var second = new PlayerWindow(Source);
        try
        {
            if (second._showComments) throw new InvalidOperationException("Replay preference was lost on reopen.");
            ToggleComments(null, new RoutedEventArgs());
            if (!second._showComments || _feed.Count != 1 || !PlayerSettings.Read().ReplayComments)
                throw new InvalidOperationException("Re-enabling the overlay failed to re-sync the cursor.");
            log.WriteLine("PASS Replay visibility survives reopen and re-syncs existing windows without touching live");
        }
        finally { second.OnClosed(null, EventArgs.Empty); }
        Canvas.IsVisible = true;
        Seek.IsEnabled = StartStop.IsEnabled = true;
        StartStop.Content = IconView(Glyph.Pause,18,true);
        Clock.Text = "04:29 / 1:39:28";
        Seek.Value = .55;
        var now = Environment.TickCount64;
        void Draw()
        {
            for (int i=0; i<4; ++i)
            {
                Layout.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                scene.Width = Video.Width;
                scene.Height = Video.Height;
            }
        }
        foreach (var (state, w, h) in new[] { (WindowState.Normal,610,420), (WindowState.Maximized,1600,860),
            (WindowState.FullScreen,2560,1440), (WindowState.Normal,960,680) })
        {
            SetPresentation(state);
            surface.Width = Layout.Width = w;
            surface.Height = Layout.Height = h;
            Layout.Measure(new Size(w,h));
            Layout.Arrange(new Rect(0,0,w,h));
            Draw();
            var stage = Stage.Bounds;
            var size = new Size(Video.Width,Video.Height);
            for (int i = 0; i < 8; i++)
            {
                var point = new Point(50+i*9, 90);
                UpdateVisibility(now,point);
                Draw();
                if (i == 0) CheckTimeline(dir, log);
                var visibleBottom = (stage.Height + Video.Height) / 2 - Video.InsetPixels / RenderScaling;
                if (!ControlsBar.IsVisible || !Seek.IsVisible || Seek.Bounds.Width < w*.85 ||
                    w >= 940 && (!Resolution.IsVisible || !Quality.IsVisible || Resolution.Text != "720×1280") ||
                    visibleBottom > ControlsBar.Bounds.Y + .51 || TransportLeft.Bounds.Right > TransportRight.Bounds.Left)
                    throw new InvalidOperationException($"Replay {state} {w} video bottom {visibleBottom}, toolbar {ControlsBar.Bounds}, seek {Seek.Bounds}, left {TransportLeft.Bounds}, right {TransportRight.Bounds}");
                if (i==0 && state != WindowState.Normal)
                {
                    using var bitmap = new RenderTargetBitmap(new PixelSize(w,h));
                    bitmap.Render(Layout);
                    bitmap.Save(Path.Combine(dir,"Replay-"+state+".png"),PngBitmapEncoderOptions.Default);
                }
                UpdateVisibility(now+HideDelay+1, point);
                Draw();
                if (ControlsBar.IsVisible || Video.InsetPixels != 0 || stage != Stage.Bounds || new Size(Video.Width,Video.Height) != size)
                    throw new InvalidOperationException("Replay controls moved the video or stayed open while idle.");
                now += HideDelay+5;
            }
            log.WriteLine($"PASS {state} {w}x{h} replay reserves the full seek bar and hides it without rescaling through eight cycles");
        }
    }

    private void CheckLayout(string dir, StreamWriter log)
    {
        void Check(bool value, string label)
        {
            if (!value) throw new InvalidOperationException(label);
            log.WriteLine("PASS " + label);
        }
        Content = null;
        Stage.Children.Remove(Video);
        var scene = new Border { IsVisible = false, HorizontalAlignment = HorizontalAlignment.Center, ClipToBounds = true };
        Stage.Children.Insert(Stage.Children.Count-1,scene);
        var layout = Layout;
        using var surface = new EmbeddableControlRoot { Content = layout, Width = 960, Height = 680, RequestedThemeVariant = ThemeVariant.Dark };
        surface.Prepare();
        void Arrange(int w, int h)
        {
            // Drive the normal Layout.SizeChanged and Stage.SizeChanged handlers.
            // Do not call Compact/Fit from a test-only visibility path.
            surface.Width = layout.Width = w;
            surface.Height = layout.Height = h;
            layout.Measure(new Size(w,h));
            layout.Arrange(new Rect(0,0,w,h));
            for (int i=0; i<3; i++) { Dispatcher.UIThread.RunJobs(); layout.UpdateLayout(); }
            // A new toolbar height may trigger a second Stage.SizeChanged pass.
            // Sync the stand-in for the removed child HWND with the final video bounds.
            for (int pass=0; scene.IsVisible && pass<3 &&
                (scene.Width!=Video.Width || scene.Height!=Video.Height); pass++)
            {
                scene.Width = Video.Width;
                scene.Height = Video.Height;
                layout.UpdateLayout();
            }
        }
        void Save(string label, int w=960, int h=680)
        {
            Arrange(w, h);
            using var bitmap = new RenderTargetBitmap(new PixelSize(w,h));
            bitmap.Render(layout);
            bitmap.Save(Path.Combine(dir,label+".png"),PngBitmapEncoderOptions.Default);
            if (ControlsBar.IsVisible)
                Check(Screen.TranslatePoint(new Point(Screen.Bounds.Width, 0),layout)?.X <= w - ControlsBar.Margin.Right &&
                    StartStop.Bounds.Width > 0, label + " controls fit " + w + "x" + h);
        }
        void CheckStable(string mode)
        {
            var stage = Stage.Bounds;
            var size = new Size(Video.Width, Video.Height);
            var picture = scene.TranslatePoint(default, layout);
            var chatBounds = ChatHost.Bounds;
            bool reported = false;
            bool Stable(bool visible)
            {
                Arrange((int)layout.Width, (int)layout.Height);
                bool stable = ControlsBar.IsVisible == visible && stage == Stage.Bounds && chatBounds == ChatHost.Bounds &&
                    new Size(Video.Width, Video.Height) == size && scene.TranslatePoint(default, layout) == picture;
                if (!stable && !reported)
                {
                    reported = true;
                    log.WriteLine($"{mode}: controls expected {visible} actual {ControlsBar.IsVisible}, stage {stage} -> {Stage.Bounds}, video {size} -> {Video.Width}x{Video.Height}, origin {picture} -> {scene.TranslatePoint(default, layout)}, chat {chatBounds} -> {ChatHost.Bounds}");
                }
                return stable;
            }
            bool ok = CanAutoHide && Grid.GetRow(ControlsBar) == 1;
            var time = Environment.TickCount64;
            for (int i=0; i<8; i++)
            {
                var point = new Point(18 + i*11, 110);
                UpdateVisibility(time, point);
                ok &= Stable(true);
                UpdateVisibility(time + HideDelay + 1, point);
                ok &= Stable(false) && Video.InsetPixels == 0;
                time += HideDelay + 10;
            }
            UpdateVisibility(time, new Point(201,110));
            ok &= Stable(true);
            Check(ok, mode + " preserves picture size, origin and chat bounds through eight idle/wake cycles");
        }
        Save("Loading");
        Check(Spinner.IsVisible && !_ready && !Retry.IsVisible,"Initial loading and retry states");
        ReadyForPlayback(false,9d/16);
        VisualButton(StartStop,Glyph.Pause,"暂停",filled:true);
        Clock.Text = "12:04";
        StartStop.IsEnabled = true;
        scene.IsVisible = true;
        scene.Child = new Fixture();
        var chat = (LiveChatPanel)ChatHost.Child!;
        chat.LoadPreview();
        Canvas.FixedTime = Environment.TickCount64 + 1000;
        Canvas.IsVisible = true;
        Check(_showComments && !ChatHost.IsVisible && _feed.Count == 5 && Popularity.Text == (Appearance.English ? $"109 online  ·  {8751:N0} gifts" : $"109 在线  ·  {8751:N0} 礼物"),"Overlay events when chat sidebar is collapsed");
        void CheckAuto(double ratio, int w, int h, string label)
        {
            _ratio = ratio;
            var size = TargetClient(ratio, new Size(w,h), TopBar.Bounds.Height, 0);
            Save(label,(int)size.Width,(int)size.Height);
            Check(Math.Abs(Stage.Bounds.Width - Video.Width) <= 1 && Math.Abs(Stage.Bounds.Height - Video.Height) <= 1 &&
                Video.InsetPixels == (int)Math.Ceiling(ControlsBar.Bounds.Height * RenderScaling) &&
                size.Width <= w && size.Height <= h,
                label + " matches stage and picture without cropping or ambient margins");
            Check(TransportLeft.Bounds.Right <= TransportRight.Bounds.Left && Screen.Bounds.Width >= 30 &&
                (Heading.Bounds.Width > 40 || !TopBar.IsVisible) && Canvas.Bounds.Bottom <= Stage.Bounds.Height+1,
                label + " compact controls and title stay inside narrow playback windows");
        }
        CheckAuto(9d/16, 1600, 978, "Player");
        CheckStable("Windowed portrait");
        WindowState = WindowState.Minimized;
        Check(!ControlsBar.IsVisible && !_edge.IsEnabled && !_frames.IsEnabled,
            "Minimizing stops the controls and overlay timers, with the toolbar hidden");
        WindowState = WindowState.Normal;
        Check(ControlsBar.IsVisible && TopBar.IsVisible, "Restoring the player reveals controls again");
        // Minimize releases the native overlay. In the off-screen fixture
        // QueueDraw is disabled, so restore its visual stand-in explicitly.
        Canvas.IsVisible = true;
        ShowTransport(false);
        Save("Windowed-idle", (int)layout.Width, (int)layout.Height);
        ShowTransport(true);
        CheckAuto(9d/16, 940, 665, "Portrait-small");
        CheckStable("Small portrait");
        CheckAuto(9d/16, 570, 497, "Portrait-minimum");
        CheckStable("Minimum width portrait");
        CheckAuto(9d/16, 1200, 770, "Portrait-medium");
        CheckAuto(3d/4, 1200, 930, "Portrait-3x4");
        CheckAuto(1, 1300, 780, "Square");
        CheckAuto(16d/9, 1500, 890, "Landscape");
        CheckAuto(4d/3, 1200, 770, "Landscape-4x3");
        Check(Aspect(1920,1080,1,1,LibVLCSharp.Shared.VideoOrientation.RightTop) == 9d/16 &&
              Math.Abs(Aspect(720,576,16,15,LibVLCSharp.Shared.VideoOrientation.TopLeft)-4d/3)<.0001 &&
              Aspect(0,0,0,0,LibVLCSharp.Shared.VideoOrientation.TopLeft) == 0, "Rotation, pixel aspect and missing metadata");
        _ratio=9d/16;
        Arrange(450,913);
        SetChatOpen(true);
        Save("Chat",1050,700);
        var contentBounds=Stage.Bounds;
        chat.SelectRank(true);
        Save("Contributions",1050,700);
        Check(Stage.Bounds==contentBounds && Popularity.Text=="","Contributions preserve frame and replace header metrics");
        chat.SelectRank(false);
        Save("Small",610,420);
        CheckStable("Narrow window with chat");
        SetChatOpen(false);
        Check(ReferenceEquals(chat, ChatHost.Child), "Opening and collapsing reuses the same chat session");
        _ratio = 16d/9;
        Fit();
        Save("Wide");
        SetPresentation(WindowState.Maximized);
        Arrange(1600, 860);
        CheckStable("Maximized landscape");
        _ratio = 9d/16;
        Fit();
        Save("Maximized-portrait", 1600, 900);
        CheckStable("Maximized portrait");
        ShowTransport(false);
        Save("Maximized-idle", 1600, 900);
        ShowTransport(true);
        _ratio = 16d/9;
        Fit();
        Check(ReturnState(WindowState.Maximized) == WindowState.Maximized &&
            ReturnState(WindowState.Normal) == WindowState.Normal &&
            ReturnState(WindowState.Minimized) == WindowState.Normal, "Return to the saved normal or maximized window state");
        var originalChat = ChatHost.Child;
        var originalFont = _feed.Font;
        SetPresentation(WindowState.FullScreen);
        SetResolution(1920,1080);
        Save("Fullscreen", 1600, 900);
        Check(!TopBar.IsVisible && FullInfo.IsVisible && _barInset > 0 &&
            StartStop.Bounds.Width >= 44 && Screen.Bounds.Height >= 40 && Canvas.Magnification > 1 &&
            Canvas.Bounds.Bottom <= ControlsBar.Bounds.Y + 1, "Large controls and scaled comments remain above the covered edge");
        var videoSize = new Size(Video.Width, Video.Height);
        long stamp = Environment.TickCount64;
        var pointer = new Point(410, 225);
        UpdateVisibility(stamp, pointer);
        UpdateVisibility(stamp + HideDelay + 1, pointer);
        Save("Immersive", 1600, 900);
        Check(!ControlsBar.IsVisible && _barInset == 0 && new Size(Video.Width, Video.Height) == videoSize,
            "Idle full-screen view keeps the video geometry stable while hiding transport");
        UpdateVisibility(stamp + HideDelay + 2, new Point(424, 225));
        Check(ControlsBar.IsVisible, "Any deliberate mouse movement over the picture reveals controls");
        CheckStable("Full-screen landscape");
        _seeking = true;
        UpdateVisibility(stamp + HideDelay * 3, pointer);
        UpdateVisibility(stamp + HideDelay * 5, pointer);
        Check(ControlsBar.IsVisible, "Seeking holds controls open");
        _seeking = false;
        _volumeDrag = true;
        UpdateVisibility(stamp + HideDelay * 6, null);
        Check(ControlsBar.IsVisible, "Volume drag holds controls even after leaving the track");
        _volumeDrag = false;
        _paused = true;
        UpdateVisibility(stamp + HideDelay * 8, null);
        Check(ControlsBar.IsVisible, "Pause keeps controls visible");
        _paused = false;
        SetChatOpen(true);
        Save("FullscreenChat", 1440, 810);
        Check(ControlsBar.Bounds.Right <= Stage.Bounds.Width + 1 && ChatHost.IsVisible &&
            ReferenceEquals(originalChat, ChatHost.Child), "Full-screen controls leave the chat composer accessible");
        Check(Canvas.Bounds.Bottom <= scene.Bounds.Bottom + 1 && Canvas.Bounds.Left >= scene.Bounds.Left - 1,
            "Comments stay inside the visible picture after letterboxing");
        CheckStable("Full-screen with chat");
        SetChatOpen(false);
        _ratio = 9d/16;
        Arrange(850, 650);
        CheckStable("Full-screen portrait");
        long idle = Environment.TickCount64 + HideDelay * 20;
        UpdateVisibility(idle, null);
        Check(!ControlsBar.IsVisible, "Portrait controls can hide before opening chat");
        SetChatOpen(true);
        Save("FullscreenNarrowChat", 850, 650);
        Check(ControlsBar.IsVisible && ControlsBar.Bounds.Right <= Stage.Bounds.Width + 1 &&
            TransportLeft.Bounds.Right < TransportRight.Bounds.Left,
            "An open chat on a narrow display leaves controls inside the picture and the composer accessible");
        CheckStable("Narrow full-screen chat");
        _ratio = 16d/9;
        SetPresentation(WindowState.Normal);
        Save("Restored", 960, 680);
        Check(!_edge.IsEnabled && TopBar.IsVisible && ControlsBar.IsVisible && Grid.GetRow(ControlsBar) == 1 &&
            ChatHost.IsVisible && Canvas.Magnification == 1 && _feed.Font == originalFont,
            "Leaving full-screen restores window controls, chat state and user font preferences");
        SetChatOpen(false);
        ToggleComments(null, new RoutedEventArgs());
        Check(!_showComments && _feed.Empty && !Canvas.IsVisible && !PlayerSettings.Read().LiveComments &&
            PlayerSettings.Read().ReplayComments,"Hiding live comments clears the overlay and saves live visibility only");
        ToggleComments(null, new RoutedEventArgs());
        for (int i=0; i<10000; i++) _feed.Add("观众","弹幕内容",false,i);
        Check(_feed.Count == 5 && _feed.Next(21000) == 0 && _feed.Empty,"Bounded comments under bursts and zero idle animation");
        _comments = ReplayComments.Parse("[00:00:01]阿晴\t你好\n[00:00:04]晚风\t再见");
        UpdateComments(5000);
        UpdateComments(2100);
        Check(_commentCursor == 1 && _feed.Count == 1,"Replay comment cursor follows backward seek");
        Finished("连接中断",true);
        Check(Retry.IsVisible && !Spinner.IsVisible && !_ready,"Failure exits loading and exposes retry");
        ReadyForPlayback(true,0);
        Check(!Spinner.IsVisible && Splash.IsVisible && _audio, "Audio-only playback leaves loading mode");
    }

    private sealed class Fixture : Control
    {
        public override void Render(DrawingContext dc)
        {
            double w = Bounds.Width, h = Bounds.Height;
            var sky = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft,
                EndPoint = new RelativePoint(0,1,RelativeUnit.Relative), GradientStops =
                { new(Color.Parse("#262257"),0), new(Color.Parse("#815EAD"),.26), new(Color.Parse("#FDAB96"),.50),
                  new(Color.Parse("#DA819D"),.54), new(Color.Parse("#6D5988"),.74), new(Color.Parse("#251E46"),1) } };
            dc.DrawRectangle(sky,null,new Rect(0,0,w,h));
            var rng = new Random(42);
            for(int i=0;i<105;i++)
            {
                var p = new Point(rng.NextDouble()*w,rng.NextDouble()*h*.38);
                double size = rng.NextDouble()*1.15;
                dc.DrawEllipse(Brushes.White,null,p,size,size);
            }
            double radius = h*.06;
            var sun = new Point(w*.66,h*.445);
            var glow = Brush.Parse("#22FFF4B3");
            for(int i=1;i<9;i++) dc.DrawEllipse(glow,null,sun,radius+i*3,radius+i*3);
            dc.DrawEllipse(Brush.Parse("#FFFFD5"),null,sun,radius,radius);
            for(int i=0;i<180;i++)
            {
                double y = .54+rng.NextDouble()*.32;
                double width = rng.NextDouble()*25;
                dc.DrawRectangle(glow,null,new Rect(sun.X+(rng.NextDouble()-.5)*h*(y-.35)-width*.5,h*y,width,2),1,1);
            }
            using var scale = dc.PushTransform(Matrix.CreateScale(w/100,h/100));
            dc.DrawGeometry(Brush.Parse("#907093"),null,Geometry.Parse("M0,43L15,48 26,45 60,53 75,50 100,43 100,54 0,54Z"));
            dc.DrawGeometry(Brush.Parse("#483864"),null,Geometry.Parse("M0,44L24,52 51,55 62,53 76,55 100,49 100,57 0,57Z"));
            dc.DrawGeometry(Brush.Parse("#302748"),null,Geometry.Parse("M0,50L12,54 35,58 0,61Z M100,54L78,58 100,61Z"));
            dc.DrawGeometry(Brush.Parse("#1E1936"),null,Geometry.Parse("M0,69L20,87 45,89 66,85 100,70 100,100 0,100Z"));
        }
    }
}
