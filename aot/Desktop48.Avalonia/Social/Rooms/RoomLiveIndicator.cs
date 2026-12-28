using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Social;

// Both animated layers are siblings of the portrait. The compositor can scale
// the outer ring without moving the photo, unread count, or measured row.
internal sealed class RoomLiveIndicator : Grid
{
    private static readonly CubicEaseInOut Ease = new();
    private static readonly TimeSpan Cycle = TimeSpan.FromMilliseconds(1700);
    public bool Mic { get; set; }
    private static readonly IBrush Teal = Brush.Parse("#00AC98");
    private static readonly IBrush Rose = Brush.Parse("#F33B75");
    private static readonly LinearGradientBrush Glow = new()
    {
        StartPoint=RelativePoint.TopLeft, EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
        GradientStops=[new(Color.Parse("#00F33B75"),.46),new(Color.Parse("#34F33B75"),.67),new(Color.Parse("#C9F33B75"),1)]
    };
    private static readonly LinearGradientBrush White = new()
    {
        StartPoint=RelativePoint.TopLeft, EndPoint=new RelativePoint(0,1,RelativeUnit.Relative),
        GradientStops=[new(Colors.Transparent,0),new(Color.Parse("#D9FFFFFF"),.35),new(Colors.White,1)]
    };
    private RoomsView? owner;
    private Rect? viewport;
    private Border? rim, wave;
    private CompositionVisual? animatedRing, animatedPulse;
    internal bool Running { get; private set; }

    public RoomLiveIndicator()
    {
        Width=Height=46;
        AttachedToVisualTree += (_,_) =>
        {
            owner=this.FindAncestorOfType<RoomsView>();
            owner?.RegisterIndicator(this,true);
            Queue();
        };
        DetachedFromVisualTree += (_,_) =>
        {
            owner?.RegisterIndicator(this,false);
            owner=null;
            viewport=null;
            Stop();
        };
        Loaded += (_,_) => Queue();
        SizeChanged += (_,_) => Sync();
        EffectiveViewportChanged += (_,e) => { viewport=e.EffectiveViewport; Sync(); };
        PropertyChanged += (_,e) =>
        {
            if (e.Property!=IsVisibleProperty && e.Property.Name!="IsEffectivelyVisible") return;
            if (!IsVisible || !IsEffectivelyVisible) { viewport=null; Stop(); }
            else Queue();
        };
    }

    private void Queue()
    {
        if (owner==null || !IsVisible) return;
        if (rim==null) Build();
        Dispatcher.UIThread.Post(Sync,DispatcherPriority.Loaded);
    }

    private void Build()
    {
        AutomationProperties.SetName(this,Mic ? Ui.L("上麦中") : Appearance.English ? "Live" : "直播中");
        var color=Mic ? Teal : Rose;
        wave = new Border
        {
            CornerRadius=new CornerRadius(24), BorderBrush=color, BorderThickness=new Thickness(1.75),
            Opacity=0
        };
        rim = new Border
        {
            CornerRadius=new CornerRadius(24), BorderBrush=color, BorderThickness=new Thickness(2),
            BoxShadow=BoxShadows.Parse(Mic ? "0 0 4 0 #6000AC98" : "0 0 5 1 #67F33B75")
        };
        Children.Add(wave);
        Children.Add(rim);
        if (Mic)
        {
            Children.Add(new Border
            {
                Width=20,Height=20,CornerRadius=new CornerRadius(10),Background=Brush.Parse("#007C72"),
                HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom,
                BorderBrush=Brushes.White,BorderThickness=new Thickness(1),Margin=new Thickness(0,0,-3,-2),
                Child=new FluentIcons.Avalonia.FluentIcon
                {
                    Icon=FluentIcons.Common.Icon.Headphones,IconVariant=FluentIcons.Common.IconVariant.Filled,
                    FontSize=13,Foreground=Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,
                    VerticalAlignment=VerticalAlignment.Center
                }
            });
            return;
        }
        var equalizer = new StackPanel
        {
            Orientation=Orientation.Horizontal,Spacing=3,HorizontalAlignment=HorizontalAlignment.Center,
            VerticalAlignment=VerticalAlignment.Bottom,Margin=new Thickness(0,0,0,5)
        };
        equalizer.Children.Add(Bar(6));
        equalizer.Children.Add(Bar(10));
        equalizer.Children.Add(Bar(8));
        Children.Add(new Border { Margin=new Thickness(3),CornerRadius=new CornerRadius(20),Background=Glow,
            Child=equalizer });
        static Border Bar(int height) => new()
        {
            Width=3,Height=height,CornerRadius=new CornerRadius(1.5),Background=White,
            VerticalAlignment=VerticalAlignment.Bottom
        };
    }

    internal void Sync() => ApplyMotion(owner?.CanAnimateLive==true && IsEffectivelyVisible && MainWindow.MotionAllowed());

    internal void ApplyMotion(bool enabled)
    {
        if (!enabled || !IsEffectivelyVisible || rim==null || wave==null ||
            Bounds.Width<=0 || Bounds.Height<=0 || !OnScreen())
        {
            Stop();
            return;
        }
        var ring=ElementComposition.GetElementVisual(rim);
        var pulse=ElementComposition.GetElementVisual(wave);
        if (Running && ring==animatedRing && pulse==animatedPulse) return;
        Stop();
        if (ring==null || pulse==null) return;
        animatedRing=ring;
        animatedPulse=pulse;
        var glow = ring.Compositor.CreateScalarKeyFrameAnimation();
        glow.InsertKeyFrame(0,.58f);
        glow.InsertKeyFrame(.28f,1,Ease);
        glow.InsertKeyFrame(1,.58f,Ease);
        glow.Duration=Cycle;
        glow.IterationBehavior=AnimationIterationBehavior.Forever;
        ring.StartAnimation(nameof(CompositionVisual.Opacity),glow);
        pulse.CenterPoint=new Vector3D(Width/2,Height/2,0);
        var expand=pulse.Compositor.CreateVector3DKeyFrameAnimation();
        expand.InsertKeyFrame(0,new Vector3D(1,1,1));
        expand.InsertKeyFrame(1,new Vector3D(1.26,1.26,1),Ease);
        expand.Duration=Cycle;
        expand.IterationBehavior=AnimationIterationBehavior.Forever;
        var fade=pulse.Compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0,0);
        fade.InsertKeyFrame(.3f,.82f,Ease);
        fade.InsertKeyFrame(1,0,Ease);
        fade.Duration=Cycle;
        fade.IterationBehavior=AnimationIterationBehavior.Forever;
        pulse.StartAnimation(nameof(CompositionVisual.Scale),expand);
        pulse.StartAnimation(nameof(CompositionVisual.Opacity),fade);
        Running=true;
    }

    private bool OnScreen()
    {
        if (viewport is { } clip && clip.Intersects(new Rect(Bounds.Size))) return true;
        // A cached page or recycled row may reappear with the same viewport and no new event.
        var scroll=this.FindAncestorOfType<ScrollViewer>();
        return scroll!=null && this.TranslatePoint(default,scroll) is { } origin &&
            new Rect(origin,Bounds.Size).Intersects(new Rect(scroll.Bounds.Size));
    }

    private void Stop()
    {
        if (!Running) return;
        Running=false;
        if (animatedRing is { } ring && rim!=null && ElementComposition.GetElementVisual(rim)==ring)
        {
            ring.StopAnimation(nameof(CompositionVisual.Opacity));
            ring.Opacity=1;
        }
        if (animatedPulse is { } pulse && wave!=null && ElementComposition.GetElementVisual(wave)==pulse)
        {
            pulse.StopAnimation(nameof(CompositionVisual.Scale));
            pulse.StopAnimation(nameof(CompositionVisual.Opacity));
            pulse.Scale=new Vector3D(1,1,1);
            pulse.Opacity=0;
        }
        animatedRing=animatedPulse=null;
    }
}
