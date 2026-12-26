using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    internal void CheckHistory(Action<bool,string> check, Action layout)
    {
        if (!Sample || !mounted || active == null || threadSource == null)
            throw new InvalidOperationException("The offline chat fixture is required.");
        string label = direct ? "Inbox" : "Rooms";
        long noon = new DateTimeOffset(DateTime.Today.AddHours(12)).ToUnixTimeMilliseconds();
        long yesterday = noon - 86_400_000, earlier = yesterday - 86_400_000;
        HistoryPage Parse(string json) => RoomService.ParseHistory(JsonElement.Parse(json),direct,MessageScope.Member);
        string removed = string.Join(',', Enumerable.Repeat($$"""{"messageType":"DELETE","timestamp":{{yesterday}}}""",10));
        var hidden = Parse(direct ? $$"""{"data":[{{removed}}],"lastTime":{{noon}}}""" :
            $$"""{"nextTime":0,"message":[{"msgType":"TEXT","msgTime":{{yesterday}},"senderId":"121569667","bodys":{"text":"system"} }]}""");
        check(hidden.Rows.Count == 0 && !hidden.AtEnd && hidden.Oldest == yesterday,
            label+" keeps the raw timestamp when a whole history page is filtered out");
        var tail = Parse(direct ? $$"""{"data":[{"messageId":7,"timestamp":{{earlier}}}],"lastTime":{{earlier}}}""" :
            """{"message":[],"nextTime":0}""");
        int misses = 0;
        check(HistoryCursor(hidden,noon,noon,false,0,ref misses) == yesterday && misses == 0 &&
            (direct ? tail.AtEnd && HistoryCursor(tail,earlier+1,earlier+1,false,1,ref misses) == 0 :
            !tail.AtEnd && HistoryCursor(tail,earlier,earlier,false,0,ref misses) == earlier-1 &&
            HistoryCursor(tail,earlier-1,earlier,false,0,ref misses) == 0),
            label+" distinguishes a stalled cursor from a confirmed final page");
        var scroll = ScrollOf(Feed) ?? throw new InvalidOperationException("Missing history scroll viewer.");
        ChatMessage Row(long time) => new("history-"+time,time,"小羽","9000","","历史消息 "+time,"","","","");
        var firstBlock = Enumerable.Range(1,20).Select(i => Row(yesterday - (21-i)*60_000)).ToArray();
        var secondBlock = Enumerable.Range(1,12).Select(i => Row(earlier - (13-i)*60_000)).ToArray();
        List<long> cursors = [];
        var delayed = new TaskCompletionSource<HistoryPage>();
        var late = new TaskCompletionSource<HistoryPage>();
        CancellationToken token = default;
        try
        {
            ClearMessages();
            sampleHistory = (cursor,ct) =>
            {
                cursors.Add(cursor);
                return cursors.Count switch
                {
                    1 => Task.FromResult(new HistoryPage([Row(noon)],0,noon,false)),
                    2 => Task.FromResult(hidden),
                    3 => Task.FromResult(new HistoryPage(firstBlock,yesterday,firstBlock[0].Time,false)),
                    4 => delayed.Task,
                    5 when direct => Task.FromResult(tail),
                    5 => Task.FromResult(new HistoryPage([secondBlock[0]],cursor,cursor,false)),
                    _ => Task.FromResult(new HistoryPage([],0,0,true))
                };
            };
            _ = ReadAsync(0, threadSource.Token, first:true);
            layout();
            check(cursors.SequenceEqual([0L,noon,yesterday]) && messages.Count == 21 &&
                older == firstBlock[0].Time && scroll.Offset.Y > 48,
                label+" fills a short first viewport through an all-filtered page and across midnight");
            scroll.Offset = new Vector(0,18);
            layout();
            var anchor = FirstVisible();
            QueueHistory();
            QueueHistory();
            layout();
            check(anchor != null && cursors.Count == 4 && reading && !Previous.IsEnabled,
                label+" repeated top-edge events share one pending history request");
            delayed.SetResult(new([..secondBlock,firstBlock[0]],0,secondBlock[0].Time,false));
            layout();
            var held = messages.FirstOrDefault(x => x.Message.Id == anchor?.Id);
            double y = held == null ? double.NaN : Feed.ContainerFromItem(held)?.TranslatePoint(default,scroll)?.Y ?? double.NaN;
            check(anchor != null && Math.Abs(y-anchor.Y) < 3 && messages.Count == 33 && older == secondBlock[0].Time &&
                messageIds.Count == messages.Count && messages.Select(x => x.Message.Time).SequenceEqual(messages.Select(x => x.Message.Time).Order()),
                $"{label} prepend de-duplicates and preserves the reading anchor ({anchor?.Y:0.#} to {y:0.#})");
            scroll.ScrollToHome();
            layout();
            check(older == 0 && !Previous.IsEnabled && !reading && cursors.Count == (direct ? 5 : 6),
                label+" the next scroll to the top reaches the final page and stops requesting");
            older = earlier - 7_200_000;
            sampleHistory = (_,_) => Task.FromException<HistoryPage>(new IOException("Offline history failure"));
            _ = ReadAsync(older,threadSource.Token);
            layout();
            check(historyFailed && Previous.IsEnabled && older > 0 && !CanReadEarlier,
                label+" a network error keeps the cursor for manual retry without an automatic retry loop");
            sampleHistory = (_,ct) => { token = ct; return late.Task; };
            Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            BeginThread();
            late.SetResult(new([Row(earlier)],0,earlier,false));
            layout();
            check(token.IsCancellationRequested && messages.All(x => !x.Message.Id.StartsWith("history-")) && !reading,
                label+" switching conversations discards late history pages and resets pending state");
            sampleHistory = null;
            CheckHistoryRelease(label, check, layout);
            if (!direct) CheckRoomBottom(check,layout);
        }
        finally
        {
            sampleHistory = null;
            BeginThread();
            layout();
        }
    }

    private void CheckHistoryRelease(string label, Action<bool,string> check, Action layout)
    {
        if (!Sample) throw new InvalidOperationException();
        ClearMessages();
        const int count = 2200;
        const long first = 1_776_000_000_000;
        ChatMessage Row(int i) => new($"retention-{i}", first + i * 1000L, "小羽", "9000", "",
            "历史消息", "", i % 10 == 0 ? SamplePicture : "", "", "");
        for (int i = 0; i < count; i++)
        {
            var row = Row(i);
            messageIds.Add(row.Id);
            InsertMessage(row);
        }
        var held = messages[^1];
        int changes = 0;
        void Changed(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => changes++;
        messages.CollectionChanged += Changed;
        try
        {
            var page = Enumerable.Range(-50, 50).Select(Row).ToArray();
            foreach (var row in page) messageIds.Add(row.Id);
            InsertHistory(page);
            check(changes == page.Length + 1 && messages.Count == count + page.Length &&
                !messages[50].ShowHeader && messages[0].ShowHeader && ReferenceEquals(held, messages[^1]),
                label+" prepending beyond 2,200 messages updates only the existing boundary row");
            if (!direct)
            {
                bool visible = Details.IsVisible;
                Details.IsVisible = true;
                RefreshGallery();
                var newest = Gallery.Children.FirstOrDefault();
                RefreshGallery();
                check(Gallery.Children.Count == 9 && MorePhotos.IsVisible && newest == Gallery.Children[0] &&
                    newest?.DataContext == messages[^10] && Gallery.Children[^1].DataContext == messages[^90],
                    "A large album reuses its nine newest thumbnails in reverse time order");
                displayLimit = 177;
                RefreshGallery();
                layout();
                DetailsScroll.ScrollToEnd();
                layout();
                var thumbnails = Gallery.Children.OfType<AlbumTile>().Select(tile => (Image)tile.Child!).ToArray();
                bool endLoaded = thumbnails.Length == displayLimit && thumbnails[0].Source == null &&
                    thumbnails[^1].Source != null && thumbnails.Count(image => image.Source != null) is > 0 and < 80;
                DetailsScroll.ScrollToHome();
                layout();
                check(endLoaded && thumbnails[^1].Source == null && Gallery.Children[0] == newest,
                    "Scrolling a 177-photo album releases offscreen readers without collapsing the album");
                displayLimit = 9;
                RefreshGallery();
                Details.IsVisible = visible;
                if (!visible) Gallery.Children.Clear();
            }
            changes = 0;
            TrimFeed();
            QueueScroll();
            layout();
            check(changes == 1 && messages.Count == 500 && messages[0].ShowHeader &&
                messageIds.SetEquals(messages.Select(x => x.Message.Id)) && ReferenceEquals(held, messages[^1]) &&
                messages.Capacity <= 2048 && messageIds.EnsureCapacity(0) <= 2048 &&
                older == first + (count - 500) * 1000L && Previous.IsEnabled,
                label+" a single trim releases peak history buffers and preserves the live tail and older cursor");
        }
        finally { messages.CollectionChanged -= Changed; }
    }
}
