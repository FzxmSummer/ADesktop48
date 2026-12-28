using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

public sealed partial class SettingsView
{
    private const string SourceRevision = "d87dd960127ea8ee2646e3103f56f0c97f4159dc";
    private static string Text(string chinese, string english) => Appearance.English ? english : chinese;
    private static string AppVersion => typeof(App).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion.Split('+')[0] ?? typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";

    // Decode each embedded icon once at twice the displayed size.
    private static readonly Dictionary<string, Bitmap> Icons = new();
    private static Image AboutImage(string asset, int size=38)
    {
        if (!Icons.TryGetValue(asset, out var bitmap))
        {
            using var stream = AssetLoader.Open(new Uri($"avares://ADesktop48/Assets/{asset}.png"));
            Icons[asset] = bitmap = Bitmap.DecodeToWidth(stream, size*2);
        }
        return new Image { Width=size, Height=size, Source=bitmap };
    }

    private static StackPanel SettingsBlock(string title, Control body)
    {
        var heading = Label(title, 14, Muted, true);
        heading.Margin = new Thickness(4, 0);
        return new StackPanel { Spacing = 8, Children = { heading, body } };
    }

    private static Border TagLabel(string title) => new()
    {
        Child = Label(title, 12, Skin.SelectedInk, true), CornerRadius = new CornerRadius(12),
        Padding = new Thickness(10, 4), Background = Soft, VerticalAlignment = VerticalAlignment.Center
    };

    private Grid SettingsLayout(StackPanel preferences)
    {
        var page = new ScrollViewer { Name = "PreferencesScroll", Content = preferences,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var navigation=SectionNavigation(preferences,page);
        var general=Row("Auto,*",navigation,page);
        general.ColumnSpacing=13;
        var about = new ScrollViewer { Name = "AboutScroll", IsVisible = false,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var options = new Button { Name = "PreferencesTab" };
        var details = new Button { Name = "AboutTab" };
        var preferencesLabel = Text("偏好设置", "Preferences");
        var aboutLabel = Text("关于 ADesktop48", "About ADesktop48");
        options.Click += (_, _) => Show(false);
        details.Click += (_, _) => Show(true);
        AutomationProperties.SetName(options, preferencesLabel);
        AutomationProperties.SetName(details, aboutLabel);
        AutomationProperties.SetLiveSetting(info, AutomationLiveSetting.Polite);
        var badge = TagLabel("Native AOT");
        badge.Name = "ActiveModeBadge";
        var chooser = new Border
        {
            CornerRadius = new CornerRadius(15), Background = Skin.Surface, BorderBrush = DividerBrush,
            BorderThickness = new Thickness(1), Padding = new Thickness(4),
            Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { options, details } }
        };
        var header = Row("Auto,Auto,*,Auto", Label(Ui.L("设置"), 22, Ink, true), badge, info, chooser);
        header.ColumnSpacing = 14;
        header.Margin = new Thickness(3, 0, 12, 0);
        void Show(bool selected)
        {
            if (selected) about.Content ??= BuildAbout();
            general.IsVisible=page.IsVisible = !selected;
            about.IsVisible = selected;
            SetTab(options, preferencesLabel, Glyph.Options, !selected);
            SetTab(details, aboutLabel, Glyph.Info, selected);
        }
        static void SetTab(Button tab, string title, Glyph icon, bool active)
        {
            var ink = active ? Skin.SelectedInk : Muted;
            tab.Classes.Set("active", active);
            tab.Background = active ? Soft : Brushes.Transparent;
            tab.BorderThickness = new Thickness(0);
            tab.Content = Row("Auto,Auto", Symbol(icon, 17, ink, active), Label(title, 13, ink, active));
            tab.Padding = new Thickness(14, 8);
        }
        Show(false);
        var root = Rows("Auto,*", header, new Grid { Children = { general, about } });
        root.RowSpacing = 14;
        root.MaxWidth = 1120;
        return root;
    }

    private Control BuildAbout()
    {
        var runtime = $".NET {Environment.Version.Major}" + (RuntimeFeature.IsDynamicCodeSupported ? "" : " Native AOT");
        var title = Row("Auto,Auto", Label(Text("关于本应用","About this app"),15,Ink,true), Label("ADesktop48",15,Skin.SelectedInk,true));
        var intro = Column(title,Label($"Windows x64   ·   Avalonia   ·   {runtime}",12,Muted));
        var chevron=Symbol(Glyph.ChevronUp,17,Muted);
        var summary = new Button
        {
            Name="AboutSummary", Background=Brushes.Transparent, BorderThickness=default,
            Padding=new Thickness(0,0,0,2), HorizontalAlignment=HorizontalAlignment.Stretch,
            HorizontalContentAlignment=HorizontalAlignment.Stretch,
            Content=Row("Auto,*,Auto,Auto", AboutImage("icon",44), intro, TagLabel("v"+AppVersion), chevron)
        };
        AutomationProperties.SetName(summary,Text("展开或收起关于本应用","Toggle app information"));
        var sites = new Grid
        {
            Name="AboutSites", ColumnDefinitions=ColumnDefinitions.Parse("*,*,*,*"),
            RowDefinitions=RowDefinitions.Parse("Auto,Auto,Auto"), RowSpacing=11, ColumnSpacing=12
        };
        void Site(string name,string host,Control mark)
        {
            var line=Row("Auto,*",mark,Column(Label(name,13,Ink,true),Label(host,11,Muted)));
            line.ColumnSpacing=11;
            var card=PanelCard(line,10);
            card.Padding=new Thickness(12,10);
            card.CornerRadius=new CornerRadius(12);
            Grid.SetColumn(card,sites.Children.Count%4);
            Grid.SetRow(card,sites.Children.Count/4);
            sites.Children.Add(card);
        }
        Site(Text("SNH48 官方网站","SNH48 website"),"www.snh48.com",BadgeIcon("#82CFF7","SNH"));
        Site(Text("SNH48 官方直播","SNH48 live"),"live.48.cn",BadgeIcon("#7159DE","Live"));
        Site(Text("口袋48 APP","Pocket48"),"h5.48.cn",BadgeImage("about-pocket"));
        Site(Text("塞纳河48 APP","CKG48 app"),"www.ckg48.cn",BadgeImage("about-ckg"));
        Site(Text("新浪微博","Weibo"),"weibo.com",BadgeIcon("#E6162D",path:AboutIcons.Weibo));
        Site(Text("哔哩哔哩","Bilibili"),"space.bilibili.com",BadgeIcon("#00A1D6",path:AboutIcons.Bilibili));
        Site("YouTube","www.youtube.com",BadgeIcon("#F4151F",path:AboutIcons.YouTube));
        Site("Desktop48","48.v2ing.com",BadgeImage("about-desktop48"));
        Site(Text("GitHub 仓库","GitHub repository"),"github.com",BadgeIcon("#24292F",path:AboutIcons.GitHub));
        var legal=Row("*,*",
            Statement(Text("版权声明","Copyright"),Text(
                "成员资料与媒体来自 SNH48 官方网站、口袋48 等平台。商标、肖像、音视频及其他内容的权利归 SNH48 Group、上海丝芭文化传媒集团有限公司及相关权利人所有。",
                "Profiles and media come from SNH48, Pocket48 and other platforms. Trademarks, likenesses and media belong to SNH48 Group, its operator and other rights holders.")),
            Statement(Text("免责声明","Disclaimer"),Text(
                "本应用用于个人浏览。展示内容不代表获得转载或商业使用授权。请遵守当地法律及平台条款，在保存、分享或使用媒体前确认授权范围。",
                "For personal viewing. Display does not grant redistribution or commercial rights. Check the permissions, platform terms and applicable laws before saving or sharing media.")));
        legal.ColumnSpacing=12;
        var projects=Row("*,*,*,*",
            Attribution("Jarvay/desktop48",Text("参考项目","Original Vue 2 project")),
            Attribution("yk1z/yaya_msg",Text("房间消息","Room messages")),
            Attribution("48archive",Text("总选资料","Election data")),
            Attribution("mirtu-ko/Desktop48.app",Text("上游项目","Upstream project")));
        projects.ColumnSpacing=12;
        var original = new SelectableTextBlock
        {
            Name = "OriginalLicense", Foreground = Ink, FontSize = 13, LineHeight = 21,
            TextWrapping = TextWrapping.Wrap, IsVisible = false, Margin = new Thickness(0, 8)
        };
        void ToggleLicense()
        {
            if (!original.IsVisible)
            {
                try
                {
                    var file = new FileInfo(Path.Combine(AppContext.BaseDirectory, "LICENSE.txt"));
                    if (!file.Exists || file.Length is 0 or > 16384) throw new IOException();
                    original.Text = File.ReadAllText(file.FullName).Trim();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    original.Text = Text("找不到随附的 LICENSE.txt，请查看原版仓库。", "Bundled LICENSE.txt is unavailable. See the upstream repository.");
                }
            }
            original.IsVisible = !original.IsVisible;
            if (original.IsVisible) Dispatcher.UIThread.Post(() => original.BringIntoView(), DispatcherPriority.Loaded);
        }
        var openMit = Tool(Glyph.DocumentText, Text("MIT 许可原文", "MIT license"), ToggleLicense, true);
        openMit.Name = "ShowOriginalLicense";
        var credits=Row("*,Auto", Column(Label("FzxmSummer/Desktop48.app",14,Ink,true),
            Note(Text("原版作者 Zack   ·   参考版本 0.3.6","Original by Zack   ·   Reference 0.3.6")+
                "   ·   "+SourceRevision[..8]+"   ·   Copyright (c) 2026 Zack")), openMit);
        var notices = Tool(Glyph.OpenFolder, Text("许可文件", "Notices"), OpenNotices, true);
        notices.Name = "BundledNotices";
        var thirdParty = Row("*,Auto", Column(Label(Text("第三方组件", "Third-party components"), 15, Ink, true),
            Note(".NET, Avalonia, FluentIcons, QRCoder, SkiaSharp, HarfBuzzSharp, MicroCom  ·  MIT"),
            Note("LibVLC, LibVLCSharp  ·  LGPL-2.1-or-later"),
            Note("FFmpeg, FFprobe 9.1 Essentials  ·  GPL v3"),
            Note(Text("ANGLE、WebView2 及其他依赖的条款见随附许可文件。",
                "See the bundled terms for ANGLE, WebView2 and other dependencies."))), notices);
        var details=new StackPanel
        {
            Spacing=13, Children=
            {
                new Border { Height=1, Background=DividerBrush },
                SectionTitle(Text("相关链接","Related sites")),sites,legal,
                SectionTitle(Text("参考项目致谢","Project credits")),projects,
                credits, original, new Border { Height=1, Background=DividerBrush },thirdParty
            }
        };
        summary.Click+=(_,_) =>
        {
            details.IsVisible=!details.IsVisible;
            chevron.Icon=details.IsVisible ? Glyph.ChevronUp : Glyph.ChevronDown;
        };
        var card=PanelCard(new StackPanel { Spacing=13, Children={summary,details} },19);
        card.CornerRadius=new CornerRadius(17);
        card.Margin=new Thickness(0,0,12,16);
        return card;
    }

    private static TextBlock Note(string value) => new()
    {
        Text = value, Foreground = Muted, FontSize = 13, TextWrapping = TextWrapping.Wrap, LineHeight = 21
    };

    private static Grid SectionTitle(string title) =>
        Row("Auto,*",Label(title,12,Muted,true),new Border { Height=1, Background=DividerBrush });

    private static Border Statement(string title,string text)
    {
        var heading=Row("Auto,*",new Border { Width=3,Height=13,CornerRadius=new CornerRadius(2),Background=Accent },
            Label(title,13,Ink,true));
        var copy=Note(text);
        copy.FontSize=12;
        copy.Foreground=Skin.Ink;
        var body=Column(heading,copy);
        body.Spacing=6;
        body.VerticalAlignment=VerticalAlignment.Top;
        var card=PanelCard(body,14);
        card.Background=Skin.Hover;
        return card;
    }

    private static Border BadgeImage(string asset) => new()
    {
        Width=38, Height=38, CornerRadius=new CornerRadius(10), ClipToBounds=true,
        Child=AboutImage(asset)
    };

    private static Border BadgeIcon(string color,string? text=null,string? path=null)
    {
        var baseColor=Color.Parse(color);
        byte Lift(byte value) => (byte)(value+(255-value)*.25);
        var top=Color.FromRgb(Lift(baseColor.R),Lift(baseColor.G),Lift(baseColor.B));
        Control glyph = path==null
            ? new TextBlock { Text=text, FontWeight=FontWeight.Bold, FontSize=11, Foreground=Brushes.White }
            : new Avalonia.Controls.Shapes.Path
            {
                Data=Geometry.Parse(path), Fill=Brushes.White, Stretch=Stretch.Uniform, Width=22, Height=22
            };
        glyph.HorizontalAlignment=HorizontalAlignment.Center;
        glyph.VerticalAlignment=VerticalAlignment.Center;
        return new Border
        {
            Width=38, Height=38, CornerRadius=new CornerRadius(10), Child=glyph,
            Background=new LinearGradientBrush
            {
                StartPoint=RelativePoint.TopLeft, EndPoint=RelativePoint.BottomRight,
                GradientStops=[new GradientStop(top,0),new GradientStop(baseColor,1)]
            }
        };
    }

    private static Border Attribution(string title,string role)
    {
        var card=PanelCard(Column(Label(title,13,Ink,true),Label(role,12,Muted)),11);
        card.CornerRadius=new CornerRadius(12);
        return card;
    }

    private async void OpenNotices()
    {
        if (StartupProbe.Active || TopLevel.GetTopLevel(this) is not { } top) return;
        try
        {
            var folder = Path.Combine(AppContext.BaseDirectory, "licenses");
            using var item = await top.StorageProvider.TryGetFolderFromPathAsync(new Uri(folder));
            if (item != null && await top.Launcher.LaunchFileAsync(item)) return;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { }
        info.Text = Text("无法打开程序目录下的 licenses 文件夹。", "Cannot open the licenses folder in the application directory.");
    }
}
