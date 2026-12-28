using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Controls.Embedding;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Media;
using Desktop48.Members;
using Desktop48.Social;

namespace Desktop48;

// Opt-in, isolated and offline. This exercises the same native app, resources and UI templates as production.
internal static class UiChecks
{
    // Exercise the bundled VLC plugins with locally generated digital silence, never a network track.
    internal static int Audio()
    {
        var dir = Path.Combine(Path.GetTempPath(),"Desktop48-audio-"+Environment.ProcessId);
        Directory.CreateDirectory(dir);
        StartupProbe.Testing(dir);
        using var log = new StreamWriter(Path.Combine(dir,"audio.txt")) { AutoFlush = true };
        try
        {
            Program.Configure().SetupWithoutStarting();
            for (int i=0; i<2; i++)
            {
                var file = Path.Combine(dir,$"silent-{i}.wav");
                using var wav = new BinaryWriter(File.Create(file));
                // Allow several native time updates after a seek, including on slower audio drivers.
                const int length = 44100 * 3;
                wav.Write("RIFF"u8); wav.Write(length+36); wav.Write("WAVEfmt "u8); wav.Write(16);
                wav.Write((short)1); wav.Write((short)1); wav.Write(22050); wav.Write(44100);
                wav.Write((short)2); wav.Write((short)16); wav.Write("data"u8); wav.Write(length);
                wav.Write(new byte[length]);
            }
            bool ok = VoiceChecks.Run(dir, log);
            MediaHub.Shutdown();
            return ok ? 0 : 1;
        }
        catch (Exception ex) { log.WriteLine(ex); return 2; }
    }

    private static void CheckAlerts(Action<bool,string> check,string output)
    {
        var sample=FollowBubble.Sample();
        var state=new FollowState();
        var first=sample.Live!;
        var second=first with {Id="2",Radio=true};
        check(!state.NewSessions([first],10).Any() && state.NewSessions([first,second],20).SequenceEqual([second]) &&
            !state.NewSessions([first,second],30).Any(),"Alerts ignore existing broadcasts, announce new radio sessions once");
        check(!state.Microphone("1",true,10) && !state.Microphone("1",false,20) && state.Microphone("1",true,30) &&
            !state.Microphone("1",false,50) && !state.Microphone("1",true,70) && state.RecentlyChecked("1",80),
            "Mic alerts use an offline-to-online edge and suppress rapid changes");
        bool room=false,open=false,closed=false;
        var card=FollowBubble.Card(sample,r=>{ if (r) room=true; else open=true; },()=>closed=true);
        using var surface=new EmbeddableControlRoot { Content=card,Width=352,Height=106 };
        surface.Prepare();
        card.Measure(new Size(352,106));
        card.Arrange(new Rect(0,0,352,106));
        card.UpdateLayout();
        using var bmp=new RenderTargetBitmap(new PixelSize(352,106));
        bmp.Render(card);
        bmp.Save(Path.Combine(output,"FollowAlert.png"),PngBitmapEncoderOptions.Default);
        foreach (var b in card.GetVisualDescendants().OfType<Button>()) b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        check(room && open && closed && card.Bounds.Height<=106,"Compact alert offers distinct room, playback and dismiss actions");
    }

    internal static int Run(bool english = false)
    {
        var output = Path.Combine(Path.GetTempPath(),"Desktop48-ui-"+Environment.ProcessId);
        // Windows can reuse a process id between runs. Always isolate the mock profile.
        var dir = Directory.CreateDirectory(Path.Combine(output, Guid.NewGuid().ToString("N"))).FullName;
        using var log = new StreamWriter(Path.Combine(output,"checks.txt")) { AutoFlush = true };
        int total = 0, failed = 0;
        void Check(bool ok,string description)
        {
            total++;
            if (!ok) failed++;
            log.WriteLine((ok ? "PASS " : "FAIL ") + description);
        }
        try
        {
            StartupProbe.Testing(dir);
            if (english) File.WriteAllText(Path.Combine(dir, "appearance.json"),
                """{"English":true,"Dark":true,"FontName":"Microsoft YaHei UI"}""");
            LibraryChecks.Run(Check);
            SocialChecks.Run(Check);
            MediaChecks.Run(Check);
            FfmpegTools.Check(Check);
            Check(Sigua.ValidCode("temporary") && !Sigua.ValidCode("x\r\n") && !Sigua.ValidCode(""),"Only nonempty OAuth codes");
            Check(BiliAccount.AllowedQr("https://passport.bilibili.com/test") &&
                !BiliAccount.AllowedQr("https://passport.bilibili.com.evil.invalid/") &&
                !BiliAccount.AllowedQr("https://www.bilibili.com@invalid.test/"),"Bilibili QR origin and user info checks");
            var biliPage = BiliAccount.ParsePage(JsonElement.Parse("""
                {"rooms":[{"room_id":"987654321012345678","uname":"示例","title":"标题","live_status":1,"keyframe":"http://i.example.invalid/a"},
                    {"roomid":"987654321012345678","live_status":1},{"room_id":3,"live_status":0},{"room_id":-1,"live_status":1}]}
                """));
            Check(biliPage is [{ Id:987654321012345678, Streamer:"示例", Cover:"https://i.example.invalid/a" }],"Bilibili live-only pages, deduplication, IDs and HTTPS covers");
            Check(BiliAccount.SelectCookies([new Cookie("SESSDATA","test"),new Cookie("unrelated","value")])=="SESSDATA=test" &&
                BiliAccount.SelectCookies([new Cookie("buvid3","test")])=="","Bilibili cookie minimization and missing session");
            var account = new BiliAccount();
            account.Accept("SESSDATA=offlineFixture",true);
            Check(new BiliAccount().SignedIn && !Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir,"bili.session"))).Contains("offlineFixture"),"Bilibili DPAPI round trip");
            account.SignOut();
            Check(!new BiliAccount().SignedIn && !File.Exists(Path.Combine(dir,"bili.session")),"Sign-out removes local credential");
            string[] teams = ["SII","NII","HII","X","G","NIII","Z","B","E","J"];
            string[] colors = ["479CD7","C979B6","ED8B53","80BA42","62BBC6","E76E7C","D6A331","8064CA","58ACAB","4D9BDA"];
            string[] surnames = ["林","许","唐","顾","陆","陈","江","苏","周","孟"];
            string[] names = ["晚晴","知夏","小满","南乔","心悦","语桐","初宁","澄","星雨","晴"];
            string[] surnamesLatin = ["Lin","Xu","Tang","Gu","Lu","Chen","Jiang","Su","Zhou","Meng"];
            string[] namesLatin = ["Wanqing","Zhixia","Xiaoman","Nanqiao","Xinyue","Yutong","Chuning","Cheng","Xingyu","Qing"];
            var stars = new JsonArray();
            for (int i=0; i<80; ++i)
            {
                int team = i%10, group = team < 4 ? 0 : team < 7 ? 1 : 2;
                stars.Add((JsonNode)new JsonObject
                {
                    ["realName"] = surnames[team]+names[(team+i/10)%10], ["groupId"] = group+10,
                    ["pinyin"] = surnamesLatin[team]+" "+namesLatin[(team+i/10)%10],
                    ["groupName"] = group == 0 ? "SNH48" : group == 1 ? "GNZ48" : "BEJ48",
                    ["teamId"] = 1+team, ["teamName"] = "Team "+teams[team], ["teamColor"] = colors[team],
                    ["birthday"] = i==0 ? DateTime.Today.ToString("MM-dd") : $"{i%12+1:00}-{i*7%27+1:00}",
                    ["userId"] = 1001+i, ["status"] = 1
                });
            }
            File.WriteAllText(Path.Combine(dir,"members.json"), new JsonObject { ["starInfo"] = stars }.ToJsonString());
            MemberDirectory.GetAsync().GetAwaiter().GetResult();
            Program.Configure().SetupWithoutStarting();
            LibraryChecks.AppearanceChecks(Check);
            CheckAlerts(Check,output);
            PlayerWindow.CheckTheme(output,Check);
            RoomsView.CheckStartupRows(Check, output);
            using var qr = new Bitmap(new MemoryStream(BiliAccount.RenderQr("https://www.bilibili.com/test")));
            Check(qr.PixelSize.Width > 90 && qr.PixelSize.Width == qr.PixelSize.Height,"QR generation and decoding on Native AOT");
            FrameChecks.Run(Check);
            var window = new MainWindow();
            window.ApplyStyling();
            var preview=new FollowBubble(window,FollowBubble.Sample(),(_,_)=>{}) { Opacity=0 };
            preview.Display(false);
            Check(preview.IsVisible && !preview.IsActive && !preview.ShowInTaskbar &&
                preview.Screens.ScreenFromWindow(preview)!=null,"Native alert window is placed on-screen without activation or a taskbar entry");
            preview.Close();
            var originalPage = window.ActivePage;
            var originalFont = Appearance.Font.Name;
            var originalDark = Appearance.Dark;
            var originalCanvas = Skin.Canvas.Color;
            var useFont = originalFont == "Segoe UI" ? "Arial" : "Segoe UI";
            Appearance.SetFont(useFont);
            Dispatcher.UIThread.RunJobs();
            Check(window.FontFamily.Name == useFont && window.ActivePage == originalPage,
                "Open window changes font without recreating the current page");
            Appearance.SetDark(!originalDark);
            Dispatcher.UIThread.RunJobs();
            Check(Skin.Canvas.Color != originalCanvas && window.ActivePage == originalPage,
                "Open window changes palette without recreating the current page");
            Appearance.SetDark(originalDark);
            Appearance.SetFont(originalFont);
            var root = (Control)window.Content!;
            window.Content = null;
            using var surface = new EmbeddableControlRoot { Content = root, Width = 1220, Height = 760 };
            surface.Prepare();
            int width=1220, height=760;
            void Layout()
            {
                surface.Width = root.Width = width;
                surface.Height = root.Height = height;
                root.Measure(new Size(width,height));
                root.Arrange(new Rect(0,0,width,height));
                for (int i=0;i<3;i++) { Dispatcher.UIThread.RunJobs(); root.UpdateLayout(); }
            }
            void WaitUntil(Func<bool> done, int limit=1200)
            {
                var clock = Stopwatch.StartNew();
                do { Thread.Sleep(10); Layout(); } while (!done() && clock.ElapsedMilliseconds < limit);
            }
            void Save(string name)
            {
                Layout();
                using var image = new RenderTargetBitmap(new PixelSize(width,height));
                image.Render(root);
                image.Save(Path.Combine(output,name+".png"),PngBitmapEncoderOptions.Default);
            }
            T Find<T>() where T:Control => root.GetVisualDescendants().OfType<T>().First(x=>x.IsEffectivelyVisible);
            FeedCard[] Cards() => window.ActivePage!.GetVisualDescendants().OfType<FeedCard>().ToArray();
            Layout();
            window.CheckTheme(Check,Layout,Save);
            var feed = (FeedView)window.ActivePage!;
            window.CheckTray(Check, Layout);
            var first = Cards();
            Check(first.Length is >= 10 and < 40 && first.All(c=>c.Bounds.Height>c.Bounds.Width),"Virtualized live cards and cover aspect ratio");
            var buttons = first[0].GetVisualChildren().OfType<Button>().ToArray();
            Check(buttons.Length == 3 && buttons[0].Bounds.Size == first[0].Bounds.Size &&
                  buttons.Skip(1).All(b => b.Bounds.Width >= 28 && b.Bounds.Height >= 26 && b.Focusable) &&
                  !buttons[1].Bounds.Intersects(buttons[2].Bounds), "Playback, menu and recording button hit targets");
            Check(root.GetVisualDescendants().OfType<Button>().Count(b=>b.Classes.Contains("dock"))==5,"Five keyboard-focusable central dock destinations");
            var dock=Find<NavDock>();
            var guest = Find<AccountBadge>();
            Check(guest.TranslatePoint(new Point(guest.Bounds.Width,0),root)!.Value.X <= width &&
                guest.TranslatePoint(default,root)!.Value.X >= dock.TranslatePoint(new Point(dock.Bounds.Width,0),root)!.Value.X,
                "Guest account button is fully visible beside the dock on first layout");
            var dockButtons = dock.GetVisualDescendants().OfType<Button>().Where(b=>b.Classes.Contains("dock")).ToArray();
            var resourceButton = root.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "ResourcesButton");
            var downloads = root.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "DownloadTasks");
            var count = root.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "TransferCount");
            double Left(Control c) => c.TranslatePoint(default,root)!.Value.X;
            double Right(Control c) => Left(c) + c.Bounds.Width;
            bool TransfersFit() => Right(resourceButton) < Left(downloads) && Left(downloads) - Right(resourceButton) < 16 &&
                Right(downloads) < Left(dock) && !count.IsHitTestVisible && Math.Abs(Left(dock) + dock.Bounds.Width/2 - width/2) < 1;
            Check(TransfersFit() && !count.IsVisible && !downloads.Classes.Contains("current"),
                "Idle download button sits next to Resources and leaves the account area free");
            // Both sample tasks are canceled before a worker can access the network.
            var mock = new Transfer(new StreamSource("Fixture",new Uri("https://example.invalid/sample.mp4"),false),dir);
            var record = new Transfer(new StreamSource("Recording",new Uri("https://example.invalid/live"),true) { BroadcastKey="member:"+first[0].EntryId },dir);
            MediaHub.Register(mock);
            MediaHub.Register(record);
            Save("Downloads-active");
            Check(TransfersFit() && count.IsEffectivelyVisible && downloads.Classes.Contains("current") &&
                ((TextBlock)count.Child!).Text == "2" && Left(count) > Left(downloads) &&
                Right(count) <= Right(downloads)+6, "Active downloads and recordings share a count and a highlighted button");
            void PressDownloads() { downloads.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout(); }
            TasksPanel? Panel()=>root.GetVisualDescendants().OfType<TasksPanel>().SingleOrDefault();
            PressDownloads();
            Save("Downloads-panel");
            checkPanel();
            void checkPanel()
            {
                Check(Panel() is { } panel && Left(panel)<50 && Right(panel)<width*.6 &&
                    panel.GetVisualDescendants().OfType<ProgressBar>().Count()==2 && window.ActivePage==feed,
                    "Two tasks open in a left anchored panel above the dock on the existing page");
            }
            PressDownloads();
            Check(Panel()==null && MediaHub.HasActiveTasks,"Toggling the panel leaves downloads running");
            PressDownloads();
            window.DismissOutside(resourceButton);
            Layout();
            Check(Panel()==null && count.IsVisible,"Clicking outside the task panel dismisses only that panel");
            Check(MediaHub.Recording(record.Source.BroadcastKey)==record &&
                AutomationProperties.GetName(buttons[2])==(Appearance.English ? "Stop and save recording" : "停止录制并保存"),
                "Live card shows stop when this broadcast is already recording");
            mock.Cancel();
            mock.Start();
            WaitUntil(()=> !mock.Active);
            Check(count.IsEffectivelyVisible && ((TextBlock)count.Child!).Text == "1", "One running recording remains visible after the download stops");
            record.Cancel();
            record.Start();
            WaitUntil(()=> !record.Active);
            Check(TransfersFit() && !count.IsEffectivelyVisible && !downloads.Classes.Contains("current") && !MediaHub.HasActiveTasks,
                "Stopping the last task clears the highlight while retaining the completed task history");
            Check(MediaHub.Recording(record.Source.BroadcastKey)==null && AutomationProperties.GetName(buttons[2])==Ui.L("录制当前直播"),
                "Stopped recording returns the matching live card to its idle action");
            MediaHub.Transfers.Clear();
            PressDownloads();
            Save("Downloads-empty");
            PressDownloads();
            bool DockAligned()
            {
                var line=dock.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="DockMarker");
                if (dock.Selected == -1) return !line.IsVisible && resourceButton.Classes.Contains("current") &&
                    !dockButtons.Any(b=>b.Classes.Contains("active")) && window.CurrentPage == "Resources";
                if (!line.IsVisible || resourceButton.Classes.Contains("current")) return false;
                var btn=dockButtons[dock.Selected];
                return dockButtons.Count(b=>b.Classes.Contains("active"))==1 && btn.Classes.Contains("active") &&
                    line.Bounds.Size == btn.Bounds.Size && Math.Abs(line.TranslatePoint(new Point(line.Bounds.Width/2,0),root)!.Value.X-
                    btn.TranslatePoint(new Point(btn.Bounds.Width/2,0),root)!.Value.X)<1;
            }
            Check(dock.Bounds.Size==new Size(360,66) && dockButtons.Length==5 && dock.CornerRadius == new CornerRadius(23),
                "Five rounded dock items with one shared Members destination");
            var hitRects = dockButtons.Select(b=>b.Bounds).ToArray();
            for (int i=0; i<dockButtons.Length; ++i) dock.PreviewHover(i);
            dock.PreviewHover(3);
            Save("Dock-hover");
            Check(DockAligned() && dock.Selected==0 && hitRects.SequenceEqual(dockButtons.Select(b=>b.Bounds)),
                "Dock pointer sweep keeps hit regions fixed and does not select a destination");
            dock.PreviewHover(-1);
            void PreviewCards(FeedView view, string label)
            {
                var tile=Cards()[1];
                var before=tile.Bounds;
                var hit=tile.GetVisualChildren().OfType<Button>().Select(b=>b.Bounds).ToArray();
                tile.PreviewHover(true);
                Save(label+"-hover");
                Check(tile.HoverProgress==1 && tile.Bounds==before &&
                    hit.SequenceEqual(tile.GetVisualChildren().OfType<Button>().Select(b=>b.Bounds)),
                    label+" hover leaves card geometry and hit targets unchanged");
                tile.PreviewHover(false);
                int otherTab = label=="Shows" ? 0 : 1;
                view.PreviewTabHover(otherTab);
                Save(label+"-tab");
                Check(tile.HoverProgress==0 && view.HoveredTab==otherTab && tile==Cards()[1],
                    label+" tab hover does not replace the current feed or leave the card lifted");
                view.PreviewTabHover(-1);
            }
            PreviewCards(feed,"Live");
            feed.Refresh();
            Layout();
            Check(first[0]==Cards()[0],"Identical feed refresh preserves realized card instances");
            var scroll = Find<ListBox>().GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0,350);
            Layout();
            var at = scroll.Offset.Y;
            void SwitchSection(string name,int index)
            {
                var tabs = window.ActivePage!.GetVisualDescendants().OfType<FeedTabs>().Single(t=>t.Name==name);
                tabs.GetVisualDescendants().OfType<Button>().ElementAt(index).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Layout();
            }
            SwitchSection("BroadcastSections",3);
            Check(window.CurrentPage=="Shows" && DockAligned() && dock.Selected==0 &&
                window.ActivePage!.GetVisualDescendants().OfType<FeedTabs>().Single(t=>t.Name=="BroadcastSections")
                .GetVisualDescendants().OfType<Button>().ElementAt(3).Classes.Contains("active"),
                "Switch from Live directly into show replays under the same navigation marker");
            SwitchSection("BroadcastSections",2);
            SwitchSection("BroadcastSections",0);
            Check(window.ActivePage==feed && at>0 && Math.Abs(scroll.Offset.Y-at)<2,"Reopening Live restores the existing feed and scroll position");
            window.ShowPage("Shows");
            Layout();
            Check(window.CurrentPage=="Shows" && DockAligned() && dock.Selected==0,"Reopening Shows restores the selected page and dock marker");
            window.ShowPage("Live");
            Layout();
            feed.ScrollTop();
            Layout();
            Check(scroll.Offset.Y<1,"Return to top");
            var search = Find<TextBox>();
            search.Text="成员2";
            search.Text="成员40";
            WaitUntil(()=>Cards().Length==1);
            Check(Cards().Length==1,"Debounced search keeps the latest result");
            var clearSearch = search.InnerRightContent as Button;
            Check(clearSearch is { IsEffectivelyVisible:true },"Populated search exposes an inline clear button");
            clearSearch?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            WaitUntil(()=>Cards().Length>=10);
            Check(Cards().Length>=10 && clearSearch is { IsVisible:false },"Clearing a filter restores the full feed");
            void Wide(string title)
            {
                var size = (width,height);
                width=2560; height=1440;
                Layout();
                if (title=="Resources") WaitUntil(() => root.GetVisualDescendants().OfType<Image>().Count(i => i.Name=="LocalThumbnail" && i.Source!=null)==4,3500);
                Save(title+"-wide");
                if (title=="Resources")
                {
                    var cards = window.ActivePage!.GetVisualDescendants().OfType<Button>().Where(b=>b.Name=="OpenResource").ToArray();
                    Check(cards.Length==4 && cards.All(c=>c.Bounds.Width is > 320 and < 370 && c.Bounds.Height is > 174 and <= 203) &&
                        cards.All(c=>c.GetVisualDescendants().OfType<Image>().Any(i=>i.Source!=null)),
                        "Four local thumbnails retain landscape proportions and bounded sizes in the wide gallery");
                }
                if (title=="People") ((MembersView)window.ActivePage!).CheckWideMembers(Check, Layout, Save);
                if (title=="Ranks")
                {
                    var controls=window.ActivePage!.GetVisualDescendants().OfType<Button>().ToArray();
                    var newcomers=controls.Single(b=>b.Content as string == Ui.L("新人榜"));
                    newcomers.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Save("Ranks-newcomers-wide");
                    controls.Single(b=>b.Content as string == Ui.L("总选排名")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                }
                if (title is "Ranks" or "Resources" or "People" or "Settings")
                {
                    width=980; height=570;
                    Layout();
                    if (title=="Resources") WaitUntil(() => root.GetVisualDescendants().OfType<Image>().Count(i => i.Name=="LocalThumbnail" && i.Source!=null)>=3,3500);
                    Save(title+"-minimum");
                    var body = (Control)window.ActivePage!.Content!;
                    Check(Left(body)==12 && Right(body)==width-12 && body.TranslatePoint(default,root)!.Value.Y==49,
                        title+" returns to 12px insets without clipping either edge when restored to 980x570");
                    if (title=="Resources")
                    {
                        var list = window.ActivePage!.GetVisualDescendants().OfType<ListBox>().Single(x=>x.Name=="ResourceFiles");
                        var viewport = list.GetVisualDescendants().OfType<ScrollViewer>().First();
                        Check(viewport.Offset.Y < 1 && viewport.Extent.Height > viewport.Viewport.Height,
                            "Returning from a wide single-row gallery keeps the first row fully visible");
                    }
                    width=2560; height=1440;
                    Layout();
                }
                var content = (Control)window.ActivePage!.Content!;
                Check(Math.Abs(content.Bounds.Center.X - window.ActivePage.Bounds.Width / 2) < 2 &&
                      content.Bounds.Width > 950 && content.Bounds.Right <= window.ActivePage.Bounds.Width + 1 &&
                      Math.Abs(dock.TranslatePoint(new Point(dock.Bounds.Width/2,0),root)!.Value.X - width / 2) < 2 &&
                      content.TranslatePoint(new Point(0,content.Bounds.Height),root)!.Value.Y <= dock.TranslatePoint(default,root)!.Value.Y,
                      title+" has centered 2560×1440 content above navigation");
                (width,height) = size;
                Layout();
            }
            feed.CheckLiveIdle(Check, Layout, name =>
            {
                Save(name);
                if (name == "Live-idle-bili") Wide(name);
                if (name == "Live-idle-maximized")
                    Check(Left(feed)==26 && feed.Bounds.Width==2508 && Math.Abs(Left(resourceButton)-Left(feed))<=6 &&
                        Math.Abs(Right(guest)-Right(feed))<=6, "2560×1392 uses 26px gutters for idle content, the folder, and the account");
            }, (w,h)=> {width=w; height=h;});
            width=980; height=570;
            feed.Mode(true,false);
            Save("replay-small");
            var picker = Find<CalendarDatePicker>();
            Check(picker.Bounds.Width>=128 && Cards().Length>=4,"On-demand replay filters at minimum window size");
            // Inspect and invoke the popup content without opening a native window.
            var popup = picker.GetVisualDescendants().OfType<Popup>().FirstOrDefault(p=>p.Name=="PART_Popup");
            var dates = popup?.Child?.GetLogicalDescendants().OfType<DateShortcuts>().SingleOrDefault();
            Check(dates is { Children.Count:3 } && dates.TemplatedParent==picker,"Replay date shortcuts belong to the active picker");
            if (dates != null)
            {
                foreach (var choice in dates.Children.OfType<Button>())
                {
                    choice.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    DateTime? expected = dates.Children.IndexOf(choice) switch
                    {
                        0 => DateTime.Today,
                        1 => DateTime.Today.AddDays(-1),
                        _ => null
                    };
                    Check(picker.SelectedDate==expected && (picker.Text ?? "")==(expected?.ToString("yyyy-MM-dd") ?? ""),
                        $"Replay date action {choice.Content} updates selection and text");
                }
            }
            var refresh = window.ActivePage!.GetVisualDescendants().OfType<Button>().First(x=>(ToolTip.GetTip(x) as string)?.Contains("F5")==true);
            var corner = refresh.TranslatePoint(new Point(refresh.Bounds.Width,0),root);
            Check(refresh.Bounds.Size.Width >= 34 && corner is { X: > 700 and <= 968 },"Refresh button remains inside minimum replay viewport");
            feed.CheckReplayPaging(Check, Layout, Save, (w,h) => { width=w; height=h; });
            feed.Mode(false,true);
            Save("bili-small");
            BiliView.CheckOffline(Find<BiliView>(), Check, Layout, Save);
            Wide("bili");
            Check(Find<BiliView>() != null,"Bilibili tab loads without account access");
            feed.Mode(false,false);
            width=1220; height=760;
            Layout();
            var badge = Find<AccountBadge>();
            const string avatar = "https://example.invalid/profile.png";
            string photoName = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("72|"+avatar)))+".thumb";
            Directory.CreateDirectory(Path.Combine(dir,"thumbs"));
            using (var icon = Avalonia.Platform.AssetLoader.Open(new Uri("avares://ADesktop48/Assets/icon.png")))
            using (var picture = Bitmap.DecodeToWidth(icon, 72))
                picture.Save(Path.Combine(dir,"thumbs",photoName), PngBitmapEncoderOptions.Default);
            badge.ShowIdentity("我的账号", avatar);
            WaitUntil(()=>badge.HasPhoto);
            Check(badge.HasPhoto && badge.Background != null, "Signed-in badge uses a cached photo and normal button theme");
            var deck = Find<PageDeck>();
            window.ShowPage("Live");
            Layout();
            ResourcesView.CheckFiles(window, resourceButton, Check, Layout, name =>
            {
                if (name=="Resources-scroll")
                {
                    var size=(width,height);
                    (width,height)=(1322,929);
                    Save(name);
                    (width,height)=size;
                    Layout();
                    return;
                }
                Save(name);
                if (name=="Resources") Wide(name);
            }, ready => WaitUntil(ready, 3500));
            foreach (var name in new[] { "Rooms","Messages","Shows","People","Ranks","Settings","Live" })
            {
                window.ShowPage(name);
                Layout();
                Save(name);
                if (name is not ("Rooms" or "Messages")) Wide(name);
                Check(DockAligned(),name+" marker centered under the selected button");
                if (window.ActivePage is RoomsView view) SessionChecks.CheckLayout(view,Check);
                if (window.ActivePage is RoomsView history) history.CheckHistory(Check,Layout);
                Check(window.CurrentPage==name && window.ActivePage is { Bounds.Width:>900, Bounds.Height:>400 },name+" layout");
                if (name=="Settings")
                {
                    var alertControls=window.ActivePage!.GetVisualDescendants().OfType<CheckBox>().ToArray();
                    Check(alertControls.Single(x=>x.Name=="FollowAlerts").IsChecked==false &&
                        alertControls.Single(x=>x.Name=="AlertSound").IsChecked==false &&
                        alertControls.Single(x=>x.Name=="ArchiveComments").IsChecked==false,
                        "Background alerts, sound and comment capture are independently opt-in");
                    var soundToggle=alertControls.Single(x=>x.Name=="AlertSound");
                    foreach (bool enabled in new[]{true,false})
                    {
                        soundToggle.IsChecked=enabled;
                        soundToggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Check(AppState.Settings.AlertSound==enabled && !AppState.Settings.FollowAlerts,
                            "Notification sound toggles independently of the alert service");
                    }
                    var stageSource=window.ActivePage!.GetVisualDescendants().OfType<ComboBox>().Single(x=>x.Name=="StageSource");
                    Check(stageSource.SelectedIndex==0,"Stage broadcasts default to Pocket 48");
                    stageSource.SelectedIndex=1;
                    Check(AppState.Settings.PreferBiliStage,"Bilibili stage preference takes effect immediately");
                    stageSource.SelectedIndex=0;
                    var preferences = window.ActivePage!.GetVisualDescendants().OfType<ScrollViewer>().Single(c=>c.Name=="PreferencesScroll");
                    var jumps=window.ActivePage!.GetVisualDescendants().OfType<Button>()
                        .Where(b=>b.Name?.StartsWith("SettingsJump")==true).OrderBy(b=>b.Name).ToArray();
                    jumps[3].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    Check(jumps.Length==5 && jumps[3].Classes.Contains("active") && preferences.Offset.Y>0 &&
                        alertControls.Single(x=>x.Name=="AlertSound").TranslatePoint(default,preferences) is { Y:>0 } location &&
                        location.Y<preferences.Bounds.Height,"Settings navigation jumps directly to the alerts section");
                    Save("Settings-alerts");
                    preferences.ScrollToEnd();
                    Save("Settings-ffmpeg");
                    Check(jumps[^1].Classes.Contains("active"),"Scrolling to the bottom highlights files in the settings rail");
                    var bundled = preferences.GetVisualDescendants().OfType<TextBlock>().Single(c=>c.Name=="BundledFfmpeg");
                    var point = bundled.TranslatePoint(default,preferences);
                    Check(bundled.Text?.Contains("FFprobe 9.1")==true && point is { Y:>=0 } pos &&
                        pos.Y + bundled.Bounds.Height <= preferences.Bounds.Height + 1,
                        "Settings displays the installed FFmpeg and FFprobe versions without a download prompt");
                    preferences.ScrollToHome();
                    Layout();
                    var home = window.ActivePage!.GetVisualDescendants().OfType<ComboBox>().Single(c=>c.Name=="StartupPage");
                    Check(home.ItemCount==6 && !window.ActivePage!.GetVisualDescendants().Any(c=>c.Name=="SimpleMode"),
                        "One layout offers only current startup pages");
                    var liveComments = window.ActivePage!.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="ShowLiveComments");
                    var replayComments = window.ActivePage!.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="ShowReplayComments");
                    Check(liveComments.IsChecked == true && replayComments.IsChecked == true, "Both overlay preferences start enabled in Settings");
                    liveComments.IsChecked = false;
                    Check(PlayerSettings.Read() is { LiveComments:false, ReplayComments:true }, "Settings persists live comment visibility independently");
                    PlayerSettings.SetComments(false, false);
                    Check(replayComments.IsChecked == false, "Settings reflects a player overlay toggle");
                    liveComments.IsChecked = replayComments.IsChecked = true;
                    var permission = window.ActivePage!.GetVisualDescendants().OfType<CheckBox>().Single(c=>c.Name=="AllowGiftSending");
                    Check(permission.IsChecked==false,"Gift sending defaults to off in Settings");
                    permission.IsChecked=true;
                    Check(PlayerSettings.Read().AllowGiftSending,"Settings persists the opt-in without restart");
                    permission.IsChecked=false;
                    Check(!PlayerSettings.Read().AllowGiftSending,"Settings persists the block without restart");
                    ((SettingsView)window.ActivePage!).CheckAbout(Check, Layout, Save);
                }
                if (name=="People")
                {
                    var list = Find<ListBox>();
                    int initial = Entrance.Count(list);
                    log.WriteLine($"Realized entrances (members) {initial}");
                    Check(initial is > 1 and <= 24 && list.ItemCount >= 4 && Entrance.DelayMs(1,true) > 0 &&
                        Entrance.DelayMs(23,true) <= 216,"Member cards enter in a bounded sequence without delaying list data");
                    var scroller = list.GetVisualDescendants().OfType<ScrollViewer>().First();
                    scroller.ScrollToEnd();
                    Layout();
                    Check(scroller.Offset.Y>0 && Entrance.Count(list)==initial, "Scrolling shows more members without rearming entrance");
                    scroller.ScrollToHome();
                    Layout();
                    ((MembersView)window.ActivePage!).CheckMembers(Check, Layout, Save);
                }
                if (name is "Ranks" or "People")
                    SheetChecks.Run(window.ActivePage!, Check, Layout, Save);
                if (name == "Ranks")
                {
                    var archive = window.ActivePage;
                    SwitchSection("MemberSections",0);
                    Check(window.CurrentPage=="People" && DockAligned() && dock.Selected==3,"Directory and elections share the Members marker");
                    SwitchSection("MemberSections",1);
                    Check(window.ActivePage==archive && DockAligned(),"Returning to elections keeps the same archive instance");
                }
                if (name=="Messages")
                    ((RoomsView)window.ActivePage!).CheckQuestions(Check, Layout, Save);
                if (name=="Rooms")
                {
                    var rooms = Find<RoomsView>();
                    rooms.CheckGiftEchoes(Check, Layout, Save);
                    rooms.CheckRoomIcons(Check, Layout);
                    rooms.CheckComposer(Check, Layout, Save);
                    rooms.CheckPhotoViewer(Check, Layout, Save, done => WaitUntil(done,3500));
                    var header = rooms.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "PinHead");
                    var peers = rooms.GetVisualDescendants().OfType<ListBox>().Single(b => b.Name == "People");
                    var selected = (peers.SelectedItem as RoomEntry)?.Peer.Id;
                    log.WriteLine($"Realized entrances (rooms) {Entrance.Count(peers)}");
                    Check(Entrance.Count(peers) is >1 and <=24 && Entrance.DelayMs(1,false) > Entrance.DelayMs(1,true),
                        "Room list enters row by row on its first visible layout");
                    header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    Check(peers.SelectedItem is RoomEntry { Pinned:false } unpinned && unpinned.Peer.Id==selected &&
                        peers.Items[0] is RoomEntry { Pinned:true }, "Unpinning preserves the active room and other pins");
                    header.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    Check(peers.Items[0] is RoomEntry { Pinned:true } current && current.Peer.Id==selected &&
                        peers.Items[1] is RoomEntry { Pinned:true }, "Repinning a room moves it to the front");
                    var details = rooms.FindControl<Border>("Details")!;
                    var show = rooms.FindControl<Button>("ToggleInfo")!;
                    Check(details.IsVisible && AppState.Settings.ShowRoomDetails, "Room details initially expanded");
                    width=1396; height=805;
                    Save("RoomDetails");
                    Check(details.IsVisible && details.Bounds.Width > 180 && rooms.FindControl<TextBlock>("ServerTitle")!.Text?.Length > 0,
                        "Room details, profile and album can expand");
                    width=2560; height=1080;
                    Save("RoomDetails-wide");
                    SessionChecks.CheckLayout(rooms,Check);
                    width=980; height=570;
                    Save("RoomDetails-small");
                    SessionChecks.CheckLayout(rooms,Check);
                    show.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var stored = System.Text.Json.JsonSerializer.Deserialize(
                        File.ReadAllBytes(Path.Combine(AppState.DataFolder, "settings.json")), PreferenceJson.Default.Preferences);
                    Check(!details.IsVisible && stored is { ShowRoomDetails:false } &&
                        new RoomsView().FindControl<Border>("Details") is { IsVisible:false },
                        "Closing room details persists on disk and applies to new views");
                    var draft = rooms.FindControl<TextBox>("Draft")!;
                    var stream = rooms.FindControl<ListBox>("Feed")!;
                    var beforeCount = stream.ItemCount;
                    draft.Text = "Hello, 测试";
                    rooms.FindControl<Button>("SendButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Layout();
                    Check(stream.ItemCount == beforeCount+1 && string.IsNullOrEmpty(draft.Text),
                        "Synthetic composer dispatch adds one row and clears the draft");
                    width=980; height=570;
                    Save("Rooms-small");
                    void PressEnter(KeyModifiers modifiers) => draft.RaiseEvent(new KeyEventArgs
                        { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter, KeyModifiers = modifiers });
                    draft.Text = "First line";
                    draft.CaretIndex = draft.Text.Length;
                    PressEnter(KeyModifiers.Shift);
                    Check(stream.ItemCount == beforeCount+1 && draft.Text?.Contains('\n') == true,
                        "Shift+Enter inserts a newline without sending");
                    PressEnter(KeyModifiers.None);
                    Check(stream.ItemCount == beforeCount+2 && string.IsNullOrEmpty(draft.Text),
                        "Enter submits the room draft exactly once");
                    draft.Text = "Last line";
                    PressEnter(KeyModifiers.Control);
                    Check(stream.ItemCount == beforeCount+3 && string.IsNullOrEmpty(draft.Text),
                        "Ctrl+Enter still submits the room draft exactly once");
                    var box=Find<RoomsView>().GetVisualDescendants().OfType<TextBox>().First(b=>b.Classes.Contains("search"));
                    Check(box.Bounds.Width>210 && box.TranslatePoint(new Point(box.Bounds.Width,0),root) is { X: > 230 and < 400 },
                        "Narrow rooms view keeps its search field within the sidebar");
                    SessionChecks.Run(rooms, Check, Layout, () => window.ShowPage("Live"), () => window.ShowPage("Rooms"));
                    width=1220; height=760;
                }
            }
            badge.ShowIdentity("苏小满", "");
            Check(badge.HasFallback && !badge.HasPhoto,"Missing avatar immediately falls back to first character");
            badge.ShowIdentity("", "");
            Check(!badge.HasPhoto && !badge.HasFallback,"Sign-out cannot display a previous account image");
            var lap = Stopwatch.StartNew();
            for (int i=0; i<40; i++) { window.ShowPage(i%2==0?"Shows":"Live"); Layout(); }
            Check(window.ActivePage==feed && Cards().Length>=10 && root.GetVisualDescendants().OfType<FeedView>().Count(v => v.Active && v.IsEffectivelyVisible)==1,"40 consecutive transitions retain one active feed");
            log.WriteLine($"40 route changes incl. layout (offscreen, no frame timing) {lap.ElapsedMilliseconds} ms");
            window.ShowPage("Rooms");
            Layout();
            var returning = Find<RoomsView>();
            var people = returning.FindControl<ListBox>("People")!;
            var messages = returning.FindControl<ListBox>("Feed")!;
            var snapshot = people.SelectedItem;
            var tail = messages.Items[^1];
            var peopleScroll = people.GetVisualDescendants().OfType<ScrollViewer>().First();
            var lastTop = peopleScroll.Offset.Y;
            var metrics = new List<double>();
            bool preserved = true;
            using (var target = new RenderTargetBitmap(new PixelSize(width,height)))
            {
                target.Render(root);
                for (int i=0; i<42; ++i)
                {
                    var tick = Stopwatch.GetTimestamp();
                    window.ShowPage(i%2==0 ? "Live" : "Rooms");
                    Layout();
                    target.Render(root);
                    if (i>=2) metrics.Add(Stopwatch.GetElapsedTime(tick).TotalMilliseconds);
                    preserved &= deck.Children.Count == 2 && deck.Children.Count(x=>x.IsHitTestVisible && x.IsVisible)==1;
                    if (i%2==1)
                        preserved &= deck.Current==returning && snapshot==people.SelectedItem && messages.ItemCount>0 &&
                            ReferenceEquals(tail,messages.Items[^1]) && people.GetRealizedContainers().Any() &&
                            messages.GetRealizedContainers().Any() && Math.Abs(peopleScroll.Offset.Y-lastTop)<1;
                }
            }
            Check(preserved, "40 Live / Rooms transitions draw populated rows on return and preserve the same room and viewport");
            File.WriteAllLines(Path.Combine(output,"room-navigation.csv"), new[] { "page,layout_and_draw_ms" }
                .Concat(metrics.Select((v,i)=>(i%2==0 ? "Live," : "Rooms,")+v.ToString("F3",System.Globalization.CultureInfo.InvariantCulture))));
            metrics.Sort();
            log.WriteLine($"Live / Rooms incl. offscreen draw median {(metrics[19]+metrics[20])/2:F2} ms, p95 {metrics[37]:F2} ms");
            for (int i=0; i<6; ++i)
            {
                deck.Display(i%2==0 ? feed : returning, i%2==0 ? -1 : 1,true,true);
                Layout();
                preserved &= deck.Children.Count==2 && deck.Children.Count(x=>x.IsHitTestVisible)==1;
            }
            WaitUntil(()=>deck.Children.Count(x=>x.IsVisible)==1);
            Check(preserved && deck.Children.Count(x=>x.IsVisible)==1 && !feed.Active && returning.IsHitTestVisible,
                "Reversing animations keeps one interactive page and settles without active hidden feed");
            var exit = root.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="ExitFullScreen");
            var prior = window.WindowState;
            window.ToggleFullScreen();
            width=1920; height=1080;
            Save("Rooms-full");
            SessionChecks.CheckLayout(returning,Check);
            Check(exit.IsEffectivelyVisible && window.WindowState==WindowState.FullScreen &&
                returning==window.ActivePage && people.SelectedItem == snapshot && ReferenceEquals(tail,messages.Items[^1]),
                "Full screen hides window controls and preserves the current conversation");
            width=2560; height=1440;
            returning.PreviewActions(true);
            Save("Rooms-wide");
            returning.PreviewActions(false);
            SessionChecks.CheckLayout(returning,Check);
            var roomColumns = (Control)returning.Content!;
            Check(roomColumns.Bounds.Width == 2240 && Math.Abs(roomColumns.Bounds.Center.X - returning.Bounds.Width/2) < 1,
                "Wide room panes share one centered, bounded surface");
            width=1920; height=1080;
            window.ShowPage("Shows");
            Layout();
            var theater = (FeedView)window.ActivePage!;
            var showList = Find<ListBox>();
            var viewer = showList.GetVisualDescendants().OfType<ScrollViewer>().First();
            foreach (bool replay in new[] {false,true})
            {
                theater.Mode(replay,false);
                theater.ScrollTop();
                Layout();
                string title = replay ? "Shows-replay" : "Shows";
                bool valid = true;
                foreach (int size in new[] {980,1106,1220,1440,1600,1920,2560,1920,1366,980,1920})
                {
                    width=size;
                    height= size==2560 ? 1440 : size>1500 ? 1080 : size>980 ? 760 : 570;
                    Layout();
                    if (size==2560 && replay) Save("Shows-replay-wide");
                    var displayed = Cards().Where(c=>c.IsEffectivelyVisible && c.Bounds.Width>0).ToArray();
                    int n = FeedView.Columns(showList.Bounds.Width,true);
                    bool fit = displayed.Length >= n && displayed.Select(x=>x.EntryId).Distinct().Count()==displayed.Length &&
                        displayed.All(c=>c.Bounds.Width is >= 242 and <= 396 &&
                            Math.Abs(c.Bounds.Height-FeedCard.ShowDetails-c.Bounds.Width*9/16)<=1.6 &&
                            c.TranslatePoint(default,showList) is { } pt && pt.X>=-1 && pt.X+c.Bounds.Width<=showList.Bounds.Width+1 &&
                            c.GetVisualChildren().OfType<Button>().Count()==(replay?2:1));
                    valid &= fit;
                    if (!fit) log.WriteLine($"{title} size={size}, grid={showList.Bounds.Width} n={n}, realized={displayed.Length} " +
                        string.Join("  ",displayed.Select(c=>$"{c.EntryId} @ {c.TranslatePoint(default,showList)} {c.Bounds}")));
                }
                Check(valid,title+" poster ratio, unique visible cards and actions across repeated resize, maximize and restore");
                Save(title+"-full");
                if (replay) PreviewCards(theater,"Shows");
                viewer.ScrollToEnd();
                Layout();
                Check(Cards().Any(c=>c.EntryId=="show-39") && viewer.Offset.Y>0,title+" last card stays reachable after resize");
                theater.ScrollTop();
                width=1220; height=760;
                Layout();
                viewer.Offset = new Vector(0, 605);
                Layout();
                var anchor = Cards().Where(c=>c.TranslatePoint(default,showList) is { } p && p.Y>=0)
                    .OrderBy(c=>c.TranslatePoint(default,showList)!.Value.Y).First().EntryId;
                width=1920; height=1080;
                Layout();
                Check(Cards().Any(c=>c.EntryId==anchor && c.TranslatePoint(default,showList) is { } p &&
                    p.Y+c.Bounds.Height>0 && p.Y<showList.Bounds.Height),title+" keeps the previous reading position visible after widening");
                theater.ScrollTop();
            }
            theater.Mode(false,false);
            theater.CheckShowPaging(Check, Layout);
            foreach (var page in new[] { "Messages", "Ranks", "Settings", "Live", "People" })
            {
                width=page is "Messages" or "Ranks" ? 2560 : 1920;
                height=1080;
                window.ShowPage(page);
                Save(page+"-full");
                if (page=="Messages")
                {
                    height=1440;
                    var inbox = (RoomsView)window.ActivePage!;
                    inbox.PreviewActions(true);
                    Save("Messages-wide");
                    inbox.PreviewActions(false);
                    Check(((Control)window.ActivePage!.Content!).Bounds.Width == 2240, "At 2560×1440, Inbox uses the same width as Rooms");
                }
                if (page == "Ranks") SheetChecks.Fullscreen(window, Check, Layout);
                if (window.ActivePage is RoomsView view) SessionChecks.CheckLayout(view,Check);
                var inner = (Control)window.ActivePage!.Content!;
                Check(inner.Bounds.Width > 950 && inner.Bounds.Right<=width &&
                    Math.Abs(inner.Bounds.Center.X-window.ActivePage!.Bounds.Width/2)<2,
                    page+" centered full screen page content");
            }
            width=2560;
            Layout();
            Check(((Control)window.ActivePage!.Content!).Bounds.Width == 2508, "Ultrawide members use the same 1% inset as live and shows");
            width=980; height=570;
            badge.ShowIdentity("特别长的测试昵称用于验证界面",avatar);
            Save("People-small-full");
            var lastDock = root.GetVisualDescendants().OfType<Button>().Last(b=>b.Classes.Contains("dock"));
            Check(exit.TranslatePoint(default,root)!.Value.X > lastDock.TranslatePoint(new Point(lastDock.Bounds.Width,0),root)!.Value.X &&
                badge.TranslatePoint(new Point(badge.Bounds.Width,0),root)!.Value.X<width,"Narrow fullscreen exit, account and navigation stay separate");
            exit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Check(window.WindowState==prior && !exit.IsVisible && window.CurrentPage=="People","Return from fullscreen restores prior window state and route");
            window.WindowState=WindowState.Maximized;
            window.ToggleFullScreen();
            window.ToggleFullScreen();
            Check(window.WindowState==WindowState.Maximized,"Exit fullscreen returns a maximized window to maximized");
            window.WindowState=prior;
            badge.ShowIdentity("","");
            width=1220; height=760;
            Layout();
            var previousPage = window.ActivePage;
            badge.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Save("Login");
            var login = Find<SignInWindow>();
            Check(window.ActivePage == previousPage && DockAligned() && badge.Classes.Contains("current") &&
                login.FindControl<Grid>("LoginColumns")!.IsVisible && login.GetVisualAncestors().Contains(root),
                "Account badge opens a sign-in card without navigating or changing selection");
            var secret = login.FindControl<TextBox>("Secret")!;
            secret.Text = "isolated fixture";
            login.FindControl<Button>("AccountClose")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Check(window.ActivePage == previousPage && string.IsNullOrEmpty(secret.Text) && DockAligned() &&
                !badge.Classes.Contains("current"), "Leaving sign-in clears fields and restores the prior page");
            badge.ShowIdentity("夏日来信",avatar);
            window.OpenAccount(true);
            Save("Account");
            var profile = Find<SignInWindow>();
            bool Anchored()
            {
                var panel = root.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="AccountFlyout");
                var card = panel.TranslatePoint(new Point(panel.Bounds.Width,panel.Bounds.Height),root)!.Value;
                var button = badge.TranslatePoint(new Point(badge.Bounds.Width,0),root)!.Value;
                return Math.Abs(card.X-button.X) < 9 && card.Y <= button.Y && button.Y-card.Y <= 40 &&
                    panel.Bounds.Height > 380 && panel.Bounds.Width == 360 && card.Y - panel.Bounds.Height >= 0;
            }
            window.DismissOutside(profile);
            Check(profile.IsAttachedToVisualTree() && Anchored(), "Inside clicks keep the profile anchored above the enlarged account button");
            Check(profile.FindControl<ContentControl>("AccountHost")!.IsVisible && !profile.FindControl<Grid>("LoginColumns")!.IsVisible,
                "Profile replaces login fields within the main window");
            var center = Find<AccountCenter>();
            var wallet = center.GetVisualDescendants().OfType<Border>().Single(c => c.Name == "AccountWallet");
            var accountPanel = root.GetVisualDescendants().OfType<Border>().Single(b=>b.Name=="AccountFlyout");
            var origin = accountPanel.Bounds;
            var balanceTop = wallet.TranslatePoint(default,root);
            var checkinTop = center.CheckIn.TranslatePoint(default,root);
            bool Stable() => accountPanel.Bounds == origin && wallet.TranslatePoint(default,root) == balanceTop &&
                center.CheckIn.TranslatePoint(default,root) == checkinTop;
            center.SetRefreshing(true);
            center.SetBalance(null);
            center.SetProfile(JsonElement.Parse("""{"userId":10000048,"nickName":"夏日来信"}"""));
            center.Notify(Ui.L("正在获取账号资料…"));
            Save("Account-loading");
            Check(Stable(), "Profile loading, missing stats, linked accounts and pending balance do not move the popup or check-in row");
            center.Notify(Ui.L("正在签到…"));
            Layout();
            bool pendingCheckIn = Stable();
            center.SetCheckedIn();
            center.Notify(Appearance.English ? "Check-in complete. Balance refreshed." : "签到成功，余额已更新。");
            center.SetRefreshing(false);
            center.SetBalance(28m);
            Save("Account-checkin");
            Check(pendingCheckIn && Stable() && !center.CheckIn.IsEnabled,"Signing in for the day updates status in place without moving any account actions");
            width=980; height=570;
            Save("Account-small");
            Check(Anchored(), "Profile fits the smallest window without moving the dock");
            width=2560; height=1440;
            Save("Account-wide");
            Check(Anchored(), "Profile stays aligned after wide-window resize");
            window.DismissOutside(dock);
            Layout();
            Check(window.ActivePage == previousPage && !profile.IsAttachedToVisualTree() &&
                !badge.Classes.Contains("current") && DockAligned(), "Outside click releases profile without leaving the active view");
            window.OpenAccount(true);
            Layout();
            profile = Find<SignInWindow>();
            profile.GetVisualDescendants().OfType<Button>().Single(b=>b.Name=="AccountRooms")
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Layout();
            Check(window.CurrentPage=="Rooms" && !profile.IsAttachedToVisualTree(),
                "Profile shortcut opens Rooms and releases the account page");
            window.ShowPage("People");
            width=1220; height=760;
            Layout();
            Check(window.ActivePage==previousPage && DockAligned(), "Returning to People restores the cached page and selection");
            dock.EnableMotion();
            dock.Select(1);
            dock.PreviewHover(4);
            WaitUntil(() => dock.MarkerPosition is > 1.01 and < 4.25, 500);
            Check(dock.MarkerPosition is > 1.01 and < 4.25,
                $"Selection glides through intermediate positions ({dock.MarkerPosition:F2})");
            dock.Select(4);
            dock.PreviewHover(-1);
            dock.Select(3);
            WaitUntil(DockAligned);
            Check(DockAligned() && dock.Selected==3,"An interrupted dock transition settles at the last target");
            var thumbs = Path.Combine(dir,"thumbs");
            Directory.CreateDirectory(thumbs);
            const string url = "https://example.invalid/fixture.png";
            var file = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("96|"+url)))+".thumb";
            qr.Save(Path.Combine(thumbs,file),PngBitmapEncoderOptions.Default);
            var a = Images.Create(url,96);
            var b = Images.Create(url,96);
            var panel = new StackPanel { Children = { a,b } };
            surface.Content = panel;
            WaitUntil(()=>a.Source!=null && b.Source!=null);
            Check(a.Source!=null && a.Source==b.Source,"Concurrent thumbnail requests share one decoded bitmap");
            var purge = Images.TrimAsync(true);
            WaitUntil(()=>purge.IsCompleted);
            Check(a.Source is Bitmap bm && bm.PixelSize.Width==96 && purge.IsCompletedSuccessfully,"Clear cache keeps displayed bitmap valid");
            panel.Children.Remove(a);
            Check(a.Source==null && b.Source!=null,"Detaching one reader does not clear its peer");
            Images.SetUrl(b,"",96);
            Check(b.Source==null,"Recycling a thumbnail drops the old source");
            Images.CheckReuse(panel, Check, ready => WaitUntil(ready, 3500));
            void Snapshot(Control control,int w,int h,string name)
            {
                surface.Content = root = control;
                width=w; height=h;
                Save(name);
            }
            PurchaseWindow.CheckPicker(Check, Snapshot);
            PurchaseWindow.CheckQuestionDraft(Check, Snapshot);
            VoiceChecks.CheckBars(Check, Snapshot);
            if (popup?.Child is Border calendarPanel)
            {
                // Attach the actual popup template to the isolated render root.
                popup.Child = null;
                var calendar = calendarPanel.GetLogicalDescendants().OfType<Calendar>().Single();
                calendar.DisplayDate = DateTime.Today.AddMonths(-1);
                calendar.SelectedDate = calendar.DisplayDate;
                Snapshot(new Border { Background = Skin.Canvas, Padding = new Thickness(16),
                    Child = calendarPanel, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center }, 356, 448, "Calendar");
                var background = calendar.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "BackgroundLayer");
                Check(background.Background is Avalonia.Media.ISolidColorBrush { Color.A:0 } && calendar.Bounds.Width >= 290,
                    "Calendar uses a transparent month layer and retains all seven date columns");
            }
            surface.Content = null;
            log.WriteLine($"{total-failed}/{total} passed");
            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex) { log.WriteLine(ex); return 2; }
    }
}
