using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace Desktop48.Media;

internal sealed class LoadingOrbit : Control
{
    private static readonly IBrush Lilac = Brush.Parse("#BCA6FF"), Mint = Brush.Parse("#88F4EA");
    private static readonly Pen Track = new(Brush.Parse("#446C5C9B"), 2);
    public override void Render(DrawingContext context)
    {
        double turn = Environment.TickCount64 / 1050d * 2 * Math.PI;
        var point = new Point(35,35);
        context.DrawEllipse(null, Track, point, 26,26);
        for (int n=0; n<16; n++)
        {
            double a=turn - n*.19, r=3.4-n*.14;
            using var alpha = context.PushOpacity(1-n/16d);
            context.DrawEllipse(n<4 ? Mint : Lilac, null, new Point(35+26*Math.Cos(a),35+26*Math.Sin(a)),r,r);
        }
        for (int i=0; i<5; i++)
        {
            double h = 5 + (1+Math.Cos(turn*2+i*1.55))* (i is 0 or 4 ? 3 : 7);
            context.DrawRectangle(i==2 ? Mint : Lilac, null, new Rect(21+i*6,35-h/2,3.5,h),2,2);
        }
    }
}
