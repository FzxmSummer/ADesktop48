using System.Globalization;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Threading;
using Desktop48.Social;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

// One unowned, non-activating window. Closing it releases its avatar and timer.
internal sealed class FollowBubble : Window
{
    [DllImport("shell32.dll")]
    private static extern int SHQueryUserNotificationState(out int state);
    [DllImport("winmm.dll", EntryPoint="PlaySoundW", ExactSpelling=true, CharSet=CharSet.Unicode)]
    private static extern bool PlaySound(string alias, IntPtr module, uint flags);

    internal static bool Quiet() => Media.MediaHub.Fullscreen || OperatingSystem.IsWindows() &&
        SHQueryUserNotificationState(out int state) == 0 && state != 5;

    private readonly MainWindow main;
    private readonly DispatcherTimer expiry = new() { Interval = TimeSpan.FromSeconds(8) };
    internal FollowNotice Notice { get; }
    private bool closing;

    internal static FollowNotice Sample() => new("demo",Appearance.English ? "Lin" : "林晚晴","",
        new Broadcast("sample",Appearance.English ? "A little evening chat" : "晚风里聊聊天","","demo","","","","",0,false,true,false,false,""),Demo:true);

    internal FollowBubble(MainWindow owner, FollowNotice notice, Action<FollowNotice,bool> open)
    {
        main = owner;
        Notice = notice;
        Title = "ADesktop48";
        Width = 352;
        Height = 106;
        CanResize = ShowActivated = ShowInTaskbar = false;
        WindowDecorations = WindowDecorations.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Background = Brushes.Transparent;
        TransparencyLevelHint = [WindowTransparencyLevel.Transparent];
        Topmost = true;
        Content = Card(notice, room =>
        {
            if (closing) return;
            Close();
            open(notice,room);
        },Close);
        expiry.Tick += (_,_) => Dismiss();
        PointerEntered += (_,_) => expiry.Stop();
        PointerExited += (_,_) => { if (!closing) expiry.Start(); };
        Closed += (_,_) => { closing=true; expiry.Stop(); };
        Opened += (_,_) =>
        {
            Place();
            if (MainWindow.MotionAllowed()) Entrance.Animate((Control)Content!,0,5,0,185,.48f);
            if (!IsPointerOver) expiry.Start();
        };
    }

    private void Place()
    {
        var screen = (main.IsVisible && main.WindowState != WindowState.Minimized ? Screens.ScreenFromWindow(main) : null)
            ?? Screens.Primary;
        if (screen == null) return;
        var area = screen.WorkingArea;
        Position = new PixelPoint(area.Right-(int)Math.Round((Width+8)*screen.Scaling),
            area.Bottom-(int)Math.Round((Height+6)*screen.Scaling));
    }

    internal void Display(bool sound)
    {
        Place();
        Show();
        // Respect the user's Windows sound scheme. No fallback beep for an absent alias.
        if (sound && OperatingSystem.IsWindows() && !Quiet())
            PlaySound("SystemNotification",IntPtr.Zero,0x10000 | 0x1 | 0x2 | 0x10);
    }

    private void Dismiss()
    {
        expiry.Stop();
        if (closing) return;
        closing = true;
        if (!MainWindow.MotionAllowed()) { Close(); return; }
        Opacity = 1;
        var target = (Control)Content!;
        target.Transitions = [new Avalonia.Animation.DoubleTransition
            { Property=OpacityProperty, Duration=TimeSpan.FromMilliseconds(140) }];
        target.Opacity=0;
        DispatcherTimer.RunOnce(Close,TimeSpan.FromMilliseconds(155));
    }

    internal static Border Card(FollowNotice notice, Action<bool> open, Action dismiss)
    {
        bool en=Appearance.English, mic=notice.Live == null, radio=notice.Live?.Radio==true;
        string title = mic ? (en ? "On mic" : "房间上麦") :
            radio ? (en ? "Radio" : "电台开播") : (en ? "Live" : "开始直播");
        string hint = mic ? (MicListener.Running ? (en ? "Open room" : "点击进入房间") :
            (en ? "Listen in the room" : "点击收听房间语音")) : notice.Live!.Title;
        var tint = Brush.Parse(mic ? "#25978B" : radio ? "#8978CA" : "#D47889");
        var name = string.IsNullOrWhiteSpace(notice.Name) ? "ADesktop48" : notice.Name;
        var head = Row("*,Auto,Auto",Label(name,14,Ink,true),
            Symbol(mic ? Glyph.Headphones : radio ? Glyph.MusicNote2 : Glyph.Live,15,tint),Label(title,12,Muted));
        head.ColumnSpacing=5;
        var text = Column(head,Label(hint.ReplaceLineEndings(" "),12,Muted));
        text.Spacing = 5;
        text.VerticalAlignment = VerticalAlignment.Center;
        var avatar = Tile(Portrait(notice.Avatar,StringInfo.GetNextTextElement(name),40),()=>open(true));
        var body = Tile(text,()=>open(false));
        var close=Tool(Glyph.Dismiss,Ui.L("关闭"),dismiss);
        close.Content = Symbol(Glyph.Dismiss,14,Muted);
        foreach (var b in new[]{avatar,body,close})
        {
            b.Background=Brushes.Transparent;
            b.BorderThickness=new Thickness(0);
            b.Padding=new Thickness(4);
            b.MinWidth=0;
            b.MinHeight=0;
            b.VerticalAlignment=VerticalAlignment.Center;
        }
        Caption.Describe(avatar,en ? "Open room" : "进入房间");
        Avalonia.Automation.AutomationProperties.SetName(body,name+" · "+title+" · "+hint);
        var row = Row("Auto,*,Auto",avatar,body,close);
        row.ColumnSpacing=4;
        return new Border
        {
            Name="FollowBubble", Margin=new Thickness(10,9,10,13), Padding=new Thickness(10,7,9,7),
            Background=Skin.Surface, BorderBrush=Skin.Line, BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(15),BoxShadow=BoxShadows.Parse("0 3 10 0 #2117203A"),Child=row
        };
    }
}
