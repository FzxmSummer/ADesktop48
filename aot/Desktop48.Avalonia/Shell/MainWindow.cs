using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Desktop48.Media;
using Desktop48.Members;
using Desktop48.Social;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

public sealed partial class MainWindow : Window
{
    private static readonly (string Key, string Name, Glyph Icon)[] Routes =
    [
        ("Live", Ui.L("直播"), Glyph.Live), ("Rooms", Ui.L("房间"), Glyph.ChatMultiple), ("Messages", Ui.L("消息"), Glyph.Mail),
        ("People", Ui.L("成员"), Glyph.PeopleTeam),
        ("Settings", Ui.L("设置"), Glyph.Settings)
    ];
    private readonly Dictionary<string, Button> nav = new();
    private readonly Dictionary<string, UserControl> pages = new();
    private readonly Grid layout;
    private Border? footerPanel;
    private Button? panelOwner;
    private Button tasksButton=null!;
    private readonly ActivityGlyph transferGlyph=new();
    private IDisposable? panelDismiss;
    private readonly PageDeck host = new();
    private readonly AccountBadge account;
    private readonly NavDock dock = new();
    private readonly Border roomCount = Badge(), messageCount = Badge();
    private readonly bool animate = MotionAllowed();
    private bool exiting, confirming, holdingFullScreen;
    private WindowState restoreState;
    private readonly Grid titleBar, footer;
    private readonly Button exitFullScreen, resources;
    private string beforeResources = "Live";
    internal string CurrentPage { get; private set; } = "";
    internal UserControl? ActivePage => host.Current;

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    private static extern int GetSystemSetting(uint action, uint param, out int enabled, uint flags);
    internal static bool MotionAllowed() => OperatingSystem.IsWindows() &&
        GetSystemSetting(0x1042, 0, out int enabled, 0) != 0 && enabled != 0;

    public MainWindow()
    {
        Title = "ADesktop48";
        Background = Skin.Canvas;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var s = AppState.Settings;
        MinWidth = 980;
        MinHeight = 570;
        var area = Screens.Primary;
        Width = Math.Clamp(s.Width, MinWidth, Math.Max(MinWidth, (area?.WorkingArea.Width ?? 1312) / (area?.Scaling ?? 1)));
        Height = Math.Clamp(s.Height, MinHeight, Math.Max(MinHeight, (area?.WorkingArea.Height ?? 868) / (area?.Scaling ?? 1)));
        if (s.Maximized) WindowState = WindowState.Maximized;

        using var stream = AssetLoader.Open(new Uri("avares://ADesktop48/Assets/icon.png"));
        var logo = Bitmap.DecodeToWidth(stream, 80);
        Icon = new WindowIcon(logo);
        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 9, VerticalAlignment = VerticalAlignment.Center,
            Children = { new Image { Source = logo, Width = 26, Height = 26 }, Label("ADesktop48", 16, Ink, true) }
        };
        var tasks = TransferButton();
        exitFullScreen = FooterButton(Glyph.FullScreenMinimize, Ui.L("退出全屏   Esc"), ToggleFullScreen);
        exitFullScreen.Name = "ExitFullScreen";
        exitFullScreen.IsVisible = false;
        account = new AccountBadge();
        account.Click += (_, _) =>
        {
            if (panelOwner==account && panelDismiss==null) ClosePanel();
            else OpenAccount();
        };
        var tools = FooterGroup(HorizontalAlignment.Right, exitFullScreen, MicButton(), account);
        Account.Changed += Changed;
        Changed();

        brand.HorizontalAlignment = HorizontalAlignment.Left;
        var title = new Border { Background = Brushes.Transparent, Child = brand, Padding = new Thickness(23,0,0,0) };
        var caption = Caption.Install(this, title);
        // Let the client paint the Win32 top resize strip as part of the title bar.
        ExtendClientAreaToDecorationsHint = true;
        ExtendClientAreaTitleBarHeightHint = 0;
        caption.Children.Insert(0, Caption.Button(Glyph.FullScreenMaximize, Ui.L("全屏   F11"), ToggleFullScreen));
        caption.Children.Insert(0,ThemeButton());
        titleBar = Row("*,Auto", title, caption);
        titleBar.Height = 44;
        titleBar.Margin = new Thickness(0, 0, 8, 0);
        BuildDock();
        footer = new Grid { ColumnDefinitions = ColumnDefinitions.Parse("*,Auto,*") };
        resources = FooterButton(Glyph.Folder, Ui.L("资源") + "   Ctrl+E", ToggleResources);
        resources.Name = "ResourcesButton";
        resources.Content = new FluentIcons.Avalonia.FluentIcon { Icon = Glyph.Folder, FontSize = 23, Foreground = Accent };
        nav["Resources"] = resources;
        nav["Ranks"] = nav["People"];
        nav["Shows"] = nav["Live"];
        var leftTools = Row("Auto,*", FooterGroup(HorizontalAlignment.Left, resources, Separator(), tasks));
        leftTools.VerticalAlignment = VerticalAlignment.Center;
        footer.Children.Add(leftTools);
        Grid.SetColumn(dock, 1);
        Grid.SetColumn(tools, 2);
        footer.Children.Add(dock);
        footer.Children.Add(tools);
        footer.ColumnSpacing = 7;
        // A top level can be measured at 640 before its first real arrange.
        // Reserve the space available at our 980 DIP minimum on both sides.
        footer.ColumnDefinitions[0].MinWidth = footer.ColumnDefinitions[2].MinWidth = 174;
        footer.Margin = new Thickness(24, 12, 24, 12);
        layout = Rows("Auto,*,Auto", titleBar, host, footer);
        // Outside presses still reach their target. Opening the card never parks the current page.
        layout.AddHandler(PointerPressedEvent, (_, e) => DismissOutside(e.Source as Visual),
            Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        layout.SizeChanged += (_, e) => { EndThemeTransition(); if (e.WidthChanged) FitShell(e.NewSize.Width); };
        lastVisibleState = WindowState;
        PropertyChanged += (_, change) =>
        {
            if (change.Property != WindowStateProperty) return;
            if (WindowState != WindowState.Minimized)
            {
                lastVisibleState = WindowState;
                FitShell(layout.Bounds.Width);
            }
            if (IsVisible && !exiting) SetBackground(WindowState == WindowState.Minimized);
        };
        layout.RowSpacing = 0;
        layout.Background = Background;
        Content = layout;
        ShowPage(s.Home is not (null or "Settings") && nav.ContainsKey(s.Home) ? s.Home : "Live");
        Opened += FirstOpened;
        void FirstOpened(object? sender, EventArgs e)
        {
            Opened -= FirstOpened;
            if (animate) dock.EnableMotion();
            InstallTray();
            SocialUnread.Changed += UpdateCounts;
            SocialUnread.Start();
            if (!StartupProbe.Active) FollowAlerts.Attach(this);
        }
        Closing += Exit;
        Closed += (_, _) =>
        {
            EndThemeTransition();
            FollowAlerts.Detach();
            RemoveTray();
            Account.Changed -= Changed;
            MicListener.Stop();
            ClosePanel(immediate: true);
            account.Stop();
            SocialUnread.Changed -= UpdateCounts;
            SocialUnread.Stop();
            VoicePlayback.Shutdown();
            MediaHub.Shutdown();
            logo.Dispose();
        };
        AddHandler(KeyDownEvent, Shortcut, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, (_,e) => { if (e.Key==Key.F11) holdingFullScreen = false; },
            Avalonia.Interactivity.RoutingStrategies.Tunnel, true);
        Deactivated += (_,_) =>
        {
            holdingFullScreen = false;
            if (footerPanel?.Child is Border { Child: SignInWindow { CanDismissOnDeactivate: true } })
                ClosePanel(immediate: true);
        };
    }

    private static Border Separator() => new() { Width = 1, Height = 18, Background = Skin.Line, Margin = new Thickness(3,0) };

    private static Border FooterGroup(HorizontalAlignment alignment, params Control[] controls)
    {
        var group = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var child in controls) group.Children.Add(child);
        return new Border
        {
            Background = Skin.Surface, CornerRadius = new CornerRadius(25), Padding = new Thickness(4,3),
            BorderThickness = new Thickness(1), BorderBrush = Skin.Line,
            BoxShadow = BoxShadows.Parse("0 3 10 0 #0D645A9D"), Child = group,
            HorizontalAlignment = alignment, VerticalAlignment = VerticalAlignment.Center
        };
    }

    private static Button FooterButton(Glyph glyph, string title, Action click)
    {
        var button = ActionButton("", click);
        button.Classes.Add("footerTool");
        button.Width = button.Height = 40;
        button.Content = new FluentIcons.Avalonia.FluentIcon { Icon = glyph, FontSize = 21 };
        Caption.Describe(button, title);
        return button;
    }

    private Control TransferButton()
    {
        var standard = Ui.L("下载与录制   Ctrl+J");
        var button = tasksButton = FooterButton(Glyph.ArrowDownload, standard, ToggleTasks);
        button.Content=transferGlyph;
        button.Name = "DownloadTasks";
        var count = Badge();
        count.Name = "TransferCount";
        count.Background = Skin.SelectedInk;
        count.BorderBrush = Skin.Surface;
        count.Margin = new Thickness(0,-5,-5,0);
        count.MinWidth = count.Height = 18;
        var label = (TextBlock)count.Child!;
        label.Foreground = Skin.Surface;
        label.TextAlignment = TextAlignment.Center;
        var target = new Grid { Children = { button, count } };
        void Update()
        {
            int active = MediaHub.Transfers.Count(t => t.Active);
            bool busy = active > 0;
            button.Classes.Set("current",busy || panelOwner==button);
            transferGlyph.SetActive(busy);
            count.IsVisible = busy;
            label.Text = active > 99 ? "99+" : active.ToString();
            Caption.Describe(button, !busy ? standard : Appearance.English
                ? $"Downloads and recordings · {active} active   Ctrl+J"
                : $"下载与录制 · {active} 个任务进行中   Ctrl+J");
        }
        target.AttachedToVisualTree += (_, _) => { MediaHub.ActivityChanged += Update; Update(); };
        target.DetachedFromVisualTree += (_, _) => MediaHub.ActivityChanged -= Update;
        return target;
    }

    private void ToggleResources() => ShowPage(CurrentPage == "Resources" ? beforeResources : "Resources");

    internal void ToggleFullScreen()
    {
        if (WindowState == WindowState.FullScreen) WindowState = restoreState;
        else
        {
            restoreState = WindowState == WindowState.Maximized ? WindowState.Maximized : WindowState.Normal;
            WindowState = WindowState.FullScreen;
        }
    }

    private void FitShell(double width)
    {
        bool full = WindowState == WindowState.FullScreen;
        titleBar.IsVisible = !full;
        exitFullScreen.IsVisible = full;
        account.MaxWidth = width < 1080 ? full ? 76 : 116 : full && width < 1160 ? 118 : 148;
        // Same inset as Desktop48.app's --space-page-x. Keep both corner groups
        // on the card grid edges even when the center page is a narrower form.
        double side = Math.Round(Math.Clamp(width / 100, 12, 32));
        double scale = Math.Clamp((width-980)/850, 0, 1);
        host.Margin = new Thickness(side, full ? 20 : Math.Round(5 + 7*scale), side, 0);
        footer.Margin = new Thickness(side, 12, side, Math.Round(12 + 6*scale));
        footer.MaxWidth = 3200;
        if (footerPanel != null) PlacePanel(footerPanel, width);
    }

    private static Border Badge() => new()
    {
        Background = Brush.Parse("#F23868"), BorderBrush = Brushes.White, BorderThickness = new Thickness(1.5),
        CornerRadius = new CornerRadius(10), Padding = new Thickness(4, 0), MinWidth = 19, Height = 19,
        Child = Label("", 10, Brushes.White, true), IsVisible = false, IsHitTestVisible = false,
        VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right
    };

    private void UpdateCounts(int rooms, int messages)
    {
        Display(roomCount, rooms);
        Display(messageCount, messages);
        UpdateTray(rooms);
        static void Display(Border badge, int value)
        {
            badge.IsVisible = value > 0;
            ((TextBlock)badge.Child!).Text = value > 99 ? "99+" : value.ToString();
        }
    }

    private static string DockKey(string key) => key switch { "Ranks" => "People", "Shows" => "Live", _ => key };
    private void BuildDock()
    {
        foreach (var (i, (key, name, icon)) in Routes.Index())
        {
            var button = ActionButton("", () => ShowPage(key));
            button.Classes.Add("dock");
            dock.Add(name, icon, button, key=="Rooms" ? roomCount : key=="Messages" ? messageCount : null);
            string shortcut = key == "Settings" ? "Ctrl+," : key == "People" ? "Ctrl+5" : $"Ctrl+{i+1}";
            ToolTip.SetTip(button, Appearance.English ? $"{name}   {shortcut}   ·   Double-click to scroll to top" : $"{name}   {shortcut}   ·   双击回到顶部");
            AutomationProperties.SetName(button, name);
            button.DoubleTapped += (_, _) => { if (CurrentPage == key) Top(); };
            nav[key] = button;
        }
    }

    private void Shortcut(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && footerPanel != null)
        {
            if (footerPanel.GetVisualDescendants().OfType<ComboBox>().Any(box => box.IsDropDownOpen)) return;
            ClosePanel();
        }
        else if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None &&
                 ActivePage is RoomsView rooms && rooms.DismissChannels())
        {
            e.Handled = true;
            return;
        }
        else if (e.Key == Key.Escape && ActivePage is ResourcesView library && library.DismissPreview())
        {
            e.Handled = true;
            return;
        }
        else if (ActivePage?.Content is SheetPage { IsOpen: true } sheet &&
                 e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            e.Handled = sheet.Dismiss();
            return;
        }
        else if (e.KeyModifiers == KeyModifiers.None && (e.Key == Key.F11 || e.Key == Key.Escape && WindowState == WindowState.FullScreen))
        {
            if (e.Key != Key.F11 || !holdingFullScreen) ToggleFullScreen();
            holdingFullScreen = e.Key==Key.F11;
        }
        else if (e.Key == Key.F5 && ActivePage is ResourcesView files) files.Refresh();
        else if (e.Key == Key.F5 && ActivePage is FeedView feed) feed.Refresh();
        else if (e.Key == Key.Tab && e.KeyModifiers is KeyModifiers.Control or (KeyModifiers.Control | KeyModifiers.Shift))
        {
            int i = Array.FindIndex(Routes, r => r.Key == DockKey(CurrentPage));
            int delta = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? -1 : 1;
            var next = Routes[(i < 0 ? (delta > 0 ? 0 : Routes.Length - 1) : i + delta + Routes.Length) % Routes.Length].Key;
            ShowPage(next);
        }
        else if (e.KeyModifiers != KeyModifiers.Control) return;
        else if (e.Key == Key.D7) ShowPage("Ranks");
        else if (e.Key is Key.D5 or Key.D6) ShowPage("People");
        else if (e.Key == Key.D4) ShowPage("Shows");
        else if (e.Key is >= Key.D1 and <= Key.D3 && e.Key - Key.D1 < Routes.Length - 1)
            ShowPage(Routes[e.Key - Key.D1].Key);
        else if (e.Key == Key.OemComma) ShowPage("Settings");
        else if (e.Key == Key.E) ToggleResources();
        else if (e.Key == Key.J) ToggleTasks();
        else if (e.Key == Key.O) OpenMedia();
        else if (e.Key == Key.Home && ActivePage?.Content is not SheetPage { IsOpen: true }) Top();
        else if (e.Key == Key.F && ActivePage is ResourcesView media) media.FocusSearch();
        else if (e.Key == Key.F && ActivePage is FeedView browser) browser.FocusSearch();
        else return;
        e.Handled = true;
    }

    private void Top()
    {
        if (ActivePage is FeedView feed) feed.ScrollTop();
        else ActivePage?.GetVisualDescendants().OfType<ScrollViewer>()
            .FirstOrDefault(x => x.IsEffectivelyVisible && x.Extent.Height > x.Viewport.Height)?.ScrollToHome();
    }

    private void Changed()
    {
        MicListener.Stop();
        VoicePlayback.Shutdown();
        account.Update();
        host.ForgetRooms();
        pages.Remove("Rooms");
        pages.Remove("Messages");
        if (CurrentPage is "Rooms" or "Messages" or "Settings") Navigate(CurrentPage, replace: true);
    }

    private void PlacePanel(Border panel, double width)
    {
        double right = footer.Margin.Right + Math.Max(0, (width - footer.Margin.Left - footer.Margin.Right - footer.MaxWidth) / 2);
        panel.Margin = panelOwner==tasksButton ? new Thickness(right,6,0,0) : new Thickness(0,6,right,0);
    }

    internal void OpenAccount(bool preview = false)
    {
        if (panelOwner==account && panelDismiss==null) return;
        var page = new SignInWindow(preview && StartupProbe.Active);
        var panel = OpenPanel(account,page,preview || Account.Token.Length>0 ? 360 : 406);
        page.BackRequested += () => { if (footerPanel==panel) ClosePanel(); };
        page.NavigateRequested += key => { if (footerPanel==panel && panelDismiss==null) ShowPage(key); };
        page.FindControl<Button>("AccountClose")?.Focus();
    }

    private void ToggleTasks()
    {
        if (panelOwner==tasksButton && panelDismiss==null) ClosePanel();
        else OpenTasks();
    }

    internal void OpenTasks()
    {
        if (panelOwner==tasksButton && panelDismiss==null) return;
        var page=new TasksPanel();
        var panel=OpenPanel(tasksButton,page,TasksPanel.PanelWidth);
        page.CloseRequested+=()=>{ if (footerPanel==panel) ClosePanel(); };
        page.FindControl<Button>("CloseTasks")?.Focus();
    }

    private Border OpenPanel(Button owner,Control page,double width)
    {
        ClosePanel(immediate:true);
        panelOwner=owner;
        bool left=owner==tasksButton;
        var panel=footerPanel=new Border
        {
            Name=left ? "DownloadsFlyout" : "AccountFlyout",Width=width,MaxHeight=650,
            VerticalAlignment=VerticalAlignment.Bottom,HorizontalAlignment=left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
            CornerRadius=new CornerRadius(21),BorderBrush=Skin.Line,BorderThickness=new Thickness(1),
            Background=Skin.Canvas,ZIndex=20,
            BoxShadow=BoxShadows.Parse("0 10 30 0 #31151B46, 0 3 8 0 #1B151B46"),
            Child=new Border { CornerRadius=new CornerRadius(20),ClipToBounds=true,Child=page }
        };
        PlacePanel(panel,layout.Bounds.Width);
        owner.Classes.Add("current");
        Grid.SetRow(panel,1);
        layout.Children.Add(panel);
        if (IsVisible && animate) Entrance.Animate(panel,left ? -6 : 6,16,0,205,.08f);
        return panel;
    }

    internal void DismissOutside(Visual? source)
    {
        if (ActivePage is RoomsView rooms) rooms.DismissChannelsOutside(source);
        // On wide screens the centered sheet host leaves margins inside the page.
        if (source != null && ActivePage is { Content: SheetPage { IsOpen: true } sheet } page &&
            (source == page || page.IsVisualAncestorOf(source)) && source != sheet && !sheet.IsVisualAncestorOf(source))
            sheet.Close();
        if (footerPanel == null || source == null || source == panelOwner || source == footerPanel ||
            source.GetVisualAncestors().Any(x => x == panelOwner || x == footerPanel)) return;
        ClosePanel();
    }

    private void ClosePanel(bool immediate = false)
    {
        if (footerPanel is not { } panel) return;
        if (panelDismiss != null && !immediate) return;
        panelOwner?.Classes.Set("current",panelOwner==tasksButton && MediaHub.HasActiveTasks);
        if (panel.IsKeyboardFocusWithin) panelOwner?.Focus();
        if (!immediate && animate && IsVisible && Entrance.Leave(panel, 105))
        {
            panel.IsHitTestVisible = false;
            panelDismiss = Avalonia.Threading.DispatcherTimer.RunOnce(() =>
            {
                if (footerPanel == panel) ClosePanel(immediate: true);
            }, TimeSpan.FromMilliseconds(110));
            return;
        }
        panelDismiss?.Dispose();
        panelDismiss = null;
        footerPanel = null;
        panelOwner = null;
        layout.Children.Remove(panel);
        panel.Child = null;
    }

    internal void ShowPage(string key) => Navigate(key);

    private void Navigate(string key, bool replace = false, string? initialRoom = null, int? feedTab=null)
    {
        if (!nav.ContainsKey(key)) return;
        ClosePanel(immediate: true);
        EndThemeTransition();
        if (CurrentPage == key && !replace) return;
        var previous = CurrentPage;
        if (key == "Resources" && previous is not ("" or "Resources"))
            beforeResources = previous;
        if (!pages.TryGetValue(key, out var page))
        {
            page = key switch
            {
                "Rooms" => new RoomsView(false, initialRoom),
                "Messages" => new RoomsView(true),
                "Shows" => new FeedView(true, SwitchFeed),
                "Resources" => new ResourcesView(),
                "People" => new MembersView(ShowRanks),
                "Ranks" => new ElectionsView(ShowDirectory),
                "Settings" => new SettingsView(),
                _ => new FeedView(false, SwitchFeed)
            };
            // Constrain the content, leaving the full background opaque during page transitions.
            if (page.Content is Control body)
                body.MaxWidth = Math.Min(body.MaxWidth, key switch
                {
                    "Live" or "Shows" or "People" or "Resources" => 3200,
                    "Rooms" or "Messages" or "Ranks" => 2240,
                    "Settings" => 1120, _ => double.PositiveInfinity
                });
            if (key != "Settings") pages[key] = page;
        }
        if (feedTab is int tab && page is FeedView target) target.Mode(tab is 1 or 3,tab==4);
        var current = nav[key];
        CurrentPage = key;
        bool inLibrary = current == resources;
        resources.Classes.Set("current", inLibrary);
        Caption.Describe(resources, inLibrary ?
            (Appearance.English ? "Close resources and return   Ctrl+E" : "关闭资源并返回   Ctrl+E") :
            Ui.L("资源") + "   Ctrl+E");
        ((FluentIcons.Avalonia.FluentIcon)resources.Content!).IconVariant = inLibrary
            ? FluentIcons.Common.IconVariant.Filled : FluentIcons.Common.IconVariant.Regular;
        dock.Select(inLibrary ? -1 : Array.FindIndex(Routes,r => r.Key == DockKey(key)));
        if (host.Current?.IsKeyboardFocusWithin == true) current.Focus();
        int direction = DockKey(previous)==DockKey(key)
            ? (key is "Shows" or "Ranks" ? 1 : -1)
            : (Array.FindIndex(Routes,r=>r.Key==DockKey(previous)) < Array.FindIndex(Routes,r=>r.Key==DockKey(key)) ? 1 : -1);
        host.Display(page, direction, animate && IsVisible && !replace && WindowState != WindowState.Minimized,
            previous is "Live" or "Rooms" or "Shows" && !replace);
        if (backgrounded && page is FeedView feed) feed.SetPageActive(false);
    }

    private void SwitchFeed(int index) => Navigate(index is 2 or 3 ? "Shows" : "Live",feedTab:index);

    private void ShowRanks(RecordYear? result)
    {
        ShowPage("Ranks");
        if (result != null) ((ElectionsView)pages["Ranks"]).GoTo(result);
    }

    private void ShowDirectory(long userId)
    {
        ShowPage("People");
        if (userId > 0) ((MembersView)pages["People"]).ShowProfile(userId);
    }

    internal void OpenReplays(string id, string name)
    {
        ShowPage("Live");
        ((FeedView)pages["Live"]).OpenReplays(id, name);
    }

    internal void OpenRoom(string userId)
    {
        if (!pages.ContainsKey("Rooms"))
        {
            Navigate("Rooms", initialRoom: userId);
            return;
        }
        ShowPage("Rooms");
        ((RoomsView)pages["Rooms"]).SelectMember(userId);
    }

    public static async void OpenMedia()
    {
        try
        {
            var files = await AppState.Main.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Ui.L("选择本地音视频"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Ui.L("媒体文件")) { Patterns = ["*.mp4","*.mp3","*.m4a","*.flv","*.mkv","*.ts","*.mov","*.flac","*.wav","*.avi","*.webm"] }, FilePickerFileTypes.All]
            });
            if (files.FirstOrDefault()?.TryGetLocalPath() is { } file) MediaHub.PlayLocal(file);
        }
        catch (Exception e) { AppState.Notify(e.Message); }
    }

    private async void Exit(object? sender, WindowClosingEventArgs e)
    {
        if (confirming)
        {
            e.Cancel = true;
            RestoreWindow();
            return;
        }
        var action = exiting ? CloseAction.Exit : DecideClose(e.CloseReason, trayExitRequested, tray != null,
            AppState.Settings.TrayOnClose, MediaHub.HasPendingTasks);
        if (action == CloseAction.Hide)
        {
            e.Cancel = true;
            ClosePanel(immediate: true);
            SetBackground(true);
            Hide();
            return;
        }
        if (action == CloseAction.Confirm)
        {
            e.Cancel = true;
            confirming = true;
            try
            {
                RestoreWindow();
                exiting = await AppState.Dialog(Ui.L("退出会清除未完成和已暂停的下载，并保存已录制的内容。确认退出吗？"), true);
            }
            finally { confirming = false; }
            if (exiting) Close();
            return;
        }
        exiting = true;
        if (WindowState == WindowState.Normal)
        {
            AppState.Settings.Width = Bounds.Width;
            AppState.Settings.Height = Bounds.Height;
        }
        if (WindowState != WindowState.Minimized)
            AppState.Settings.Maximized = (WindowState == WindowState.FullScreen ? restoreState : WindowState) == WindowState.Maximized;
        AppState.Save();
    }
}



