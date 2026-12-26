using Avalonia;
using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.Platform;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

public sealed partial class MainWindow
{
    private ThemeSweep? sweep;
    private IDisposable? sweepDeadline, cooldown;
    private Button themeButton=null!;
    private const int CooldownMs=1200;

    private Button ThemeButton()
    {
        themeButton=Caption.Button(Glyph.DarkTheme,"",()=>SwitchTheme());
        themeButton.Name="ThemeButton";
        var icon=(FluentIcons.Avalonia.FluentIcon)themeButton.Content!;
        var spin=new RotateTransform(Appearance.Dark ? 90 : 0);
        var zoom=new ScaleTransform();
        icon.RenderTransformOrigin=RelativePoint.Center;
        icon.RenderTransform=new TransformGroup { Children={ spin,zoom } };
        if(animate)
        {
            static DoubleTransition Ease(AvaloniaProperty property,int ms) => new()
            {
                Property=property, Duration=TimeSpan.FromMilliseconds(ms), Easing=new CubicEaseOut()
            };
            spin.Transitions=[Ease(RotateTransform.AngleProperty,310)];
            zoom.Transitions=[Ease(ScaleTransform.ScaleXProperty,170),Ease(ScaleTransform.ScaleYProperty,170)];
            themeButton.PointerEntered+=(_,_)=>zoom.ScaleX=zoom.ScaleY=1.14;
            themeButton.PointerExited+=(_,_)=>zoom.ScaleX=zoom.ScaleY=1;
        }
        void Sync()
        {
            spin.Angle=Appearance.Dark ? 90 : 0;
            icon.Icon=Appearance.Dark ? Glyph.WeatherSunny : Glyph.WeatherMoon;
            icon.FontSize=21;
            icon.Foreground=Appearance.Dark ? Brush.Parse("#FFD17A") : Skin.Accent;
            Caption.Describe(themeButton,Appearance.Dark
                ? (Appearance.English ? "Switch to light mode" : "切换至白天模式")
                : (Appearance.English ? "Switch to dark mode" : "切换至黑夜模式"));
        }
        Sync();
        themeButton.AttachedToVisualTree+=(_,_)=>{ Appearance.Changed+=Sync; Sync(); };
        themeButton.DetachedFromVisualTree+=(_,_)=>Appearance.Changed-=Sync;
        Closed+=(_,_)=>cooldown?.Dispose();
        return themeButton;
    }

    private void SwitchTheme(bool preview=false)
    {
        if(cooldown!=null || sweep!=null) return;
        var old=preview || (IsVisible && animate && !backgrounded) ? ThemeSweep.Capture(layout) : null;
        if(!Appearance.SetDark(!Appearance.Dark))
        {
            old?.Dispose();
            AppState.Notify(Ui.L("无法写入设置，请检查数据目录权限。"));
            return;
        }
        themeButton.IsEnabled=false;
        cooldown=DispatcherTimer.RunOnce(ResetCooldown,TimeSpan.FromMilliseconds(CooldownMs));
        if(old==null) return;
        var origin=themeButton.TranslatePoint(new Point(themeButton.Bounds.Width*.5,themeButton.Bounds.Height*.5),layout)
            ?? new Point(layout.Bounds.Width,0);
        sweep=new ThemeSweep(old,origin,layout.Bounds.Size);
        Grid.SetRowSpan(sweep,3);
        layout.Children.Add(sweep);
        if(preview) { sweep.Progress=.47; return; }
        sweep.Begin(EndThemeTransition);
        sweepDeadline=DispatcherTimer.RunOnce(EndThemeTransition,TimeSpan.FromMilliseconds(850));
    }

    private void ResetCooldown()
    {
        cooldown?.Dispose();
        cooldown=null;
        themeButton.IsEnabled=true;
    }

    private void EndThemeTransition()
    {
        sweepDeadline?.Dispose();
        sweepDeadline=null;
        if(sweep==null) return;
        layout.Children.Remove(sweep);
        sweep.Dispose();
        sweep=null;
    }

    internal void CheckTheme(Action<bool,string> check,Action layoutNow,Action<string> save)
    {
        if(!StartupProbe.Active) throw new InvalidOperationException();
        var before=Appearance.Dark;
        var page=ActivePage;
        SwitchTheme(true);
        layoutNow();
        check(sweep is { IsHitTestVisible:false } && Appearance.Dark!=before && !themeButton.IsEnabled &&
            sweep.Bounds.Size==layout.Bounds.Size,"Theme reveal covers the entire shell and passes through input");
        save("Theme-sweep");
        if(sweep is { } layer)
        {
            layer.Progress=.18;
            layer.InvalidateVisual();
            save("Theme-early");
            layer.Progress=.74;
            layer.InvalidateVisual();
            save("Theme-late");
        }
        EndThemeTransition();
        SwitchTheme(true);
        check(Appearance.Dark!=before && sweep==null,"Theme switch suppresses rapid repeated presses after animation");
        ResetCooldown();
        SwitchTheme(true);
        EndThemeTransition();
        ResetCooldown();
        layoutNow();
        check(themeButton.IsEnabled && Appearance.Dark==before && page==ActivePage &&
            layout.Children.OfType<ThemeSweep>().Count()==0,"Theme switch restores the same page and releases the temporary layer");
    }
}

// One bounded snapshot of the old palette. The live tree switches once underneath,
// with no duplicate view, HTTP requests or re-layout on animation frames.
internal sealed class ThemeSweep : Control,IDisposable
{
    private RenderTargetBitmap? old;
    private long start;
    private Action? done;
    internal double Progress;
    private readonly WriteableBitmap mask;
    private readonly ImageBrush opacity;
    private readonly float[] arrival;
    private readonly float feather;
    private readonly int columns,rows;

    internal ThemeSweep(RenderTargetBitmap image,Point origin,Size size)
    {
        // Compute the travel time once on a small grid. Unequal wave speeds in
        // different directions produce a soft, irregular edge. Time only moves
        // forward at each pixel, so even the ripples cannot flicker or reverse.
        double step=Math.Max(size.Width,size.Height)/360;
        columns=Math.Max(2,(int)Math.Ceiling(size.Width/step));
        rows=Math.Max(2,(int)Math.Ceiling(size.Height/step));
        mask=new WriteableBitmap(new PixelSize(columns,rows),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
        opacity=new ImageBrush(mask) { Stretch=Stretch.Fill };
        arrival=new float[columns*rows];
        double longest=0;
        // Measure in DIPs, not fractions of the two axes. Even on an ultrawide
        // display the ripple starts round, then gradually bends into one wave.
        for(int j=0;j<rows;j++) for(int i=0;i<columns;i++)
        {
            double x=origin.X-(i+.5)*size.Width/columns;
            double y=(j+.5)*size.Height/rows-origin.Y;
            double distance=Math.Sqrt(x*x+y*y);
            double bend=1-Math.Exp(-distance/320);
            double travel=distance+bend*(34*Math.Sin((x-1.4*y)/215)+14*Math.Sin((x+y)/135));
            arrival[j*columns+i]=(float)travel;
            longest=Math.Max(longest,travel);
        }
        feather=(float)Math.Clamp(48/longest,.022,.064);
        for(int i=0;i<arrival.Length;i++) arrival[i]/=(float)longest;
        old=image;
        ZIndex=100;
        IsHitTestVisible=false;
        ClipToBounds=true;
    }
    internal static RenderTargetBitmap? Capture(Control root)
    {
        var size=root.Bounds.Size;
        if(size.Width<1 || size.Height<1) return null;
        double scale=Math.Min(TopLevel.GetTopLevel(root)?.RenderScaling ?? 1,Math.Sqrt(4200000/(size.Width*size.Height)));
        RenderTargetBitmap? image=null;
        try
        {
            image=new RenderTargetBitmap(PixelSize.FromSize(size,scale),new Vector(96*scale,96*scale));
            image.Render(root);
            return image;
        }
        catch(Exception ex) when(ex is not OutOfMemoryException) { image?.Dispose(); return null; }
    }
    internal void Begin(Action finish)
    {
        done=finish;
        start=0;
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Frame);
    }
    private void Frame(TimeSpan _)
    {
        if(old==null) return;
        // Do not charge the first layout of the new theme to the animation.
        long now=Environment.TickCount64;
        if(start==0) start=now;
        double t=Math.Clamp((now-start)/530d,0,1);
        if(t>=1) { done?.Invoke(); return; }
        Progress=1-Math.Pow(1-t,1.65)*(1+1.04*t);
        InvalidateVisual();
        TopLevel.GetTopLevel(this)?.RequestAnimationFrame(Frame);
    }
    public override void Render(DrawingContext dc)
    {
        if(old==null) return;
        // The mask changes only opacity. No light source or additive colours.
        double edge=Progress*(1+feather)-feather*.5;
        using(var pixels=mask.Lock())
        {
            unsafe
            {
                for(int y=0;y<rows;y++)
                {
                    var row=(uint*)((byte*)pixels.Address+y*pixels.RowBytes);
                    for(int x=0;x<columns;x++)
                    {
                        double t=Math.Clamp(.5+(arrival[y*columns+x]-edge)/feather,0,1);
                        row[x]=(uint)(255*t*t*(3-2*t)+.5)<<24;
                    }
                }
            }
        }
        var rect=new Rect(Bounds.Size);
        using(dc.PushOpacityMask(opacity,rect)) dc.DrawImage(old,rect);
    }
    public void Dispose() { done=null; old?.Dispose(); old=null; mask.Dispose(); }
}
