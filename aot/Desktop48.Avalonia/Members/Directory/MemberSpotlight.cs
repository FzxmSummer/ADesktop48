using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace Desktop48.Members;

// Only the portrait moves. The outer button, pointer target and virtual row
// retain their original bounds even when the pointer reverses mid-transition.
internal sealed class MemberSpotlight : Decorator
{
    private static readonly StyledProperty<double> ProgressProperty =
        AvaloniaProperty.Register<MemberSpotlight,double>("Progress");
    private static readonly CubicEaseOut Ease = new();
    private static readonly Geometry Spark = Geometry.Parse("M0,-8 Q1,-1 7,0 Q1,1 0,8 Q-1,1 -7,0 Q-1,-1 0,-8 Z");
    private readonly SolidColorBrush team;
    private readonly Pen outline;
    private readonly Control portrait;
    private readonly TextBlock caption;
    private readonly string normal, extra;
    private readonly bool animate;
    private MatrixTransform? movement;
    private bool focused;

    internal MemberSpotlight(Button tile, Control body, Control portrait, TextBlock caption,
        string extra, SolidColorBrush team, bool animate)
    {
        this.portrait=portrait;
        this.caption=caption;
        this.team=team;
        this.animate=animate;
        this.extra=extra;
        normal=caption.Text ?? "";
        outline=new Pen(team,1.4);
        Child=body;
        tile.Classes.Add("cover");
        tile.Content=this;
        tile.VerticalContentAlignment=VerticalAlignment.Stretch;
        tile.PointerEntered+=(_,_)=>Highlight(true);
        tile.PointerExited+=(_,_)=>Highlight(focused);
        tile.GotFocus+=(_,e)=>
        {
            focused=e.NavigationMethod is NavigationMethod.Tab or NavigationMethod.Directional;
            if (focused) Highlight(true);
        };
        tile.LostFocus+=(_,_)=>{ focused=false; Highlight(tile.IsPointerOver); };
        tile.DetachedFromVisualTree+=(_,_)=>{ focused=false; Transitions=null; Highlight(false); };
    }

    internal void Highlight(bool active)
    {
        if (active && animate && Transitions==null)
            Transitions=[new DoubleTransition { Property=ProgressProperty,Duration=TimeSpan.FromMilliseconds(245),Easing=Ease }];
        SetValue(ProgressProperty,active ? 1d : 0d);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property!=ProgressProperty) return;
        double t=GetValue(ProgressProperty);
        if (animate)
        {
            movement ??= new MatrixTransform();
            movement.Matrix=Matrix.CreateScale(1+.052*t,1+.052*t)*Matrix.CreateTranslation(0,-3*t);
            portrait.RenderTransform=movement;
        }
        if (extra.Length>0) caption.Text=t>=.5 ? extra : normal;
        caption.Foreground=t>=.5 ? Skin.SelectedInk : Skin.Muted;
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        double t=GetValue(ProgressProperty);
        var rect=new Rect(Bounds.Size).Deflate(1);
        if (rect.Width<=0 || rect.Height<=0) return;
        context.DrawRectangle(Skin.Surface,null,rect,15,15);
        using(context.PushOpacity(.16+.78*t))
            context.DrawRectangle(null,outline,rect,15,15);
        if (t<=0) return;
        using(context.PushOpacity(.1*t)) context.DrawRectangle(team,null,rect,15,15);
        double cx=rect.Center.X, r=portrait.Height/2;
        double cy=(Bounds.Height-Child!.Bounds.Height)/2+r-3*t;
        using(context.PushOpacity(.22*t))
            context.DrawEllipse(team,null,new Point(cx,cy),r+6*t,r+6*t);
        using(context.PushOpacity(t))
        {
            void Twinkle(double angle,double scale)
            {
                var x=cx+Math.Cos(angle)*(r+3);
                var y=cy+Math.Sin(angle)*(r+3);
                using(context.PushTransform(Matrix.CreateScale(scale*t,scale*t)*Matrix.CreateTranslation(x,y)))
                    context.DrawGeometry(team,null,Spark);
            }
            Twinkle(-1.42+.77*t,1);
            Twinkle(1.84+.69*t,.76);
            Twinkle(-1.73+.77*t,.52);
        }
    }
}
