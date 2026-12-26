using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using Desktop48.Media;

namespace Desktop48;

// A paused job or a parked page must not keep an animation clock alive.
internal sealed class ActivityGlyph : Control
{
    private readonly Pen rest=new(Skin.Muted,1.6,lineCap:PenLineCap.Round);
    private readonly Pen running=new(Skin.Accent,1.9,lineCap:PenLineCap.Round);
    private readonly Pen track=new(Skin.Line,1.6);
    private readonly bool motion=!StartupProbe.Active && MainWindow.MotionAllowed();
    private bool active, suspended, queued;
    internal bool Suspended { set { suspended=value; Schedule(); } }
    internal bool Active=>active;

    internal ActivityGlyph()
    {
        Width=Height=32;
        IsHitTestVisible=false;
        AttachedToVisualTree+=(_,_)=>Schedule();
    }
    internal void SetActive(bool value)
    {
        if(active==value) return;
        active=value;
        InvalidateVisual();
        Schedule();
    }
    private void Schedule()
    {
        if(queued || !active || suspended || !motion ||
            TopLevel.GetTopLevel(this) is not { } top) return;
        queued=true;
        top.RequestAnimationFrame(Tick);
    }
    private void Tick(TimeSpan _)
    {
        queued=false;
        if(!active || suspended || !this.IsAttachedToVisualTree()) return;
        InvalidateVisual();
        Schedule();
    }
    public override void Render(DrawingContext dc)
    {
        double phase=active && motion
            ? Environment.TickCount64%1450/1450d : .25;
        var pen=active ? running : rest;
        if(active)
        {
            dc.DrawEllipse(null,track,new Point(16,16),14,14);
            for(int i=0;i<22;i++)
            {
                double a=phase*2*Math.PI-i*.137;
                using var opacity=dc.PushOpacity(1-i/23d);
                dc.DrawEllipse(Skin.Accent,null,new Point(16+14*Math.Cos(a),16+14*Math.Sin(a)),1.3,1.3);
            }
        }
        double y=active ? 1.65*Math.Sin(phase*4*Math.PI) : 0;
        dc.DrawLine(pen,new Point(16,8+y),new Point(16,19+y));
        dc.DrawLine(pen,new Point(11.5,14.5+y),new Point(16,19+y));
        dc.DrawLine(pen,new Point(20.5,14.5+y),new Point(16,19+y));
        dc.DrawLine(pen,new Point(10,23),new Point(22,23));
    }
}

internal sealed class RecordSignal
{
    private static readonly IBrush Coral=Brush.Parse("#FF526F"), Pink=Brush.Parse("#FF7895");
    private static readonly Pen Outline=new(Coral,1.35), Light=new(Pink,1.35);
    private static readonly IBrush Live=Brush.Parse("#F33459");
    private readonly Button button;
    private readonly Func<Transfer?> match;
    private readonly Action repaint;
    private readonly TextBlock? caption;
    private bool queued, motion, initialized;
    internal bool Running { get; private set; }
    internal bool Capturing { get; private set; }

    internal RecordSignal(Button button,Func<Transfer?> match,Action repaint,TextBlock? caption=null)
    {
        this.button=button;
        this.match=match;
        this.repaint=repaint;
        this.caption=caption;
        button.AttachedToVisualTree+=(_,_)=>{ MediaHub.ActivityChanged+=Update; Update(); };
        button.DetachedFromVisualTree+=(_,_)=>{ initialized=false; motion=false; MediaHub.ActivityChanged-=Update; };
        button.PropertyChanged+=(_,e)=>{ if(e.Property==Visual.IsVisibleProperty || e.Property.Name=="IsEffectivelyVisible") Schedule(); };
    }
    private void Update()
    {
        var transfer=match();
        if(initialized && Running==(transfer!=null) && Capturing==(transfer?.Capturing==true)) return;
        initialized=true;
        Running=transfer!=null;
        Capturing=transfer?.Capturing==true;
        motion=Running && MainWindow.MotionAllowed() && !StartupProbe.Active;
        if(caption!=null) caption.Text=Ui.L(Running ? "停止" : "录制");
        Caption.Describe(button,Running ? (Appearance.English ? "Stop and save recording" : "停止录制并保存")
            : Ui.L("录制当前直播"));
        repaint();
        Schedule();
    }
    private void Schedule()
    {
        if(!motion || queued || !button.IsEffectivelyVisible || TopLevel.GetTopLevel(button) is not { } top) return;
        queued=true;
        top.RequestAnimationFrame(Tick);
    }
    private void Tick(TimeSpan _)
    {
        queued=false;
        if(!motion || !button.IsEffectivelyVisible || !button.IsAttachedToVisualTree()) return;
        repaint();
        Schedule();
    }
    internal void Draw(DrawingContext dc,bool hover,bool player=false)
    {
        var pen=player || Appearance.Dark ? Light : Outline;
        var ink=pen.Brush;
        double wave=motion ? .5-.5*Math.Cos(Environment.TickCount64%1400/1400d*2*Math.PI) : .5;
        if(Running)
        {
            double radius=8.8+wave*(player ? 1.7 : 3.1);
            using(dc.PushOpacity(.34-.21*wave)) dc.DrawEllipse(ink,null,default(Point),radius,radius);
            dc.DrawEllipse(Capturing ? Live : ink,null,default(Point),7.9,7.9);
            dc.DrawRectangle(Brushes.White,null,new Rect(-3.2,-3.2,6.4,6.4),1.3,1.3);
            return;
        }
        using(dc.PushOpacity(hover ? .2 : .08)) dc.DrawEllipse(ink,null,default(Point),9.8,9.8);
        dc.DrawEllipse(null,pen,default(Point),6.7,6.7);
        dc.DrawEllipse(ink,null,default(Point),hover ? 4.3 : 3.55,hover ? 4.3 : 3.55);
    }
}

internal sealed class PlayerRecordIcon : Control
{
    internal RecordSignal? Signal;
    public override void Render(DrawingContext dc)
    {
        using var center=dc.PushTransform(Matrix.CreateTranslation(Bounds.Width/2,Bounds.Height/2));
        Signal?.Draw(dc,IsPointerOver,true);
    }
}
