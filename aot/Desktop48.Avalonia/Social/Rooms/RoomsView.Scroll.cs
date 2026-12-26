using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    // nearBottom records the reader's intent. The measured bottom can move as
    // images load or the virtualizer replaces its estimated heights with real ones.
    private bool scrollQueued, aligningTail;
    private int layoutCorrections;
    private ScrollViewer? viewport;
    private HistoryAnchor? savedFeedAnchor;

    private ScrollViewer? MessageScroll()
    {
        if (viewport==null || !Feed.IsVisualAncestorOf(viewport)) viewport=ScrollOf(Feed);
        return viewport;
    }

    private void ConfigureFeedScroll()
    {
        Feed.SizeChanged += (_,_) =>
        {
            if (nearBottom) QueueScroll();
            else QueueHistory();
        };
        Feed.AddHandler(PointerWheelChangedEvent, (_,e) =>
        {
            if (!mounted || e.Delta.Y<=0 || MessageScroll() is not { } scroll) return;
            if (scroll.Offset.Y>0) ReadHistory();
            if (scroll.Offset.Y>48) return;
            if (!reading) emptyHistoryPages=0;
            QueueHistory();
        },RoutingStrategies.Tunnel);
        Feed.AddHandler(KeyDownEvent, (_,e) =>
        {
            if (e.Key is Key.Home or Key.PageUp or Key.Up && MessageScroll() is { Offset.Y:>0 })
                ReadHistory();
        },RoutingStrategies.Tunnel);
        Feed.AddHandler(ScrollViewer.ScrollChangedEvent, (_,e) =>
        {
            if (!mounted || restoringViewport || aligningTail || e.Source is not ScrollViewer scroll ||
                scroll!=MessageScroll() || messages.Count==0) return;
            if (TailVisible(scroll))
            {
                // A transient virtualized extent can fit the viewport while a
                // reader is midway up the history. Only a downward scroll can
                // resume following, never a pure resize or an image remeasure.
                if (!nearBottom && e.OffsetDelta.Y>1 && e.ViewportDelta.Y==0)
                    FollowTail();
                if (nearBottom) ArrivedAtTail();
            }
            else if (nearBottom)
            {
                // Scrolling through estimated-height rows can resize the extent
                // in the same event. Ignore only the offset lost to clamping.
                double clamp=Math.Min(0,e.ExtentDelta.Y-e.ViewportDelta.Y);
                if (!scrollQueued && e.OffsetDelta.Y < clamp-1)
                    ReadHistory();
                else QueueScroll(layoutChange:true);
            }
            if (scroll.Offset.Y<=48) QueueHistory();
        });
    }

    private void ReadHistory()
    {
        nearBottom=false;
        captureOnReturn=false;
        unreadJumped=true;
        JumpUnread.IsVisible=false;
    }

    private void FollowTail()
    {
        if (restoringViewport) InvalidateScroll();
        layoutCorrections=0;
        nearBottom=true;
    }

    private bool TailVisible(ScrollViewer scroll)
    {
        if (messages.Count==0 || !Feed.IsEffectivelyVisible || scroll.Viewport.Height<=0 ||
            scroll.Extent.Height-scroll.Viewport.Height-scroll.Offset.Y>1) return false;
        var last=Feed.ContainerFromIndex(messages.Count-1);
        return last is { Bounds.Height:>0 } &&
            last.TranslatePoint(new Point(0,last.Bounds.Height),scroll) is { } end &&
            end.Y>0 && end.Y<=scroll.Viewport.Height+1;
    }

    private void ArrivedAtTail()
    {
        if (scrollQueued || !nearBottom || restoringViewport || !mounted) return;
        if (Latest.Classes.Contains("highlight") && messages.Count<600)
        {
            LatestLabel.Text=Ui.L("最新");
            Latest.Classes.Remove("highlight");
        }
        UpdateUnreadJump();
        if (ActiveWindow && !reading && FollowingLive) ReadActive();
    }

    private void QueueScroll(bool layoutChange=false)
    {
        // A virtualizer re-estimates the extent as it realizes new rows. Do not
        // allow ScrollChanged -> ScrollIntoView -> ScrollChanged to keep posting
        // work without a new page, explicit jump, message or viewport resize.
        if (!layoutChange) layoutCorrections=0;
        if (scrollQueued || aligningTail || !mounted || !nearBottom || restoringViewport || messages.Count==0) return;
        if (layoutChange && layoutCorrections>=3) return;
        if (layoutChange) layoutCorrections++;
        int version=scrollVersion;
        scrollQueued=true;
        // Loaded runs after the first frame. Normal precedes Render, so one
        // layout pass can position all new rows before they become visible.
        Dispatcher.UIThread.Post(() =>
        {
            if (version!=scrollVersion) return;
            scrollQueued=false;
            if (!mounted || !nearBottom || restoringViewport || messages.Count==0 || !Feed.IsEffectivelyVisible) return;
            // ScrollToEnd alone can use the previous thread's extent (or zero).
            // Realize the last item first, then settle its measured bottom edge.
            // Bound the synchronous passes; later media resizes use ScrollChanged.
            aligningTail=true;
            try
            {
                Feed.UpdateLayout();
                if (MessageScroll() is not { } scroll || scroll.Viewport.Height<=0) return;
                if (!TailVisible(scroll))
                {
                    if (!layoutChange && Feed.ContainerFromIndex(messages.Count-1)==null)
                    {
                        Feed.ScrollIntoView(messages.Count-1);
                        Feed.UpdateLayout();
                    }
                    for (int pass=0;pass<3 && !TailVisible(scroll);pass++)
                    {
                        scroll.ScrollToEnd();
                        Feed.UpdateLayout();
                    }
                }
                if (version==scrollVersion && TailVisible(scroll)) ArrivedAtTail();
            }
            finally
            {
                aligningTail=false;
                if (version==scrollVersion) QueueHistory();
            }
        },DispatcherPriority.Normal);
    }
}
