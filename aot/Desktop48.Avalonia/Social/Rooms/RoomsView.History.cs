using System.Collections.ObjectModel;
using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    private Func<long,CancellationToken,Task<HistoryPage>>? sampleHistory;
    private bool historyQueued, historyFailed;
    private int historyMisses, emptyHistoryPages;
    private const int MaxEmptyBurst = 6;

    // A deep manual history walk is unlimited. Compact only when leaving the
    // thread or returning to live playback, keeping the same bound collection.
    private sealed class MessageRows : ObservableCollection<RoomLine>
    {
        internal int Capacity => Items is List<RoomLine> rows ? rows.Capacity : Count;

        internal void ReleaseExcess()
        {
            if (Items is List<RoomLine> { Capacity: > 2048 } rows) rows.TrimExcess();
        }

        // Commit the next room in one notification. The virtualizer must never
        // see an empty list followed by dozens of intermediate pages.
        internal void ReplacePage(RoomLine[] page)
        {
            if (page.Length==0 && Count==0) return;
            CheckReentrancy();
            Items.Clear();
            if (Items is List<RoomLine> rows) rows.AddRange(page);
            else foreach (var row in page) Items.Add(row);
            NotifyReset();
        }

        internal void DropPrefix(int count, RoomLine first)
        {
            CheckReentrancy();
            if (Items is List<RoomLine> rows) rows.RemoveRange(0, count);
            else while (count-- > 0) Items.RemoveAt(0);
            Items[0] = first;
            NotifyReset();
        }

        private void NotifyReset()
        {
            OnPropertyChanged(new(nameof(Count)));
            OnPropertyChanged(new("Item[]"));
            OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }

    private void ReleaseHistoryCapacity()
    {
        // Keep normal live and recent-room buffers warm. A one-off history
        // search should not leave its peak arrays on the cached page forever.
        messages.ReleaseExcess();
        if (messageIds.EnsureCapacity(0) > 2048) messageIds.TrimExcess();
        if (serverIds.EnsureCapacity(0) > 2048) serverIds.TrimExcess();
    }

    private void InsertHistory(ChatMessage[] rows)
    {
        // HTTP pages arrive sorted. At a clean prepend boundary only one
        // existing header changes, regardless of the number of older rows.
        if (messages.Count == 0 || rows[^1].Time >= messages[0].Message.Time)
        {
            foreach (var row in rows) InsertMessage(row);
            return;
        }
        ThreadLoading.IsVisible = false;
        for (int i = 0; i < rows.Length; i++)
        {
            ConfirmDelivery(rows[i]);
            messages.Insert(i, Line(rows[i], i == 0 ? null : rows[i - 1]));
        }
        messages[rows.Length] = Line(messages[rows.Length].Message, rows[^1]);
    }

    // Only a short private page and the essence API's explicit end are definitive.
    // Normal room pages occasionally return a zero or repeated cursor at midnight.
    // Probe the earliest raw timestamp, then step past an inclusive boundary.
    private static long HistoryCursor(HistoryPage page, long request, long held, bool initial,
        int fresh, ref int misses)
    {
        if (initial) misses = 0;
        if (page.AtEnd) return 0;
        if (page.Cursor > 0 && (request <= 0 || page.Cursor < request))
        {
            misses = 0;
            return page.Cursor;
        }
        var earliest = page.Oldest > 0 ? page.Oldest : held;
        if (earliest > 0 && (request <= 0 || earliest < request))
        {
            misses = 0;
            return earliest;
        }
        if (initial || request <= 1) return 0;
        if (fresh > 0) misses = 0;
        else if (++misses >= 2) return 0;
        return request - 1;
    }

    private bool CanReadEarlier => mounted && active != null && threadSource is { IsCancellationRequested: false } &&
        older > 0 && cachedMain == null && !reading && !restoringViewport && !scrollQueued && !aligningTail && !historyFailed &&
        emptyHistoryPages < MaxEmptyBurst && (!Sample || sampleHistory != null);

    private void QueueHistory()
    {
        if (historyQueued || !CanReadEarlier) return;
        historyQueued = true;
        int version = scrollVersion;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != scrollVersion) return;
            historyQueued = false;
            if (!CanReadEarlier || !Feed.IsEffectivelyVisible || Feed.Bounds.Height <= 0) return;
            Feed.UpdateLayout();
            if (!CanReadEarlier || ScrollOf(Feed) is not { } scroll || scroll.Viewport.Height <= 0) return;
            // A zero offset while the first page is being measured is not an
            // instruction to load older messages. Only fill a genuinely short page.
            if ((!nearBottom && scroll.Offset.Y <= 48) || scroll.Extent.Height <= scroll.Viewport.Height + 1)
                _ = ReadAsync(older, threadSource!.Token);
        }, DispatcherPriority.Background);
    }

    private sealed record HistoryAnchor(string Id, double Y);

    private HistoryAnchor? FirstVisible()
    {
        if (ScrollOf(Feed) is not { } scroll || scroll.Extent.Height <= scroll.Viewport.Height + 1) return null;
        HistoryAnchor? first = null;
        foreach (var container in Feed.GetVisualDescendants().OfType<ListBoxItem>())
        {
            if (container.DataContext is not RoomLine row || container.TranslatePoint(default, scroll) is not { } point ||
                point.Y + container.Bounds.Height <= 0 || point.Y >= scroll.Viewport.Height) continue;
            if (first == null || first.Y > point.Y) first = new(row.Message.Id, point.Y);
        }
        return first;
    }

    private void RestoreHistory(HistoryAnchor? anchor)
    {
        if (anchor == null) { QueueScroll(); return; }
        int version = scrollVersion;
        restoringViewport = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (version != scrollVersion || !mounted) return;
            try
            {
                if (ScrollOf(Feed) is not { } scroll ||
                    messages.FirstOrDefault(x => x.Message.Id == anchor.Id) is not { } held) return;
                Feed.UpdateLayout();
                // Virtualization estimates row heights. Re-realize the same message
                // if necessary, then compensate using its measured screen position.
                if (Feed.ContainerFromItem(held) == null)
                {
                    Feed.ScrollIntoView(held);
                    Feed.UpdateLayout();
                }
                for (int i = 0; i < 3; i++)
                {
                    if (Feed.ContainerFromItem(held)?.TranslatePoint(default,scroll) is not { } point) break;
                    double delta = point.Y - anchor.Y;
                    if (Math.Abs(delta) < 1) break;
                    scroll.Offset = new Vector(scroll.Offset.X, Math.Max(0,scroll.Offset.Y+delta));
                    Feed.UpdateLayout();
                }
                nearBottom = TailVisible(scroll);
            }
            finally
            {
                restoringViewport = false;
                QueueHistory();
            }
        }, DispatcherPriority.Normal);
    }
}
