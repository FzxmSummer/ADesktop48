using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace Desktop48;

internal sealed partial class ResourcesView
{
    internal static void CheckFiles(MainWindow window, Button entry, Action<bool,string> check, Action layout,
        Action<string> save, Action<Func<bool>> wait)
    {
        if (!StartupProbe.Active) throw new InvalidOperationException();
        var root = Directory.CreateDirectory(Path.Combine(AppState.DataFolder,"saved")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(root,"林晚晴")).FullName;
        string other = Path.Combine(AppState.DataFolder,"落日余晖.png");
        string room = Path.Combine(root,"Desktop48_SNH48-许知夏_1778013480000_001.png");
        AppState.Settings.Downloads = root;
        // Generate local, non-personal fixtures. Neither media placeholder is opened by a decoder.
        int i = 0;
        foreach (var path in new[] {room,other,Path.Combine(sub,"剧场的傍晚.png"),Path.Combine(sub,"沿海公路.png")})
        {
            using var scene = new RenderTargetBitmap(new PixelSize(420,260));
            using (var canvas = scene.CreateDrawingContext())
            {
                var colors = new[] { "#79ADF1","#987BEB","#FE977F","#66BFB4" };
                var backdrop = new LinearGradientBrush { StartPoint = RelativePoint.TopLeft, EndPoint = RelativePoint.BottomRight,
                    GradientStops = [new(Color.Parse(colors[i]),0), new(Color.Parse("#FFCFA0"),1)] };
                canvas.FillRectangle(backdrop,new Rect(0,0,420,260));
                canvas.DrawEllipse(Brush.Parse("#FFFFE8"),null,new Point(320-i*43,91),34,34);
                canvas.DrawEllipse(Brush.Parse("#8D424079"),null,new Point(i*60,295),315,160);
                canvas.DrawEllipse(Brush.Parse("#B239365F"),null,new Point(366,344-i*10),300,158);
            }
            scene.Save(path,PngBitmapEncoderOptions.Default);
            i++;
        }
        File.WriteAllBytes(Path.Combine(root,"20261226_121202_021_SNH48-林晚晴 · 剧场回放.mp4"), [1]);
        File.WriteAllBytes(Path.Combine(root,"20261226_121203_101_许知夏 · 留言.amr"), [1]);
        File.WriteAllBytes(Path.Combine(root,"未分类视频.mkv"), [1]);
        File.WriteAllBytes(Path.Combine(root,"尚未完成.part"), [1]);
        File.WriteAllBytes(Path.Combine(root,"空文件.png"), []);
        check(DownloadIndex.Register(other,"许知夏") && !DownloadIndex.Register("https://example.invalid/cover.jpg"),
            "An individually saved photo outside the download folder is indexed without accepting a URL");
        var snapshot = DownloadIndex.Read([root,sub],default);
        check(snapshot.Length == 7 && snapshot.Count(f=>f.Kind==FileKind.Photo)==4 && snapshot.Count(f=>f.Member=="林晚晴")==3 &&
              snapshot.Count(f=>f.Member=="许知夏")==3 && snapshot.Count(f=>f.Member=="")==1,
              "Download index groups existing photos, recordings and voice by member, deduplicating nested folders and ignoring partial files");
        check(DownloadIndex.Register(other,"夏日来信") && DownloadIndex.Read([root],default).Single(x=>x.FileName==other).Member=="夏日来信"
              && File.Exists(other),"The most recent member override survives a reload without renaming the file");
        void Click(Button b) { b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); layout(); }
        var previous = window.ActivePage;
        Click(entry);
        var library = (ResourcesView)window.ActivePage!;
        IEnumerable<TControl> Children<TControl>() where TControl:Control => library.GetVisualDescendants().OfType<TControl>();
        Button Find(string name) => Children<Button>().First(b=>b.Name==name);
        wait(()=>library.initialized && Children<Image>().Count(x=>x.Name=="LocalThumbnail" && x.Source!=null)==4);
        check(entry.Classes.Contains("current") && library.members.ItemCount==4 && library.shown.Length==4 &&
            Children<Image>().Count(x=>x.Name=="LocalThumbnail" && x.Source!=null)==4,"The bottom-left button opens photos with visible locally decoded thumbnails");
        save("Resources");
        library.members.SelectedIndex = 1;
        layout();
        check(library.shown.Length==2 && library.shown.All(f=>f.Member=="林晚晴"),"Picking a member filters only the current media type");
        Click(Find("OpenResource"));
        wait(()=>Children<Image>().Any(x=>x.Name=="LocalPicture" && x.Source!=null));
        save("Resources-preview");
        check(library.preview!=null && Children<Image>().Any(x=>x.Name=="LocalPicture" && x.Source!=null),
            "A downloaded image opens inside Resources using the local decoder");
        Click(Find("LocalNext"));
        wait(()=>Children<Image>().Any(x=>x.Name=="LocalPicture" && x.Source!=null));
        Click(Find("LocalClose"));
        wait(()=>library.scan==null && Children<Image>().Count(x=>x.Name=="LocalThumbnail" && x.Source!=null)==2);
        check(library.preview==null && library.shown.Length==2 && Children<Image>().Count(x=>x.Name=="LocalThumbnail" && x.Source!=null)==2,
            "Closing the image preview restores thumbnails and member selection");
        Button Tab(int index)=>Find("ResourceType"+index);
        Click(Tab(1));
        save("Resources-video");
        check(library.ListMode && library.columns==1 && library.types[1].Count.Text=="2","Videos open as a list with a category count");
        Click(Find("ResourceLayout"));
        check(!library.ListMode && library.columns>1,"Video grid is accessible from the list");
        library.sorting.SelectedIndex=2;
        layout();
        check(library.shown.SequenceEqual(library.shown.OrderBy(f=>f.Title,StringComparer.CurrentCultureIgnoreCase)),"Sorting by title updates the view");
        library.sorting.SelectedIndex=0;
        check(library.kind==FileKind.Video && library.shown.Length==2 && library.members.ItemCount==3,
            "Videos include the unsorted group and have independent member selection");
        Click(Tab(2));
        check(library.shown is [{Kind:FileKind.Audio,Member:"许知夏"}],"Audio includes saved AMR voice files");
        Click(Tab(0));
        check(library.shown.Length==2 && library.members.SelectedIndex==1,"Returning to photos restores the previously selected member");
        check(library.types.Count == 3,
            "Only local pictures, videos and audio remain in resources");
        Click(entry);
        check(window.ActivePage==previous && !entry.Classes.Contains("current"),
            "Clicking the resource folder again returns to the page from which it was opened");
        window.ShowPage("Shows");
        layout();
        var shows = window.ActivePage;
        Click(entry);
        check(window.ActivePage==library && library.shown.Length==2 && library.members.SelectedIndex==1,
            "Reopening resources preserves the last member filter");
        wait(()=>library.scan==null && Children<Image>().Count(x=>x.Name=="LocalThumbnail" && x.Source!=null)==2);
        var fakeBin = Directory.CreateDirectory(Path.Combine(AppState.DataFolder,"fixture-bin")).FullName;
        int attempts = 0;
        library.simulatedRecycle = _ => { Interlocked.Increment(ref attempts); return false; };
        Button Confirm(string command = "ResourceDelete")
        {
            Click(Find(command));
            var button = Find("ResourceDeleteConfirm");
            wait(()=>button.IsEnabled || Children<TextBlock>().Any(x=>x.Name=="ResourceDeleteMessage" && x.Foreground==Skin.Risk));
            return button;
        }
        var cancelled = Confirm();
        string selected = Children<TextBlock>().Single(x=>x.Name=="ResourceDeletePath").Text!;
        var original = library.shown.Single(f=>f.FileName==selected);
        check(cancelled.IsEnabled && selected.StartsWith(sub, StringComparison.OrdinalIgnoreCase) &&
              Find("ResourceDeleteCancel").IsEnabled && Find("ResourceOpenFolder").IsEnabled &&
              !cancelled.IsFocused,"A single-file confirmation displays the full local path and offers cancellation and a safe folder action");
        save("Resources-delete");
        Click(Find("ResourceDeleteCancel"));
        Click(cancelled);
        check(!library.sheet.IsOpen && attempts==0 && File.Exists(selected),
            "Cancelling and even invoking the detached confirmation cannot touch the file");
        var sink = new RecycleSink(_=>true);
        check(sink.PreDeleteItem(0,0)<0 && sink.PreDeleteItem(0x80,0)<0 && !sink.Recycled,
            "The Shell callback refuses non-recycle requests and retries");
        check(WindowsRecycleBin.CheckBindings(selected) && File.Exists(selected),
            "Native Shell path and progress-sink bindings work on an empty operation without submitting any file action");
        check(ResourceRecycle.Inspect(original with { FileName=selected+":extra.png" })==null &&
              ResourceRecycle.Inspect(original with { FileName=@"\\host\share\remote.png" })==null &&
              ResourceRecycle.Inspect(original with { FileName=Path.Combine(sub,"..","林晚晴",Path.GetFileName(selected)) })==null,
            "Alternate streams, UNC and noncanonical paths cannot reach a recycle operation");
        string link = Path.Combine(AppState.DataFolder,"fixture-junction");
        try { Directory.CreateSymbolicLink(link, sub); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        if (Directory.Exists(link))
        {
            var linked = original with { FileName=Path.Combine(link,Path.GetFileName(selected)) };
            check(ResourceRecycle.Inspect(linked)==null && DownloadIndex.Read([link],default).All(f=>f.FileName==other),
                "A linked ancestor prevents both folder traversal and single-file recycling");
        }
        if (cancelled.IsEnabled)
        {
            Click(Find("ResourceDetails"));
            var changed = Confirm("ResourceDeleteDetails");
            string replace = Children<TextBlock>().Single(x=>x.Name=="ResourceDeletePath").Text!;
            string prior = Path.Combine(fakeBin,"prior.png");
            var date = File.GetLastWriteTimeUtc(replace);
            File.Move(replace,prior);
            File.Copy(prior,replace);
            File.SetLastWriteTimeUtc(replace,date);
            Click(changed);
            wait(()=>!library.recycling && library.scan==null);
            check(attempts==0 && File.Exists(replace) && File.Exists(prior) &&
                  Children<TextBlock>().Any(x=>x.Name=="ResourceDeleteMessage" && x.Foreground==Skin.Risk),
                "Replacing an item with an identically sized and timestamped copy after confirmation does not recycle the replacement");
            Click(Find("ResourceDeleteCancel"));
            var failed = Confirm();
            Click(failed);
            wait(()=>!library.recycling && library.scan==null);
            check(attempts==1 && library.shown.Length==2 && library.shown.All(f=>File.Exists(f.FileName)) &&
                  library.sheet.IsOpen && !failed.IsEnabled,
                "An unavailable recycle bin leaves the item in place with no permanent deletion fallback");
            Click(Find("ResourceDeleteCancel"));

            library.simulatedRecycle = path =>
            {
                Interlocked.Increment(ref attempts);
                if (!DownloadIndex.Local(path)) return false;
                File.Move(path,Path.Combine(fakeBin,Path.GetFileName(path)));
                return true;
            };
            var recycle = Confirm();
            string recycled = Children<TextBlock>().Single(x=>x.Name=="ResourceDeletePath").Text!;
            Click(recycle);
            Click(recycle);
            wait(()=>!library.recycling && library.scan==null && Children<Image>().Count(x=>x.Name=="LocalThumbnail" && x.Source!=null)==1);
            check(attempts==2 && !library.sheet.IsOpen && !File.Exists(recycled) &&
                  File.Exists(Path.Combine(fakeBin,Path.GetFileName(recycled))) && library.shown is [{ Member:"林晚晴" }] &&
                  library.shown[0].FileName!=recycled && Children<Image>().Count(x=>x.Name=="LocalThumbnail" && x.Source!=null)==1,
                "A double confirmation moves exactly one fixture, retains the member selection and releases its thumbnail");
            library.query.Text = "夏日来信";
            wait(()=>library.shown is [{Member:"夏日来信"}]);
            Click(Confirm());
            wait(()=>!library.recycling && library.scan==null);
            check(attempts==3 && library.empty.IsVisible && library.query.Text=="夏日来信" &&
                  library.members.ItemCount==1 && !File.Exists(other) && File.Exists(room) &&
                  DownloadIndex.Read([root],default).Length==5,
                "Recycling the last search result preserves the query, updates group counts and leaves other files intact");
            File.Copy(Path.Combine(fakeBin,Path.GetFileName(other)),other);
            check(DownloadIndex.Read([root],default).All(f=>f.FileName!=other),
                "All historical individual-file index entries are cleared, even if another file later uses the same name");
            library.query.Clear();
            wait(()=>library.shown.Length>0 && !library.searchTimer.IsEnabled);
            Click(Tab(1));
            var videoDir = Directory.CreateDirectory(Path.Combine(root,"远山")).FullName;
            for (int n=0; n<68; n++) File.WriteAllBytes(Path.Combine(videoDir,$"video-{n:00}.mp4"),[1]);
            library.Refresh();
            wait(()=>library.scan==null && library.shown.Length==70);
            library.members.SelectedIndex = 1;
            layout();
            var scroll = library.files.GetVisualDescendants().OfType<ScrollViewer>().First();
            scroll.Offset = new Vector(0,960);
            layout();
            double before = scroll.Offset.Y;
            Click(Confirm());
            wait(()=>!library.recycling && library.scan==null);
            check(attempts==4 && library.shown.Length==67 && library.shown.All(f=>f.Member=="远山") &&
                  before>500 && Math.Abs(scroll.Offset.Y-before)<2,
                "Removing a video from a scrolled grid restores the same group and vertical position");
            Click(Tab(0));
            wait(()=>Children<Image>().Any(x=>x.Name=="LocalThumbnail" && x.Source!=null));
        }
        library.simulatedRecycle = null;
        var visible = Children<Image>().Where(x=>x.Name=="LocalThumbnail").ToArray();
        Click(entry);
        wait(()=>library.scan==null);
        check(!library.attached && !library.searchTimer.IsEnabled && !library.saveTimer.IsEnabled && visible.Length>0 &&
              visible.All(x=>x.Source==null),"Leaving Resources releases decoded thumbnails and stops timers and scanning");
        check(window.ActivePage==shows && !entry.Classes.Contains("current"),
            "The resource button remembers the new origin");
    }
}
