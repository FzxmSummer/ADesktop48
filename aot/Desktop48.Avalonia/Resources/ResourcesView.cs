using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Desktop48.Media;
using Desktop48.Members;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

internal sealed partial class ResourcesView : UserControl
{
    private static string T(string cn, string en) => Appearance.English ? en : cn;
    private sealed record MemberGroup(string? Member, string Title, int Count);
    private readonly ListBox members, files;
    private readonly List<(Button Button, TextBlock Count)> types = [];
    private readonly bool[] lists = [false,true,true];
    private readonly TextBlock overview = Label("",12,Muted);
    private readonly ComboBox sorting = new() { Name="ResourceSort", MinWidth=122, SelectedIndex=-1,
        ItemsSource=new[] {T("最新保存","Newest"),T("最早保存","Oldest"),T("文件名称","Name"),T("文件大小","Largest")} };
    private readonly Button changeView;
    private bool ListMode => lists[(int)kind];
    private readonly SheetPage sheet = new();
    private readonly Grid container = new();
    private readonly TextBox query = SearchField(T("文件、成员或日期", "File, member or date"));
    private readonly TextBlock summary = Label("", 13, Muted);
    private readonly TextBlock heading = Label("", 17, Ink, true);
    private readonly TextBlock stats = Label("", 12, Muted);
    private readonly ContentControl empty = new() { HorizontalContentAlignment = HorizontalAlignment.Center,
        VerticalContentAlignment = VerticalAlignment.Center, IsVisible = false };
    private readonly DispatcherTimer searchTimer = new() { Interval = TimeSpan.FromMilliseconds(130) };
    private readonly DispatcherTimer saveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly Button refresh;
    private readonly string?[] selection = new string?[3];
    private SavedMedia[] catalog = [], matches = [], shown = [];
    // Keep hit targets clear of the full, expanded overlay track even when auto-hidden.
    private const double ScrollInset = 22;
    private int columns = 3;
    private bool binding, attached, initialized;
    private bool refreshPending, savingMember, recycling;
    private readonly SemaphoreSlim scanGate = new(1, 1);
    private FileKind kind;
    private CancellationTokenSource? scan;
    private LocalPhotoPreview? preview;
    private Control? focus;
    private readonly Control page;
    private CancellationTokenSource? portraits;
    private IReadOnlyList<Member>? directory;
    private Dictionary<string,string> avatars=new(StringComparer.OrdinalIgnoreCase);
    private readonly bool motion=!StartupProbe.Active && MainWindow.MotionAllowed();

    private async void LoadPortraits()
    {
        if(!attached || portraits!=null || !catalog.Any(f=>f.Member.Length>0)) return;
        using var load=portraits=new CancellationTokenSource();
        try
        {
            var roster=await MemberDirectory.GetAsync(load.Token);
            if(load.IsCancellationRequested || !attached || roster==directory) return;
            directory=roster;
            avatars=roster.Where(m=>m.Name.Length>0).GroupBy(m=>m.Name,StringComparer.OrdinalIgnoreCase)
                .Where(g=>g.Count()==1 || g.Count(m=>m.Status==1)==1)
                .ToDictionary(g=>g.Key,g=>g.FirstOrDefault(m=>m.Status==1)?.Avatar ?? g.First().Avatar,StringComparer.OrdinalIgnoreCase);
            // Refresh only realized images. Leave selection, scroll and media rows intact.
            foreach(var image in members.GetVisualDescendants().OfType<Image>().Where(i=>i.Name=="MemberAvatar"))
                if(image.Tag is string name) Images.SetUrl(image,avatars.GetValueOrDefault(name),76);
        }
        catch(Exception e) when(e is not OutOfMemoryException) { /* Offline: keep the initials. */ }
        finally { if(portraits==load) portraits=null; }
    }

    internal ResourcesView()
    {
        refresh = Tool(Glyph.ArrowClockwise, Ui.L("刷新   F5"), Refresh);
        var sources = Tool(Glyph.FolderOpen, T("管理目录","Folders"), ManageFolders, true);
        sources.Name = "ResourceFolders";
        var add = Tool(Glyph.FolderAdd,T("添加文件夹","Add folder"),()=>PickFolder(false),true,true);
        add.Name = "AddResourceFolder";
        select=Tool(Glyph.CheckmarkCircle,T("批量选择","Select"),()=>SelectMode(!Selecting),true);
        select.Name="ResourceSelect";
        groupFiles=Tool(Glyph.Folder,T("归类","Group"),GroupFiles,true);
        groupFiles.Name="ResourceGroup";
        string deleteTitle=T("删除","Delete");
        deleteSelected=Tool(Glyph.Delete,deleteTitle,ConfirmBatchDelete,true);
        deleteSelected.Name="ResourceBatchDelete";
        deleteSelected.Content=Row("Auto,Auto",Symbol(Glyph.Delete,17,Skin.Risk),Label(deleteTitle,13,Skin.Risk,true));
        ToolTip.SetTip(deleteSelected,T("删除所选文件   Del","Delete selected files   Del"));
        ToolTip.SetTip(all,T("全选当前结果   Ctrl+A","Select all results   Ctrl+A"));
        export=Tool(Glyph.ArrowExport,T("导出","Export"),()=>ExportSheet(SelectedItems()),true,true);
        export.Name="ResourceExport";
        all.Click+=(_,_) =>
        {
            bool check=all.IsChecked==true;
            if (lastQuery!=query.Text) Filter();
            all.IsChecked=check;
            SelectAll();
        };
        bulk=Row("Auto,*,Auto,Auto,Auto",all,pickedCount,groupFiles,deleteSelected,export);
        bulk.Margin=new Thickness(0,0,0,10);
        bulk.IsVisible=false;
        var top = Row("Auto,*,Auto,Auto,Auto,Auto", Label(T("本地资源","Local files"),22,Ink,true),overview,select,refresh,sources,add);
        query.MaxWidth=490;
        query.MinWidth=174;
        query.HorizontalAlignment=HorizontalAlignment.Stretch;
        changeView = Tool(Glyph.List,"",ToggleView);
        changeView.Name="ResourceLayout";
        sorting.SelectedIndex = 0;
        sorting.SelectionChanged += (_,_) => { if (initialized) Filter(); };
        AutomationProperties.SetName(sorting,T("排序方式","Sort by"));
        members = VirtualList<MemberGroup>(MemberRow, 4);
        members.Name = "ResourceMembers";
        members.Margin=new Thickness(0,0,-9,0);
        files = VirtualList<SavedMedia[]>(FileRow, 12);
        files.Name = "ResourceFiles";
        files.Margin = new Thickness(0,0,-11,0);
        members.SelectionChanged += (_, _) =>
        {
            if (binding || members.SelectedItem is not MemberGroup group) return;
            selection[(int)kind] = group.Member;
            ShowFiles(group);
            if(motion) Entrance.Animate(files,0,7,0,160,.58f);
        };
        files.SizeChanged += (_,e) =>
        {
            if (e.WidthChanged && e.NewSize.Width > 0) Regroup(false);
        };
        var kinds = new StackPanel { Spacing=3 };
        foreach (var (text,icon) in new[] { (T("图片","Photos"),Glyph.Image),(T("视频","Videos"),Glyph.VideoClip),
            (T("音频","Audio"),Glyph.MusicNote2) })
        {
            int index=types.Count;
            var count=Label("0",12,Muted,true);
            var option=Tile(Row("Auto,*,Auto",Symbol(icon,19),Label(text,14,Ink,true),count),()=>SelectTab(index));
            option.Name="ResourceType"+index;
            option.Padding=new Thickness(11,9);
            option.CornerRadius=new CornerRadius(10);
            option.BorderThickness=new Thickness(0);
            AutomationProperties.SetName(option,text);
            types.Add((option,count));
            kinds.Children.Add(option);
        }
        UpdateTypes();
        var divider=new Border { Background=DividerBrush,Height=1 };
        var side = PanelCard(Rows("Auto,Auto,Auto,*",kinds,divider, Row("*,Auto",Label(T("按成员查看","Members"),14,Ink,true),summary),members),13);
        var area = new Grid { Children = { files, empty } };
        files.Classes.Add("feed");
        var tools=Row("1.2*,2*,Auto,Auto",Column(heading,stats),query,sorting,changeView);
        tools.ColumnDefinitions[0].MinWidth=144;
        tools.ColumnDefinitions[1].MaxWidth=490;
        var results=Rows("Auto,*",bulk,area);
        results.RowSpacing=0;
        var right = PanelCard(Rows("Auto,*",tools,results),16);
        var body = Row("22*,78*",side,right);
        body.ColumnDefinitions[0].MinWidth = 200;
        body.ColumnDefinitions[0].MaxWidth = 316;
        body.ColumnSpacing = 14;
        page = Rows("Auto,*",top,body);
        container.Children.Add(page);
        Content = sheet.WithContent(container);
        searchTimer.Tick += (_,_) => { searchTimer.Stop(); Filter(); };
        query.TextChanged += (_,_) => { searchTimer.Stop(); if (attached) searchTimer.Start(); };
        saveTimer.Tick += (_,_) => { saveTimer.Stop(); Refresh(); };
        AttachedToVisualTree += (_,_) =>
        {
            attached = true;
            DownloadIndex.Changed += OnDownload;
            LoadPortraits();
            Refresh();
        };
        DetachedFromVisualTree += (_,_) =>
        {
            attached = false;
            DownloadIndex.Changed -= OnDownload;
            saveTimer.Stop();
            searchTimer.Stop();
            scan?.Cancel();
            portraits?.Cancel();
            portraits=null;
            DismissPreview();
        };
        KeyDown += (_, e) =>
        {
            if (!sheet.IsOpen && preview==null && !query.IsKeyboardFocusWithin && !sorting.IsDropDownOpen &&
                !recycling && !savingMember && !e.Handled)
            {
                if (e.Key==Key.A && e.KeyModifiers==KeyModifiers.Control)
                {
                    e.Handled=true;
                    if (lastQuery!=query.Text) Filter();
                    if (!Selecting) SelectMode(true);
                    all.IsChecked=true;
                    SelectAll();
                    return;
                }
                if (e.Key==Key.Delete && e.KeyModifiers==KeyModifiers.None && Selecting && picked.Count>0)
                {
                    e.Handled=true;
                    ConfirmBatchDelete();
                    return;
                }
            }
            if (e.Key==Key.Escape && Selecting && !sheet.IsOpen) { e.Handled=true; SelectMode(false); return; }
            if (e.Key == Key.Escape && preview == null && !sheet.IsOpen && !string.IsNullOrEmpty(query.Text))
            { e.Handled = true; query.Clear(); }
        };
    }

    private void OnDownload() => Dispatcher.UIThread.Post(() =>
    {
        if (!attached) return;
        refreshPending = true;
        saveTimer.Stop();
        if (preview == null && !recycling) saveTimer.Start();
    });

    internal void FocusSearch()
    {
        if (preview == null && !sheet.IsOpen) { query.Focus(); query.SelectAll(); }
    }

    internal async void Refresh()
    {
        if (!attached) return;
        if (preview != null || recycling) { refreshPending = true; return; }
        saveTimer.Stop();
        refreshPending = false;
        scan?.Cancel();
        using var request = scan = new CancellationTokenSource();
        refresh.IsEnabled = false;
        if (!initialized) heading.Text = T("正在读取本机文件…","Reading local files…");
        var roots = new[] { AppState.DownloadFolder }.Concat(AppState.Settings.ResourceFolders).ToArray();
        try
        {
            await scanGate.WaitAsync(request.Token);
            SavedMedia[] next;
            try { next = await Task.Run(() => DownloadIndex.Read(roots, request.Token), request.Token); }
            finally { scanGate.Release(); }
            if (request.IsCancellationRequested || !attached) return;
            if (initialized && catalog.SequenceEqual(next) && string.Equals(lastQuery, query.Text)) return;
            if (!initialized && next.Length > 0 && next.All(x => x.Kind != kind))
            {
                kind = next.Min(x => x.Kind);
                UpdateTypes();
            }
            catalog = next;
            LoadPortraits();
            initialized = true;
            Filter(FirstVisible());
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        { if (!request.IsCancellationRequested) heading.Text = T("读取失败，请刷新重试","Cannot read files. Refresh to retry."); }
        finally { if (scan == request) { scan = null; refresh.IsEnabled = true; } }
    }

    private string? lastQuery;
    private void SelectTab(int tab)
    {
        if (tab == (int)kind) return;
        int direction=Math.Sign(tab-(int)kind);
        kind = (FileKind)tab;
        UpdateTypes();
        Filter();
        if(motion) Entrance.Animate(files,direction*13,0,0,180,.46f);
    }

    private Control MemberRow(MemberGroup group)
    {
        Control initials;
        if(group.Member is { Length:>0 } name)
        {
            var avatar=Images.Create(avatars.GetValueOrDefault(name),76);
            avatar.Tag=name;
            avatar.Name="MemberAvatar";
            avatar.Stretch=Stretch.UniformToFill;
            var initial=Label(System.Globalization.StringInfo.GetNextTextElement(name),14,Accent,true);
            initial.HorizontalAlignment=HorizontalAlignment.Center;
            initials=new Border {Width=38,Height=38,ClipToBounds=true,CornerRadius=new CornerRadius(19),
                Background=Soft,Child=new Grid {Children={initial,avatar}}};
        }
        else initials=Roundel(group.Member==null ? Glyph.PeopleTeam : Glyph.Folder,38);
        var line = Row("Auto,*,Auto", initials, Label(group.Title,14,Ink,true), Label(group.Count.ToString(),12,Muted));
        line.Margin = new Thickness(8,7,ScrollInset,7);
        ToolTip.SetTip(line,group.Title);
        return line;
    }

    private void Filter(int first = 0)
    {
        searchTimer.Stop();
        lastQuery = query.Text;
        string term = query.Text?.Trim() ?? "";
        var filtered = term.Length == 0 ? catalog : catalog.Where(f =>
            Path.GetFileName(f.FileName).Contains(term, StringComparison.OrdinalIgnoreCase) ||
            f.Category.Contains(term,StringComparison.OrdinalIgnoreCase) ||
            char.IsAsciiDigit(term[0]) && f.Date.ToString("yyyy-MM-dd").StartsWith(term,StringComparison.Ordinal)).ToArray();
        var totals = new int[3];
        foreach (var file in filtered) totals[(int)file.Kind]++;
        for (int i=0;i<types.Count;i++) types[i].Count.Text=totals[i].ToString();
        overview.Text = T($"共 {catalog.Length} 个文件",$"{catalog.Length} files") + "   ·   " + TotalSize(catalog);
        var selected = filtered.Where(f=>f.Kind == kind);
        matches = (sorting.SelectedIndex switch
        {
            1 => selected.Reverse(),
            2 => selected.OrderBy(x=>x.Title,StringComparer.CurrentCultureIgnoreCase),
            3 => selected.OrderByDescending(x=>x.Bytes),
            _ => selected
        }).ToArray();
        var list = matches.GroupBy(x => x.Member, StringComparer.OrdinalIgnoreCase)
            .Select(g => new MemberGroup(g.Key, g.First().Category, g.Count()))
            .OrderBy(g => g.Member == "").ThenByDescending(g => g.Count).ThenBy(g => g.Title)
            .Prepend(new(null,T("全部成员","All members"), matches.Length)).ToArray();
        summary.Text = (list.Length - 1).ToString();
        binding = true;
        members.ItemsSource = list;
        members.SelectedIndex = Math.Max(0, Array.FindIndex(list,x => x.Member == selection[(int)kind]));
        binding = false;
        members.ScrollIntoView(members.SelectedIndex);
        ShowFiles(list[members.SelectedIndex], first);
    }

    private void ShowFiles(MemberGroup group, int first = 0)
    {
        shown = group.Member == null ? matches : matches.Where(f => f.Member.Equals(group.Member,StringComparison.OrdinalIgnoreCase)).ToArray();
        heading.Text = group.Member == null ? kind switch
        {
            FileKind.Photo => T("全部图片","All photos"),
            FileKind.Video => T("全部视频","All videos"),
            _ => T("全部音频","All audio")
        } : group.Title;
        stats.Text = T($"{shown.Length} 个文件", $"{shown.Length} files") + "  ·  " + TotalSize(shown);
        if (Selecting)
        {
            picked.IntersectWith(shown.Select(x=>x.FileName));
            pickedSize=SelectedItems().Sum(x=>x.Bytes);
            UpdateSelection();
        }
        empty.IsVisible = shown.Length == 0;
        if (!empty.IsVisible) empty.Content = null;
        else if (!string.IsNullOrWhiteSpace(query.Text))
            empty.Content = EmptyState(Glyph.Search, T("没有匹配的文件","No matching files"),Ui.L("清空搜索"),query.Clear);
        else empty.Content = EmptyState(Glyph.FolderOpen,T("这里会显示已下载的文件","Your saved files will appear here"),
            T("添加文件夹","Add folder"),()=>PickFolder(false));
        Regroup(true,first);
    }

    private int FirstVisible()
    {
        if (shown.Length == 0 || files.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault()?.Offset.Y is not > 1)
            return 0;
        return columns * files.GetRealizedContainers().Where(c => c.TranslatePoint(default, files) is { } pos &&
            pos.Y+c.Bounds.Height>0 && pos.Y<files.Bounds.Height)
            .Select(files.IndexFromContainer).Where(i=>i>=0).DefaultIfEmpty(0).Min();
    }

    private void Regroup(bool reset, int first = 0)
    {
        double width = files.Bounds.Width - ScrollInset;
        int capacity = Math.Clamp((int)((width + 12) / 236), 2, 12);
        // Balance a short row without stretching one result across an entire wide display.
        int next = Math.Min(capacity, Math.Max(shown.Length, (int)Math.Ceiling((width + 12) / 374)));
        if (width <= 0) next = columns;
        if (ListMode) next = 1;
        if (!reset && columns == next) return;
        if (!reset) first = FirstVisible();
        var viewport = files.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        var offset = viewport?.Offset ?? default;
        bool retainOffset = reset && first > 0 && columns == next;
        columns = next;
        var rows = shown.Chunk(columns).ToArray();
        files.ItemsSource = rows;
        if (rows.Length == 0) return;
        files.ScrollIntoView(Math.Min(first / columns, rows.Length - 1));
        if ((first == 0 || retainOffset) && viewport != null)
        {
            // When a single row becomes scrollable Avalonia can anchor its bottom edge.
            // Wait for the new tile dimensions before restoring the first row.
            Dispatcher.UIThread.Post(() =>
            {
                if (!attached || !ReferenceEquals(files.ItemsSource, rows)) return;
                if (retainOffset) viewport.Offset = offset;
                else viewport.ScrollToHome();
            }, DispatcherPriority.Loaded);
        }
    }

    private Control FileRow(SavedMedia[] items)
    {
        if (ListMode) return FileLine(items[0]);
        var panel = new Grid { ColumnSpacing = 12, Margin=new Thickness(0,0,ScrollInset,0) };
        var previews = new List<Grid>(items.Length);
        panel.SizeChanged += (_, e) =>
        {
            if (!e.WidthChanged || e.NewSize.Width <= 0) return;
            double cell = (e.NewSize.Width + 12) / panel.ColumnDefinitions.Count - 14;
            double height = Math.Clamp(Math.Round(cell * 9 / 16), 124, 202);
            foreach (var preview in previews) preview.Height = height;
        };
        for (int i = 0; i < columns; i++) panel.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
        foreach (var file in items)
        {
            Glyph icon = file.Kind switch { FileKind.Photo => Glyph.Image, FileKind.Video => Glyph.VideoClip, _ => Glyph.MusicNote2 };
            var picture = new Grid { Background = Soft, Height = 128, Children = { Symbol(icon, 42, Accent, true) } };
            previews.Add(picture);
            if (file.Kind == FileKind.Photo) picture.Children.Add(LocalPhotos.Thumbnail(file.FileName));
            else
            {
                if(file.Kind==FileKind.Video)
                {
                    picture.Children.Add(LocalPhotos.Thumbnail(file.FileName,file));
                    picture.Children.Add(new Border {Width=34,Height=34,CornerRadius=new CornerRadius(17),
                        Background=Brush.Parse("#89202034"),Child=Symbol(Glyph.Play,17,Brushes.White,true),
                        HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center });
                }
                else picture.Background = Brush.Parse("#18EE6894");
                var tag = Label(Path.GetExtension(file.FileName).TrimStart('.').ToUpperInvariant(),11,Muted,true);
                tag.HorizontalAlignment = HorizontalAlignment.Right;
                tag.VerticalAlignment = VerticalAlignment.Bottom;
                picture.Children.Add(new Border { Background=Skin.Surface,CornerRadius=new CornerRadius(6),
                    VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=HorizontalAlignment.Right,
                    Padding=new Thickness(7,3),Margin=new Thickness(8),Child=tag });
            }
            var thumb = new Border { CornerRadius = new CornerRadius(10), ClipToBounds = true, Child = picture };
            var open = Tile(thumb, () => Open(file));
            open.Name = "OpenResource";
            open.Padding = new Thickness(0);
            open.BorderThickness = new Thickness(0);
            ToolTip.SetTip(open,file.FileName);
            AutomationProperties.SetName(open,file.Title);
            var details = Tool(Glyph.MoreHorizontal, T("文件详情","File details"),() => Details(file));
            details.Name = "ResourceDetails";
            details.BorderThickness = new Thickness(0);
            details.Padding = new Thickness(4);
            BindDetails(open,file);
            var title = Label(file.Title,14,Ink,true);
            ToolTip.SetTip(title,Path.GetFileName(file.FileName));
            var label = Column(title,Label($"{CommentTag(file)}{file.Category}  ·  {file.Date:MM-dd}  ·  {file.Size}",11,Muted));
            var footer = Selecting ? Row("*,Auto",label,Tick(file)) : Row("*,Auto,Auto",label,details,DeleteButton(file));
            footer.ColumnSpacing = 3;
            var card = Column(open,footer);
            card.Spacing = 7;
            card.Margin = new Thickness(1,1,1,5);
            Grid.SetColumn(card,panel.Children.Count);
            panel.Children.Add(card);
        }
        return panel;
    }

    private void Open(SavedMedia file)
    {
        if (Selecting) { Toggle(file); return; }
        if (file.Kind != FileKind.Photo) { if (!StartupProbe.Active) MediaHub.PlayLocal(file.FileName); return; }
        if (preview != null) return;
        focus = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Control;
        preview = new LocalPhotoPreview(shown.Select(f=>f.FileName).ToArray(), Array.IndexOf(shown,file), () => DismissPreview());
        page.IsVisible = false;
        container.Children.Add(preview);
        preview.Focusable = true;
        preview.Focus();
    }

    internal bool DismissPreview()
    {
        if (preview == null) return false;
        container.Children.Remove(preview);
        preview = null;
        page.IsVisible = true;
        if (attached) { focus?.Focus(); if (refreshPending) Refresh(); }
        focus = null;
        return true;
    }

    private void ManageFolders()
    {
        var locations = Column(Label(Ui.L("下载与录制"),15,Ink,true),Paragraph(AppState.DownloadFolder,Muted),
            Tool(Glyph.FolderOpen,Ui.L("打开目录"),()=>AppState.OpenFolder(AppState.DownloadFolder),true),
            Label(T("其他目录","Additional folders"),15,Ink,true),
            Paragraph(T("选择以前保存图片、视频或音频的文件夹。取消关联只停止扫描该目录，已单独记录的下载仍会显示。",
                "Choose a folder of saved media. Removing a folder stops scanning it. Individually registered downloads stay listed."),Muted));
        locations.Spacing = 12;
        foreach (string path in AppState.Settings.ResourceFolders)
            locations.Children.Add(Row("*,Auto",Paragraph(path),Tool(Glyph.Dismiss,T("取消关联","Unlink"),()=>ChangeFolder(path,false))));
        locations.Children.Add(Tool(Glyph.FolderAdd,T("添加目录","Add folder"),()=>PickFolder(true),true,true));
        sheet.Show(T("资源目录","Media folders"),locations);
    }

    private async void PickFolder(bool fromSheet)
    {
        if (StartupProbe.Active || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var picked = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            { Title = T("添加资源目录","Add media folder"), AllowMultiple = false });
            if (picked.Count == 0) return;
            using var folder = picked[0];
            if (!attached || fromSheet != sheet.IsOpen) return;
            if (folder.TryGetLocalPath() is { } path && DownloadIndex.Local(path)) ChangeFolder(path,true);
            else AppState.Notify(T("请选择本地或映射盘的子目录。","Choose a local or mapped subfolder."));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { if (attached) AppState.Notify(Ui.L("无法更改下载目录。")); }
    }

    private void ChangeFolder(string path, bool add)
    {
        var previous = AppState.Settings.ResourceFolders;
        var next = previous.ToList();
        if (!add) next.Remove(path);
        else if (!next.Contains(path,StringComparer.OrdinalIgnoreCase) && !path.Equals(AppState.DownloadFolder,StringComparison.OrdinalIgnoreCase))
            next.Add(path);
        AppState.Settings.ResourceFolders = next;
        if (!AppState.Save()) { AppState.Settings.ResourceFolders = previous; AppState.Notify(Ui.L("无法写入设置，请检查数据目录权限。")); return; }
        sheet.Close();
        Refresh();
    }
}
