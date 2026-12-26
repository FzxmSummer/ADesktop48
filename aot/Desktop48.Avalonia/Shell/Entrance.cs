using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Rendering.Composition;
using Avalonia.VisualTree;
using Avalonia.Threading;
using Avalonia.Input;

namespace Desktop48;

// Only a bounded set of already-realized items is animated. There is never a per-member
// delay, timer, network request or ItemsSource mutation to stage the entrance.
internal static class Entrance
{
    private static readonly ConditionalWeakTable<ListBox, Ticket> Tickets = new();
    private static readonly CubicEaseOut Ease = new();
    private sealed class Ticket
    {
        public int Count;
        public bool Armed;
        public Action? Settle;
    }

    internal static int DelayMs(int index, bool tiles, int count=1) =>
        Math.Min(216,index * Math.Min(tiles ? 12 : 23, 216 / Math.Max(1,count-1)));
    internal static int Count(ListBox list) => Tickets.TryGetValue(list, out var t) ? t.Count : 0;
    internal static void Settle(ListBox list)
    {
        if (Tickets.TryGetValue(list, out var t)) t.Settle?.Invoke();
    }

    internal static void Once(ListBox list, bool tiles = false)
    {
        var ticket = Tickets.GetValue(list, static _ => new Ticket());
        if (ticket.Armed || ticket.Count > 0) return;
        ticket.Armed = true;
        // Apply in the first layout pass, before a fully opaque list is painted.
        list.LayoutUpdated += OnLayout;
        list.DetachedFromVisualTree += OnDetach;
        ticket.Settle = Disarm;
        void OnDetach(object? sender, VisualTreeAttachmentEventArgs e) => Disarm();
        void Disarm()
        {
            list.LayoutUpdated -= OnLayout;
            list.DetachedFromVisualTree -= OnDetach;
            ticket.Armed = false;
            ticket.Settle = null;
        }
        void OnLayout(object? sender, EventArgs e)
        {
            if (list.ItemCount == 0 || !list.IsEffectivelyVisible) { Disarm(); return; }
            if (list.Bounds.Height <= 0) return;
            var items = list.GetRealizedContainers().Where(c => c.Bounds.Height > 0 &&
                c.TranslatePoint(default, list) is { } p && p.Y < list.Bounds.Height && p.Y + c.Bounds.Height > 0)
                .OrderBy(c => c.Bounds.Y).Take(24).ToArray();
            // Keep the leading cards individually staggered. On a large display
            // reserve one animation for each following row, so the bottom of the
            // screen never appears before the first member.
            var targets = new List<Control>(24);
            for (int row=0; row<items.Length; ++row)
            {
                var item = items[row];
                // Room previews, live state and pins can move a container during
                // its first frame. Never animate that container's opacity or
                // position. Only the decorative team wash enters in sequence.
                if (!tiles)
                {
                    if (item.GetVisualDescendants().OfType<Border>()
                        .FirstOrDefault(b => b.Classes.Contains("entranceWash")) is { } wash)
                        targets.Add(wash);
                    continue;
                }
                var buttons = item.GetVisualDescendants().OfType<Button>()
                    .Where(b => b.Classes.Contains("memberTile")).ToArray();
                if (buttons.Length>0 && targets.Count + buttons.Length + items.Length-row-1 <= 24)
                {
                    targets.AddRange(buttons);
                    continue;
                }
                targets.Add(item);
            }
            var live = targets.ToArray();
            if (live.Length == 0) return;
            Disarm();
            ticket.Count = live.Length;
            if (!MainWindow.MotionAllowed()) return;
            DispatcherTimer? washes = null;
            IDisposable? cleanup = null;
            if (tiles)
            {
                for (int i = 0; i < live.Length; i++)
                    Animate(live[i], 0, 12, DelayMs(i, true, live.Length), 190, .03f);
                cleanup = DispatcherTimer.RunOnce(() => Complete(false), TimeSpan.FromMilliseconds(420));
            }
            else
            {
                // One bounded clock for the first viewport. Keep these changes
                // in Avalonia's property system so recycling always restores 1.
                long start = Environment.TickCount64;
                washes = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
                washes.Tick += (_, _) =>
                {
                    if (ticket.Settle == null) return;
                    long elapsed = Environment.TickCount64 - start;
                    if (elapsed >= 160 + DelayMs(live.Length-1, false, live.Length))
                    {
                        Complete(false);
                        return;
                    }
                    for (int i = 0; i < live.Length; i++)
                    {
                        double t = Math.Clamp((elapsed - DelayMs(i, false, live.Length)) / 160d, 0, 1);
                        live[i].Opacity = 1 - .75 * (1-t) * (1-t) * (1-t);
                    }
                };
                foreach (var wash in live) wash.Opacity = .25;
                washes.Start();
            }
            // A row can be recycled before its animation would have finished.
            // Stop immediately on interaction so a new item never inherits the old fade.
            ticket.Settle = () => Complete(true);
            list.Items.CollectionChanged += Cancel;
            list.ContainerClearing += Cancel;
            list.DetachedFromVisualTree += Cancel;
            list.AddHandler(InputElement.PointerWheelChangedEvent, Cancel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            list.AddHandler(InputElement.PointerPressedEvent, Cancel, Avalonia.Interactivity.RoutingStrategies.Tunnel);
            void Cancel(object? sender, EventArgs e) => Complete(true);
            void Complete(bool interrupt)
            {
                if (ticket.Settle == null) return;
                ticket.Settle = null;
                cleanup?.Dispose();
                washes?.Stop();
                list.Items.CollectionChanged -= Cancel;
                list.ContainerClearing -= Cancel;
                list.DetachedFromVisualTree -= Cancel;
                list.RemoveHandler(InputElement.PointerWheelChangedEvent, Cancel);
                list.RemoveHandler(InputElement.PointerPressedEvent, Cancel);
                if (!tiles) foreach (var wash in live) wash.ClearValue(Visual.OpacityProperty);
                else if (interrupt) foreach (var control in live) Finish(control);
            }
        }
    }

    internal static void Animate(Control target, double x, double y, int delayMs, int durationMs, float from)
    {
        if (ElementComposition.GetElementVisual(target) is not { } visual) return;
        var translation = visual.Compositor.CreateVector3DKeyFrameAnimation();
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        var start = new Vector3D(x,y,0);
        // Keyframes hold the initial pose through each card's delay, including the first frame.
        translation.InsertKeyFrame(0, start);
        fade.InsertKeyFrame(0, from);
        if (delayMs > 0)
        {
            translation.InsertKeyFrame(delayMs / (float)(durationMs + delayMs), start);
            fade.InsertKeyFrame(delayMs / (float)(durationMs + delayMs), from);
        }
        translation.InsertKeyFrame(1, default, Ease);
        fade.InsertKeyFrame(1, 1, Ease);
        translation.Duration = fade.Duration = TimeSpan.FromMilliseconds(durationMs + delayMs);
        visual.StartAnimation(nameof(CompositionVisual.Translation), translation);
        visual.StartAnimation(nameof(CompositionVisual.Opacity), fade);
    }

    internal static bool Leave(Control target, int milliseconds)
    {
        if (ElementComposition.GetElementVisual(target) is not { } visual) return false;
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        var move = visual.Compositor.CreateVector3DKeyFrameAnimation();
        fade.InsertKeyFrame(1, 0);
        move.InsertKeyFrame(1, new Vector3D(0, 8, 0));
        move.Duration = fade.Duration = TimeSpan.FromMilliseconds(milliseconds);
        visual.StartAnimation(nameof(CompositionVisual.Translation), move);
        visual.StartAnimation(nameof(CompositionVisual.Opacity), fade);
        return true;
    }

    internal static void Finish(Control target)
    {
        if (ElementComposition.GetElementVisual(target) is not { } visual) return;
        visual.StopAnimation(nameof(CompositionVisual.Translation));
        visual.StopAnimation(nameof(CompositionVisual.Opacity));
        visual.Translation = default;
        visual.Opacity = 1;
    }
}
