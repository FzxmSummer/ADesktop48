using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Desktop48.Social;

namespace Desktop48;

// Only two attached trees at most. The most recent list stays measured; its polling,
// timers and sockets stop synchronously, before any pixels start to transition.
internal sealed class PageDeck : Panel
{
    private UserControl? spare;
    private DispatcherTimer? finish;
    private DispatcherTimer? expire;
    internal UserControl? Current { get; private set; }
    private bool moving;

    internal PageDeck()
    {
        ClipToBounds = true;
        Margin = new Thickness(23, 5, 23, 0);
        DetachedFromVisualTree += (_, _) => { Settle(); DropSpare(); };
    }

    internal void ReleaseBackgroundPage()
    {
        Settle();
        DropSpare();
    }

    internal void ForgetRooms()
    {
        if (spare is RoomsView) DropSpare();
        if (Current is RoomsView page)
        {
            Settle();
            Children.Remove(page);
            Current = null;
        }
    }

    private void DropSpare()
    {
        expire?.Stop();
        if (spare == null) return;
        Children.Remove(spare);
        spare = null;
    }

    internal void Settle()
    {
        finish?.Stop();
        if (spare != null) spare.IsVisible = false;
        if (moving && Current != null) Entrance.Finish(Current);
        moving = false;
    }

    internal void Display(UserControl next, int direction, bool animate, bool remember)
    {
        if (Current == next) return;
        Settle();
        var old = Current;
        var warm = next == spare;
        if (warm) { spare = null; expire?.Stop(); }
        if (old != null)
        {
            bool retain = remember && (old is FeedView { CanPark: true } or RoomsView);
            if (retain)
            {
                DropSpare();
                if (old is RoomsView room) room.SetPageActive(false);
                if (old is FeedView feed) feed.SetPageActive(false);
                spare = old;
                old.IsHitTestVisible = false;
                old.ZIndex = 0;
                if (!animate) old.IsVisible = false;
                if (expire == null)
                {
                    expire = new DispatcherTimer { Interval = TimeSpan.FromSeconds(120) };
                    expire.Tick += (_, _) => DropSpare();
                }
                expire.Start();
            }
            else Children.Remove(old);
        }
        Current = next;
        next.ZIndex = 1;
        next.Background ??= Skin.Canvas;
        next.IsHitTestVisible = true;
        next.IsVisible = true;
        if (!warm) Children.Add(next);
        else if (next is RoomsView rooms) rooms.SetPageActive(true);
        else if (next is FeedView feed) feed.SetPageActive(true);
        if (!animate || old == null) return;
        // A compositor-only entrance avoids scheduling managed layout per animation frame.
        // Keep the outgoing list immediately beneath the opaque incoming surface until the fade ends.
        moving = true;
        Entrance.Animate(next, 16 * direction, 0, 0, 210, spare == old ? .36f : .68f);
        if (finish == null)
        {
            finish = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(225) };
            finish.Tick += (_, _) => Settle();
        }
        finish.Start();
    }
}
