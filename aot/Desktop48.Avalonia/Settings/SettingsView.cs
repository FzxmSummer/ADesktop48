using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Desktop48.Media;
using Desktop48.Members;
using Desktop48.Social;
using Glyph = FluentIcons.Common.Icon;
using static Desktop48.Members.DirectoryUi;

namespace Desktop48;

public sealed partial class SettingsView : UserControl
{
    private readonly TextBlock info = Label("", 13, Muted);
    private readonly TextBlock account = Label("", 13, Muted);
    private readonly TextBlock path = Label(AppState.DownloadFolder, 13, Muted);
    private readonly TextBlock cache = Label("", 13, Muted);
    private readonly Button clear;
    private static Task<long>? inspection;
    private static long? cachedBytes;
    private static long measuredAt;
    private int visit;

    public SettingsView()
    {
        var settings = AppState.Settings;
        var body = new StackPanel { Spacing = 18, Margin = new Thickness(0, 0, 12, 16) };
        var login = ActionButton(Ui.L("账号管理"), AppState.SignIn);
        login.Classes.Add("primary");
        (string Key, string Title)[] pages =
        [
            ("Live", Ui.L("直播")), ("Rooms", Ui.L("房间")), ("Messages", Ui.L("消息")),
            ("Shows", Ui.L("直播")+" / "+Ui.L("公演")), ("Resources", Ui.L("资源")),
            ("People", Ui.L("成员"))
        ];
        var home = new ComboBox { Name = "StartupPage", Width = 205 };
        var homeHint = Label("", 13, Muted);
        homeHint.TextWrapping = TextWrapping.Wrap;
        var homeDescription = Ui.L("下次启动时直接打开所选页面");
        home.ItemsSource = pages.Select(p => p.Title).ToArray();
        home.SelectedIndex = Math.Max(0,Array.FindIndex(pages,p => p.Key == settings.Home));
        homeHint.Text = homeDescription;
        home.SelectionChanged += SelectHome;
        void SelectHome(object? sender, SelectionChangedEventArgs e)
        {
            if (home.SelectedIndex < 0 || home.SelectedIndex >= home.ItemCount) return;
            settings.Home = pages[home.SelectedIndex].Key;
            homeHint.Text = homeDescription;
            Save();
        }
        var refresh = new CheckBox { Content = Ui.L("自动刷新"), IsChecked = settings.AutoRefresh };
        var compact = new CheckBox { Content = Ui.L("紧凑布局"), IsChecked = settings.Compact };
        refresh.Click += (_, _) => { settings.AutoRefresh = refresh.IsChecked == true; Save(); };
        compact.Click += (_, _) => { settings.Compact = compact.IsChecked == true; Save(); };
        var gpu = new CheckBox { Content = Ui.L("GPU 加速"), IsChecked = File.Exists(Program.AccelerationFile) };
        gpu.Click += (_,_) =>
        {
            try
            {
                if (gpu.IsChecked == true) File.WriteAllText(Program.AccelerationFile, "1");
                else File.Delete(Program.AccelerationFile);
                info.Text = Ui.L("界面渲染设置将在重启后生效");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                gpu.IsChecked = File.Exists(Program.AccelerationFile);
                info.Text = Ui.L("无法保存渲染设置");
            }
        };
        body.Children.Add(SettingsBlock(Text("界面与启动", "Appearance and startup"),
            AppearanceOptions(Section(Glyph.Home, Ui.L("启动页面"), homeHint, home))));
        body.Children.Add(SettingsBlock(Text("账号与互动", "Account and interactions"), Group(
            Section(Glyph.PersonCircle, Ui.L("口袋48 账号"), account, login), GiftSendingOptions())));
        body.Children.Add(SettingsBlock(Text("直播与性能", "Live and performance"), Group(
            CommentOptions(),
            StageSourceOptions(),
            Section(Glyph.Live, Ui.L("直播列表"), Label(Text("前台每 45 秒刷新，无人开播时每 120 秒检查一次。", "Refresh every 45 seconds in the foreground, or 120 seconds when idle."), 13, Muted), refresh, compact),
            Section(Glyph.Desktop, Ui.L("界面渲染"), Label(Ui.L("默认降低启动开销。高分屏可开启 GPU 加速，重启后生效，不影响视频解码。"), 13, Muted), gpu))));

        body.Children.Add(SettingsBlock(Text("关注提醒", "Follow alerts"), AlertOptions()));
        clear = Tool(Glyph.Delete, Ui.L("清理缓存"), () => InspectCache(true), true);
        ToolTip.SetTip(path, AppState.DownloadFolder);
        var data = Tool(Glyph.OpenFolder, Ui.L("本地数据"), () => AppState.OpenFolder(AppState.DataFolder), true);
        body.Children.Add(SettingsBlock(Text("下载与本机文件", "Downloads and local files"), Group(
            Section(Glyph.Folder, Ui.L("下载与录制"), path,
                ActionButton(Ui.L("打开目录"), () => AppState.OpenFolder(AppState.DownloadFolder)),
                ActionButton(Ui.L("更改目录"), ChooseFolder), ActionButton(Ui.L("查看任务"), MediaHub.ShowTasks)),
            ArchiveOptions(),
            FfmpegOptions(),
            Section(Glyph.ImageStack, Ui.L("缩略图缓存"), Label(Ui.L("清理后保留账号、收藏和下载文件"), 13, Muted), cache, clear),
            Section(Glyph.Desktop, Ui.L("本地数据"), Label(Text("访问应用数据目录或播放本地文件。", "Open the app data folder or play a local file."), 13, Muted),
                ActionButton(Ui.L("打开本地媒体"), MainWindow.OpenMedia), data))));
        Content = SettingsLayout(body);
        AttachedToVisualTree += (_, _) =>
        {
            visit++;
            Account.Changed += UpdateAccount;
            UpdateAccount();
            InspectCache(false);
        };
        DetachedFromVisualTree += (_, _) => { visit++; Account.Changed -= UpdateAccount; };
    }

    private Control FfmpegOptions()
    {
        bool installed = FfmpegTools.Installed;
        var hint = Label(installed
            ? Text("已内置 FFmpeg 和 FFprobe 9.1", "FFmpeg and FFprobe 9.1 included")
            : Text("组件缺失或不完整，请重新安装应用", "Missing or incomplete tools. Reinstall the app."),13,Muted);
        hint.Name = "BundledFfmpeg";
        var open = ActionButton(Ui.L("打开目录"), () =>
        {
            if (!StartupProbe.Active && Directory.Exists(FfmpegTools.Folder)) AppState.OpenFolder(FfmpegTools.Folder);
        });
        open.IsVisible = installed;
        return Section(Glyph.VideoClip, "FFmpeg", hint, open);
    }

    private Control CommentOptions()
    {
        var live = new CheckBox { Name = "ShowLiveComments", Content = Ui.L("直播") };
        var replay = new CheckBox { Name = "ShowReplayComments", Content = Ui.L("回放") };
        var hint = Label(Text("与播放器的 D 键同步。直播需互动权限，回放需有弹幕记录。",
            "Synced with D in the player. Live needs chat access. Replays need a comment file."), 13, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        bool syncing = false;
        void Sync()
        {
            syncing = true;
            live.IsChecked = PlayerSettings.Current.LiveComments;
            replay.IsChecked = PlayerSettings.Current.ReplayComments;
            syncing = false;
        }
        void Change(CheckBox box)
        {
            if (syncing) return;
            info.Text = PlayerSettings.SetComments(box == live, box.IsChecked == true)
                ? Ui.L("偏好设置已保存") : Ui.L("无法写入设置，请检查数据目录权限。");
        }
        Sync();
        live.AttachedToVisualTree += (_, _) => { PlayerSettings.CommentVisibilityChanged += Sync; Sync(); };
        live.DetachedFromVisualTree += (_, _) => PlayerSettings.CommentVisibilityChanged -= Sync;
        live.IsCheckedChanged += (_, _) => Change(live);
        replay.IsCheckedChanged += (_, _) => Change(replay);
        return Section(Glyph.ChatSettings, Text("显示弹幕", "Show comments"), hint, live, replay);
    }

    private Control GiftSendingOptions()
    {
        var description = Appearance.English
            ? "Off by default. Each gift requires confirmation. Gift effects and Q&A are separate."
            : "默认关闭。每次送礼仍需确认，礼物特效和翻牌不受影响。";
        var hint = Label(description, 13, Muted);
        hint.TextWrapping = TextWrapping.Wrap;
        var allow = new CheckBox
        {
            Name = "AllowGiftSending", Content = PlayerSettings.GiftSendingLabel,
            IsChecked = PlayerSettings.Current.AllowGiftSending
        };
        void Sync() => allow.IsChecked = PlayerSettings.Current.AllowGiftSending;
        allow.AttachedToVisualTree += (_, _) => { PlayerSettings.GiftSendingChanged += Sync; Sync(); };
        allow.DetachedFromVisualTree += (_, _) => PlayerSettings.GiftSendingChanged -= Sync;
        allow.IsCheckedChanged += (_, _) =>
        {
            bool requested = allow.IsChecked == true;
            if (requested == PlayerSettings.Current.AllowGiftSending) return;
            if (PlayerSettings.SetGiftSending(requested))
            {
                hint.Text = description;
                hint.Foreground = Muted;
                info.Text = Ui.L("偏好设置已保存");
                return;
            }
            Sync();
            hint.Foreground = Skin.Risk;
            info.Text = Ui.L("无法写入设置，请检查数据目录权限。");
            hint.Text = requested ? info.Text : Appearance.English
                ? "Gift sending is off for this session. Could not save the change. Check folder permissions."
                : "本次使用已关闭送礼，设置未能保存。请检查数据目录权限。";
        };
        return Section(Glyph.Gift, Appearance.English ? "Live and room gifts" : "直播与房间送礼", hint, allow);
    }

    private Control AppearanceOptions(Control startupPage)
    {
        var languages = new ComboBox
        {
            Width = 205, ItemsSource = new[] { "简体中文", "English" }, SelectedIndex = Appearance.NextEnglish ? 1 : 0
        };
        var names = Appearance.FontNames();
        int FontIndex() => Math.Max(0, Array.FindIndex(names,
            name => string.Equals(name, Appearance.Font.Name, StringComparison.OrdinalIgnoreCase)));
        var fonts = new ComboBox
        {
            Width = 205, ItemsSource = names, SelectedIndex = FontIndex(),
            ItemsPanel = new Avalonia.Controls.Templates.FuncTemplate<Panel?>(() => new VirtualizingStackPanel())
        };
        var languageHint = Label("", 13, Muted);
        void DescribeLanguage() => languageHint.Text = Appearance.English != Appearance.NextEnglish
            ? Ui.L("语言已保存，重启软件后生效。")
            : Ui.L("重启软件后生效。切换语言不会修改登录设置。");
        DescribeLanguage();
        var reverting = false;
        void ApplySelection(ComboBox field, Func<bool> save, Func<int> restore)
        {
            if (reverting || field.SelectedIndex < 0) return;
            if (save())
            {
                DescribeLanguage();
                info.Text = field == languages && Appearance.English != Appearance.NextEnglish
                    ? Ui.L("重启软件后生效") : Ui.L("偏好设置已保存");
                return;
            }
            reverting = true;
            try { field.SelectedIndex = restore(); }
            finally { reverting = false; }
            info.Text = Ui.L("无法写入设置，请检查数据目录权限。");
        }
        languages.SelectionChanged += (_, _) => ApplySelection(languages,
            () => Appearance.SetLanguage(languages.SelectedIndex == 1), () => Appearance.NextEnglish ? 1 : 0);
        fonts.SelectionChanged += (_, _) => ApplySelection(fonts,
            () => Appearance.SetFont(names[fonts.SelectedIndex]), FontIndex);
        var tray = new CheckBox
        {
            Name = "TrayOnClose", IsChecked = AppState.Settings.TrayOnClose,
            Content = Text("关闭时收起到托盘", "Close to tray")
        };
        tray.Click += (_, _) =>
        {
            bool previous = AppState.Settings.TrayOnClose;
            AppState.Settings.TrayOnClose = tray.IsChecked == true;
            if (AppState.Save()) info.Text = Ui.L("偏好设置已保存");
            else
            {
                tray.IsChecked = AppState.Settings.TrayOnClose = previous;
                info.Text = Ui.L("无法写入设置，请检查数据目录权限。");
            }
        };
        var trayHint = Label(Text("单击托盘图标恢复窗口，右键选择「退出」结束程序。",
            "Click the tray icon to restore the window. Right-click and select Exit to quit."), 13, Muted);
        trayHint.TextWrapping = TextWrapping.Wrap;
        return Group(
            startupPage,
            Section(Glyph.Desktop, Text("系统托盘", "System tray"), trayHint, tray),
            Section(Glyph.Translate, Ui.L("界面语言"), languageHint, languages),
            Section(Glyph.TextFont, Ui.L("界面字体"), Label(Ui.L("立即生效，默认使用微软雅黑。"), 13, Muted), fonts));
    }

    private void UpdateAccount() => account.Text = Account.Name.Length > 0 ? Account.Name : Ui.L("访客模式");

    private void Save() => info.Text = AppState.Save() ? Ui.L("偏好设置已保存") : Ui.L("无法写入设置，请检查数据目录权限。");

    private static Border Group(params Control[] sections)
    {
        var stack = new StackPanel { Spacing = 13 };
        foreach (var section in sections)
        {
            if (stack.Children.Count > 0)
                stack.Children.Add(new Border { Height = 1, Background = DividerBrush, Margin = new Thickness(49, 0, 0, 0) });
            stack.Children.Add(section);
        }
        return PanelCard(stack, 18);
    }

    private static Grid Section(Glyph icon, string name, TextBlock hint, params Control[] buttons)
    {
        // Long paths, translated hints and larger system fonts should never push controls off-screen.
        hint.TextWrapping = TextWrapping.Wrap;
        hint.MaxLines = 3;
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        foreach (var element in buttons) actions.Children.Add(element);
        var label = Column(Label(name, 15, Ink, true), hint);
        label.Spacing = 4;
        var row = Row("Auto,*,Auto", Roundel(icon, 38), label, actions);
        row.ColumnSpacing = 13;
        return row;
    }

    private async void ChooseFolder()
    {
        var top = TopLevel.GetTopLevel(this);
        if (top == null) return;
        var request = visit;
        try
        {
            var selected = await top.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
                { Title = Ui.L("选择下载与录制目录"), AllowMultiple = false });
            if (selected.Count == 0) return;
            using var folder = selected[0];
            if (request != visit) return;
            if (folder.TryGetLocalPath() is not { Length: > 0 } local)
            {
                info.Text = Ui.L("请选择本机可访问的目录。");
                return;
            }
            path.Text = AppState.Settings.Downloads = local;
            ToolTip.SetTip(path, local);
            Save();
        }
        catch (Exception e) { if (request == visit) info.Text = Ui.L("无法更改下载目录。") + e.Message; }
    }

    private async void InspectCache(bool remove)
    {
        var request = visit;
        clear.IsEnabled = false;
        try
        {
            if (remove || cachedBytes == null || Environment.TickCount64 - measuredAt > 30_000)
            {
                cache.Text = remove ? Ui.L("清理中…") : Ui.L("计算中…");
                var pending = inspection ??= Images.TrimAsync(remove);
                try
                {
                    cachedBytes = await pending;
                    measuredAt = Environment.TickCount64;
                }
                finally { if (inspection == pending) inspection = null; }
            }
            if (request != visit) return;
            cache.Text = $"{cachedBytes / 1048576d:F1} MB";
            if (remove) info.Text = Ui.L("图片缓存已清理");
        }
        catch (Exception) { if (request == visit) cache.Text = Ui.L("缓存不可用"); }
        finally { if (request == visit) clear.IsEnabled = true; }
    }
}

