using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

public sealed partial class SettingsView
{
    private static Border SectionNavigation(StackPanel sections,ScrollViewer page)
    {
        var stack=new StackPanel { Spacing=5 };
        var rail=new Border
        {
            Name="PreferencesNav",Background=Skin.Surface,BorderBrush=Skin.Line,BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(19),Padding=new Thickness(4,6),Child=stack,
            VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,25,0,0)
        };
        var links=new List<(Control Target,Button Button,Glyph Icon)>();
        var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(16) };
        var clock=new Stopwatch();
        int current=-1,requested=-1;
        double start=0;
        double Limit() => Math.Max(0,page.Extent.Height-page.Viewport.Height);
        double Target(int i) => Math.Min(Limit(),links[i].Target.Bounds.Y);

        void Highlight(int index)
        {
            if (index==current) return;
            for (int i=0;i<links.Count;i++)
            {
                if (i!=current && i!=index) continue;
                var (_,button,icon)=links[i];
                bool active=i==index;
                button.Classes.Set("active",active);
                button.Background=active ? Skin.Soft : Brushes.Transparent;
                button.Content=Symbol(icon,19,active ? Skin.SelectedInk : Skin.Muted,active);
            }
            current=index;
        }

        void Track()
        {
            if (timer.IsEnabled || !page.IsVisible) return;
            var y=page.Offset.Y;
            if (requested>=0 && Math.Abs(y-Target(requested))<1.1) { Highlight(requested); return; }
            requested=-1;
            int index=0;
            if (Limit()>1 && y>=Limit()-1) index=links.Count-1;
            else while (index+1<links.Count && links[index+1].Target.Bounds.Y<=y+18) index++;
            Highlight(index);
        }

        void Stop()
        {
            timer.Stop();
            requested=-1;
        }

        void Go(int index)
        {
            Stop();
            requested=index;
            Highlight(index);
            start=page.Offset.Y;
            if (StartupProbe.Active || !MainWindow.MotionAllowed() || Math.Abs(start-Target(index))<12)
            {
                page.Offset=new Vector(0,Target(index));
                return;
            }
            clock.Restart();
            timer.Start();
        }

        timer.Tick+=(_,_) =>
        {
            if (requested<0 || !page.IsEffectivelyVisible) { Stop(); return; }
            double t=Math.Clamp(clock.Elapsed.TotalMilliseconds/210,0,1);
            page.Offset=new Vector(0,start+(Target(requested)-start)*(1-Math.Pow(1-t,3)));
            if (t>=1) timer.Stop();
        };
        Glyph[] icons=[Glyph.Desktop,Glyph.PersonCircle,Glyph.Live,Glyph.Alert,Glyph.Folder];
        for (int i=0;i<sections.Children.Count;i++)
        {
            var block=(StackPanel)sections.Children[i];
            string title=((TextBlock)block.Children[0]).Text ?? "";
            int index=i;
            var button=Tool(icons[i],title,()=>Go(index));
            button.Name="SettingsJump"+i;
            button.Height=button.Width=36;
            button.Padding=default;
            button.CornerRadius=new CornerRadius(13);
            button.BorderThickness=default;
            ToolTip.SetPlacement(button,PlacementMode.Right);
            links.Add((block,button,icons[i]));
            stack.Children.Add(button);
        }
        Highlight(0);
        page.ScrollChanged+=(_,_)=>Track();
        page.AddHandler(PointerWheelChangedEvent,(_,_)=>Stop(),Avalonia.Interactivity.RoutingStrategies.Tunnel);
        page.AddHandler(PointerPressedEvent,(_,_)=>Stop(),Avalonia.Interactivity.RoutingStrategies.Tunnel);
        page.AddHandler(KeyDownEvent,(_,_)=>Stop(),Avalonia.Interactivity.RoutingStrategies.Tunnel);
        rail.DetachedFromVisualTree+=(_,_)=>Stop();
        return rail;
    }
}
