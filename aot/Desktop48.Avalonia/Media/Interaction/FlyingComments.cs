using Avalonia;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;

namespace Desktop48.Media;

internal sealed partial class BulletFeed
{
    private readonly FlyingComments _flight = new();
    internal FlyingComments Flight => _flight;
    internal double BandHeight => 16 + Rows * FlyingComments.Pitch(Font);

    // All lanes use one speed in logical pixels per second. Reserve a gap using
    // measured text widths, not character counts or a fixed inter-message delay.
    internal sealed class FlyingComments
    {
        internal sealed class Item(string body, int lane, long born, double x, double font, double limit)
        {
            internal readonly int Lane=lane;
            internal readonly long Born=born;
            internal double X=x;
            internal readonly TextLayout Ink=LayoutText(body,font,limit,Brushes.White);
            internal readonly TextLayout Outline=LayoutText(body,font,limit,Brushes.Black);
            internal double Right => X+Ink.Width;
            internal void Release() { Ink.Dispose(); Outline.Dispose(); }
        }

        private static readonly Typeface Bold=new("Microsoft YaHei UI",weight:FontWeight.SemiBold);
        private static TextLayout LayoutText(string body,double font,double limit,IBrush color) =>
            new(body,Bold,font,color,textWrapping:TextWrapping.NoWrap,textTrimming:TextTrimming.CharacterEllipsis,
                maxWidth:limit,maxLines:1);
        private readonly Queue<(string Body,long Born)> pending=new(5);
        private readonly List<Item> active=new(20);
        internal IReadOnlyList<Item> Active => active;
        internal bool Empty => pending.Count==0 && active.Count==0;
        internal static double Pitch(double font) => Math.Ceiling(font*1.95);
        private long last;
        private int nextLane;
        private double oldWidth, oldFont;
        private bool moving;
        private const double Gap=36;

        internal void Enqueue(string body,long now)
        {
            if (pending.Count==5) pending.Dequeue();
            pending.Enqueue((body,now));
        }

        private void Reset()
        {
            foreach (var item in active) item.Release();
            active.Clear();
            nextLane=0;
        }

        internal void Clear()
        {
            Reset();
            pending.Clear();
        }

        internal int Next(long now,bool animate)
        {
            while (pending.TryPeek(out var first) && now-first.Born>1800) pending.Dequeue();
            int delay=int.MaxValue;
            for (int i=active.Count-1;i>=0;i--)
            {
                int lifetime=animate ? 18000 : 4800;
                long age=now-active[i].Born;
                if (age>=lifetime) Remove(i);
                else delay=Math.Min(delay,lifetime-(int)age);
            }
            if (Empty) return 0;
            return animate ? 16 : pending.Count>0 ? 100 : Math.Max(16,delay);
        }

        private void Remove(int index)
        {
            active[index].Release();
            active.RemoveAt(index);
        }

        internal void Arrange(Size size,long now,double font,int requested,bool animate)
        {
            double pitch=Pitch(font);
            int rows=Math.Clamp((int)((size.Height-6)/pitch),1,requested);
            if (font!=oldFont || moving!=animate || !animate && oldWidth!=size.Width) Reset();
            moving=animate;
            oldFont=font;
            // Resizing preserves the distance from the leading edge of each lane.
            double speed=Math.Max(88,size.Width/8.5);
            double step=animate ? speed*Math.Max(0,now-last)/1000d : 0;
            last=now;
            Span<double> right=stackalloc double[5];
            right.Clear();
            for (int i=active.Count-1;i>=0;--i)
            {
                var run=active[i];
                if (animate) run.X+=size.Width-oldWidth-step;
                if (run.Lane>=rows || run.Right< -2) { Remove(i); continue; }
                right[run.Lane]=Math.Max(right[run.Lane],run.Right);
            }
            oldWidth=size.Width;
            while (pending.TryPeek(out var message) && active.Count<rows*5)
            {
                if (now-message.Born>1800) { pending.Dequeue(); continue; }
                int free=-1;
                for (int j=0;j<rows;j++)
                {
                    int lane=(nextLane+j)%rows;
                    if (animate ? right[lane]+Gap<=size.Width : right[lane]==0) { free=lane; break; }
                }
                if (free<0)
                {
                    if (animate) break;
                    free=nextLane%rows;
                    Remove(active.FindIndex(a=>a.Lane==free));
                }
                pending.Dequeue();
                nextLane=(free+1)%rows;
                var run=new Item(message.Body,free,now,animate ? size.Width : 12,font,
                    animate ? Math.Min(690,size.Width*.88) : size.Width-24);
                right[free]=run.Right;
                active.Add(run);
            }
        }

        internal void Draw(DrawingContext dc,Size size,long now,double font,int rows,bool animate)
        {
            Arrange(size,now,font,rows,animate);
            foreach (var run in active)
            {
                double x=run.X, y=7+run.Lane*Pitch(font);
                // Reuse both shaped layouts for the lifetime of the line.
                run.Outline.Draw(dc,new Point(x-1,y));
                run.Outline.Draw(dc,new Point(x+1,y));
                run.Outline.Draw(dc,new Point(x,y-1));
                run.Outline.Draw(dc,new Point(x,y+1.3));
                run.Ink.Draw(dc,new Point(x,y));
            }
        }
    }
}
