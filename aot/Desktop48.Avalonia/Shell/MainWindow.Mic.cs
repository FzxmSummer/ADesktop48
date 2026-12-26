using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desktop48.Social;
using FluentIcons.Avalonia;
using FluentIcons.Common;

namespace Desktop48;

public sealed partial class MainWindow
{
    private Button MicButton()
    {
        var button=FooterButton(FluentIcons.Common.Icon.Headphones,Ui.L("正在收听"),MicListener.Toggle);
        button.Name="MicSwitch";
        var icon=new FluentIcon { Icon=FluentIcons.Common.Icon.Headphones,FontSize=22,VerticalAlignment=VerticalAlignment.Center,
            HorizontalAlignment=HorizontalAlignment.Center };
        var wave=new MicWave();
        button.Content=new Grid { Width=32,Height=32,Children={icon,wave} };
        void Refresh()
        {
            button.IsVisible=MicListener.Current!=null;
            wave.Set(MicListener.Running && IsVisible && WindowState!=WindowState.Minimized);
            if (MicListener.Current is not { } target) return;
            icon.Foreground=MicListener.Running ? MicWave.Teal : Skin.Muted;
            icon.Margin=new Thickness(0,0,0,MicListener.Running ? 5 : 0);
            string action=MicListener.Running ? Ui.L(MicListener.Audible ? "停止收听" : "取消收听") :
                Appearance.English ? "Resume listening" : "继续收听";
            Caption.Describe(button,$"{target.Name} · {action}");
        }
        MicListener.Changed+=Refresh;
        PropertyChanged+=(_,e)=>{ if (e.Property==WindowStateProperty || e.Property==IsVisibleProperty) Refresh(); };
        Closed+=(_,_)=>MicListener.Changed-=Refresh;
        Refresh();
        return button;
    }

    private sealed class MicWave : Control
    {
        internal static readonly IBrush Teal=Brush.Parse("#00A992");
        private readonly Pen stroke=new(Teal,2,lineCap:PenLineCap.Round);
        private bool running;
        private IDisposable? timer;

        internal void Set(bool on)
        {
            if (running==on) return;
            running=on;
            timer?.Dispose();
            timer=null;
            InvalidateVisual();
            if (on && MotionAllowed() && !StartupProbe.Active)
                timer=Avalonia.Threading.DispatcherTimer.Run(()=>{ InvalidateVisual(); return running; },TimeSpan.FromMilliseconds(65));
        }

        public override void Render(DrawingContext dc)
        {
            if (!running) return;
            for (int i=0;i<5;i++)
            {
                double height=timer==null ? (i%2==0 ? 2 : 5) : 3.5+2.5*Math.Sin(Environment.TickCount64*.008+i*1.55);
                dc.DrawLine(stroke,new Point(8+i*4,29),new Point(8+i*4,29-height));
            }
        }
    }
}
