using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace Desktop48;

internal sealed partial class ResourcesView
{
    private static void CheckExport(Action<bool,string> check)
    {
        string root=Directory.CreateDirectory(Path.Combine(AppState.DataFolder,"export-test")).FullName;
        string original=Path.Combine(root,"sample.mp4");
        File.WriteAllBytes(original,[4,8]);
        var src=new FileInfo(original);
        var rows=Media.ReplayComments.Parse("[00:00:03.5]private-name\t你好\n[00:00:04]me\t{test}\\N").Messages();
        var media=new SavedMedia(original,FileKind.Video,"=1+2",src.Length,src.LastWriteTime) { HasComments=true };
        check(Media.CommentArchive.Store(src,rows) && Media.CommentArchive.Available(src),"Replay text is associated with the completed file");
        foreach (var format in new[]{CommentFormat.Srt,CommentFormat.Ass,CommentFormat.Txt,CommentFormat.Json})
        {
            var result=ResourceExport.Run([media,media],root,new(true,true,true,format),null,default);
            var path=Directory.GetFiles(result.Folder,"*."+format.ToString().ToLowerInvariant(),SearchOption.AllDirectories);
            var text=File.ReadAllText(path[0]);
            bool valid=format switch
            {
                CommentFormat.Json=>System.Text.Json.JsonElement.Parse(text)[0].GetProperty("ms").GetInt64()==3500,
                CommentFormat.Srt=>text.Contains("00:00:03,500 --> 00:00:06,500"),
                CommentFormat.Ass=>text.Contains("0:00:03.50") && !text.Contains("{test}"),
                _=>text.Contains("[00:00:03.500]")
            };
            check(valid && !text.Contains("private-name") && result is { Media:2,Comments:2,Errors:0 } && path.Length==2 &&
                path.All(p=>File.ReadAllBytes(Path.ChangeExtension(p,".mp4")).SequenceEqual(new byte[]{4,8})) &&
                File.ReadAllText(Path.Combine(result.Folder,"index.csv")).Contains("'=1+2"),
                $"{format} preserves timestamps, handles name conflicts, omits sender and guards CSV formulas");
        }
        var only=ResourceExport.Run([media,media with { HasComments=false }],root,new(false,false,false,CommentFormat.Txt),null,default);
        check(only is { Media:0,Comments:1,Skipped:1 } && Directory.GetFiles(only.Folder).Length==1,"Text-only export skips unavailable comments");
        File.WriteAllBytes(original,[4,8,0]);
        src.Refresh();
        check(!Media.CommentArchive.Available(src) && ResourceExport.Run([media],root,new(true,false,false,CommentFormat.None),null,default).Errors==1,
            "A replaced source cannot inherit an old comment archive or be copied under stale metadata");
        try { ResourceExport.Run([media],root,new(true,false,false,CommentFormat.None),null,new CancellationToken(true)); check(false,"Cancelled export"); }
        catch (OperationCanceledException) { check(!Directory.GetFiles(root,"*.part",SearchOption.AllDirectories).Any(),"Cancellation leaves no unfinished export"); }
        AppState.Settings.ArchiveComments=true;
        using var capture=new Media.CommentCapture("test");
        Media.CommentCapture.Receive("other","skip");
        Media.CommentCapture.Receive("test","ok");
        var saved=capture.Finish();
        Media.CommentCapture.Receive("test","skip");
        AppState.Settings.ArchiveComments=false;
        check(saved.Single().Text=="ok","Recording only saves received text for its own broadcast and detaches after finishing");
    }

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
        var performance=Path.Combine(root,"20261226_121202_021_SNH48-林晚晴 · 剧场回放.mp4");
        File.WriteAllBytes(performance,[1]);
        Media.CommentArchive.Store(new FileInfo(performance),[new(1200,"晚安")]);
        File.WriteAllBytes(Path.Combine(root,"20261226_121203_101_许知夏 · 留言.amr"), [1]);
        File.WriteAllBytes(Path.Combine(root,"未分类视频.mkv"), [1]);
        File.WriteAllBytes(Path.Combine(root,"尚未完成.part"), [1]);
        File.WriteAllBytes(Path.Combine(root,"空文件.png"), []);
        check(DownloadIndex.Register(other,"许知夏") && !DownloadIndex.Register("https://example.invalid/cover.jpg"),
            "An individually saved photo outside the download folder is indexed without accepting a URL");
        CheckExport(check);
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
        Click(Find("ResourceSelect"));
        Click(Find("OpenResource"));
        check(library.picked.Count==1 && library.export.IsEnabled,"Selection uses row clicks without launching playback");
        library.all.IsChecked=true;
        library.SelectAll();
        Click(Find("ResourceLayout"));
        check(library.picked.Count==2 && Children<CheckBox>().Count(b=>b.Name=="PickResource" && b.IsChecked==true)==2,
            "Select all preserves checks across grid and list views");
        save("Resources-selection");
        Click(Find("ResourceExport"));
        var formats=Children<ComboBox>().Single(b=>b.Name=="ExportFormat");
        formats.SelectedIndex=2;
        check(formats.IsEnabled && library.shown.Count(f=>f.HasComments)==1,"Index identifies available comments and enables subtitle formats");
        save("Resources-export");
        check(library.sheet.IsOpen && Find("ExportStart").IsEnabled,"Export is a lightweight inline panel");
        library.sheet.Close();
        Click(Find("ResourceGroup"));
        check(Children<TextBox>().Any(b=>b.Name=="BatchMember"),"Selection opens a batch grouping form");
        library.sheet.Close();
        Click(Find("ResourceLayout"));
        Click(Find("ResourceSelect"));
        check(library.picked.Count==0 && !library.Selecting,"Leaving selection mode clears the batch");
        check(library.ListMode && library.columns==1 && library.types[1].Count.Text=="2","Videos open as a list with a category count");
        Click(Find("ResourceLayout"));
        check(!library.ListMode && library.columns>1,"Video grid is accessible from the list");
        library.sorting.SelectedIndex=2;
        layout();
        check(library.shown.SequenceEqual(library.shown.OrderBy(f=>f.Title,StringComparer.CurrentCultureIgnoreCase)),"Sorting by title updates the view");
        library.sorting.SelectedIndex=0;
        check(library.kind==FileKind.Video && library.shown.Length==2 && library.members.ItemCount==3,
            "Videos include the unsorted group and have independent member selection");
        var batch=library.shown;
        check(DownloadIndex.RegisterGroup(batch,"归类测试")==2 &&
            DownloadIndex.Read([root],default).Count(x=>x.Member=="归类测试")==2 &&
            batch.All(item=>DownloadIndex.RegisterGroup([item],item.Member)==1 && File.Exists(item.FileName)),
            "Batch grouping updates the index and keeps source files");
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
            wait(()=>Children<TextBlock>().Any(x=>x.Text=="420 × 260"));
            save("Resources-details");
            string oldName=Children<TextBlock>().Single(x=>x.Name=="ResourceFileName").Text!;
            var oldItem=library.shown.Single(x=>Path.GetFileName(x.FileName)==oldName);
            Click(Find("ResourceRename"));
            var nameInput=Children<TextBox>().Single(x=>x.Name=="ResourceName");
            var nameSave=Find("ResourceEditSave");
            wait(()=>nameSave.IsEnabled);
            nameInput.Text=Path.GetFileNameWithoutExtension(library.shown.Single(x=>x!=oldItem).FileName);
            Click(nameSave);
            wait(()=>!library.savingMember);
            check(Children<TextBlock>().Any(t=>t.Name=="ResourceEditMessage" && t.IsVisible) &&
                library.shown.All(x=>File.Exists(x.FileName)),"Rename refuses an existing destination without overwriting either image");
            nameInput.Text="城市夜色";
            save("Resources-rename");
            Click(nameSave);
            wait(()=>!library.savingMember && library.scan==null);
            var renamed=Path.Combine(sub,"城市夜色.png");
            check(!File.Exists(oldItem.FileName) && File.Exists(renamed) &&
                library.shown.Any(x=>x.FileName==renamed && x.Member==oldItem.Member) &&
                Children<TextBlock>().Any(x=>x.Name=="ResourceFileName" && x.Text=="城市夜色.png"),
                "Rename preserves extension and grouping, then refreshes the open details sheet");
            wait(()=>Children<TextBlock>().Any(x=>x.Text=="420 × 260"));
            check(Children<TextBlock>().Any(x=>x.Text=="420 × 260"),
                "Image dimensions remain available after a rename");
            if (!File.Exists(renamed))
                throw new IOException("Rename failed: "+Children<TextBlock>().FirstOrDefault(x=>x.Name=="ResourceEditMessage")?.Text);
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
            void CheckInset()
            {
                var bar=scroll.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.ScrollBar>()
                    .First(x=>x.Orientation==Avalonia.Layout.Orientation.Vertical);
                double edge=bar.TranslatePoint(default,scroll)!.Value.X;
                var controls=scroll.GetVisualDescendants().OfType<Button>()
                    .Where(b=>b.Name is "ResourceDelete" or "ResourceDetails" or "OpenResource").ToArray();
                check(controls.Length>0 && bar.Bounds.Width>0 && controls.All(b=>
                    b.TranslatePoint(new Point(b.Bounds.Width,0),scroll)!.Value.X<=edge-2),
                    "Expanded scrollbar track clears every preview and file action in "+(library.ListMode ? "list" : "grid"));
            }
            CheckInset();
            save("Resources-scroll");
            Click(Find("ResourceLayout"));
            CheckInset();
            Click(Find("ResourceLayout"));
            scroll.Offset = new Vector(0,960);
            layout();
            double before = scroll.Offset.Y;
            Click(Confirm());
            wait(()=>!library.recycling && library.scan==null);
            check(attempts==4 && library.shown.Length==67 && library.shown.All(f=>f.Member=="远山") &&
                  before>500 && Math.Abs(scroll.Offset.Y-before)<2,
                "Removing a video from a scrolled grid restores the same group and vertical position");
            void Press(Avalonia.Input.Key key,Avalonia.Input.KeyModifiers mods=default) =>
                library.RaiseEvent(new Avalonia.Input.KeyEventArgs { RoutedEvent=KeyDownEvent,Key=key,KeyModifiers=mods });
            Press(Avalonia.Input.Key.A,Avalonia.Input.KeyModifiers.Control);
            layout();
            check(library.all.IsChecked==true && library.picked.Count==67 && library.deleteSelected.IsEnabled,
                "Ctrl+A selects the whole filtered group including offscreen rows");
            Press(Avalonia.Input.Key.Delete);
            layout();
            var firstConfirm=Find("BatchDeleteConfirm");
            wait(()=>firstConfirm.IsEnabled);
            save("Resources-batch-delete");
            Click(Find("BatchDeleteCancel"));
            Click(firstConfirm);
            check(attempts==4 && library.shown.All(f=>File.Exists(f.FileName)) && library.picked.Count==67,
                "Closing the batch sheet invalidates even a delayed confirmation");
            var chosen=library.SelectedItems();
            var move=library.simulatedRecycle;
            library.simulatedRecycle=path=>path!=chosen[0].FileName && move(path);
            Click(Find("ResourceBatchDelete"));
            var run=Find("BatchDeleteConfirm");
            wait(()=>run.IsEnabled);
            var changedPath=chosen[1].FileName;
            File.Move(changedPath,Path.Combine(fakeBin,"original.mp4"));
            File.WriteAllBytes(changedPath,[1]);
            File.SetLastWriteTime(changedPath,chosen[1].Date);
            var recent=Path.Combine(videoDir,"new.mp4");
            File.WriteAllBytes(recent,[2]);
            Click(run);
            Click(run);
            wait(()=>!library.recycling && library.scan==null);
            check(attempts==69 && library.sheet.IsOpen && library.picked.Count==2 && library.shown.Length==3 &&
                File.Exists(changedPath) && File.Exists(chosen[0].FileName) && File.Exists(recent) &&
                File.Exists(room) && batch.All(f=>File.Exists(f.FileName)),
                "Batch deletion skips a replacement, failed move, new arrivals and other members or media types");
            Click(Find("BatchDeleteCancel"));
            library.simulatedRecycle=move;
            Click(Find("ResourceBatchDelete"));
            var retry=Find("BatchDeleteConfirm");
            wait(()=>retry.IsEnabled);
            Click(retry);
            wait(()=>!library.recycling && library.scan==null);
            check(attempts==71 && !library.Selecting && !library.sheet.IsOpen && library.shown.Single().FileName==recent,
                "Retrying only the remaining two selections keeps new arrivals and exits selection mode");
            using var stop=new CancellationTokenSource();
            var result=ResourceRecycle.RunBatchAsync([ResourceRecycle.Inspect(library.shown[0])!,ResourceRecycle.Inspect(batch[0])!],
                stop.Token,null,path=>{stop.Cancel();return move(path);}).GetAwaiter().GetResult();
            check(result.Processed==1 && result.Moved.SetEquals([recent]) && result.IndexUpdated && File.Exists(batch[0].FileName),
                "Stopping between items still commits earlier moves without touching later items");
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
