using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    // Drive the real virtualizing list with a deterministic, offline HTTP page.
    private void CheckRoomBottom(Action<bool,string> check, Action layout)
    {
        if (!Sample || active==null || CurrentChannel is not { } channel || threadSource==null)
            throw new InvalidOperationException("The isolated room fixture is required.");
        var scroll=MessageScroll() ?? throw new InvalidOperationException("Missing room viewport.");
        var rows=Enumerable.Range(0,50).Select(i=>new ChatMessage(
            "bottom-"+i,1_776_000_000_000L+(i==11 ? 10 : i)*1000L,active.Name,active.Id,"",
            i%7==0 ? "一条跨行的消息\n第二行\n第三行" : "消息 "+i,"",i==48 ? SamplePicture : "","","")
            { ServerMessageId=(ulong)(10_000+i) }).ToArray();
        var state=new RoomReadState();
        state.Seen(active.Id,channel,true,rows[^1]);
        var read=state.Get(channel.Id);
        List<long> requests=[];
        sampleHistory=(cursor,_) =>
        {
            requests.Add(cursor);
            return Task.FromResult(cursor==0
                ? new HistoryPage(rows,rows[0].Time,rows[0].Time,false)
                : new HistoryPage([],0,0,true));
        };
        void Open(RoomMark? mark)
        {
            ClearMessages();
            _=ReadAsync(0,threadSource.Token,first:true);
            CaptureUnread(mark);
            layout();
        }
        double Gap() => scroll.Extent.Height-scroll.Viewport.Height-scroll.Offset.Y;
        bool AtEnd() => nearBottom && TailVisible(scroll) && Math.Abs(Gap())<=1;
        Open(read);
        check(read is { Count:0 } && messages.Count==50 && AtEnd() && !JumpUnread.IsVisible &&
            messages.All(m=>!m.StartsUnread) && requests.SequenceEqual([0L]),
            $"A reopened read room shows the measured last message without prefetching history (gap {Gap():0.#})");

        Image? VisiblePhoto() => Feed.GetVisualDescendants().OfType<Image>().FirstOrDefault(image=>
            image.Classes.Contains("chatImage") && image.IsEffectivelyVisible && image.DataContext is RoomLine { Message.HasPicture:true });
        if (VisiblePhoto() is { } photo)
        {
            // Re-entering a row can bind a placeholder, a cached thumbnail or a
            // different orientation. None of them may change the scroll range.
            var original=SampleScene();
            try
            {
                var initial=photo.Bounds.Size;
                var offset=scroll.Offset;
                var portrait=new DrawingImage { Drawing=new GeometryDrawing
                    { Brush=Brushes.SkyBlue,Geometry=new RectangleGeometry(new Rect(0,0,150,300)) } };
                bool stable=initial.Height>0;
                for (int i=0; i<12; i++)
                {
                    photo.Source=(i%3) switch { 0=>null, 1=>portrait, _=>original };
                    layout();
                    stable &= AtEnd() && scroll.Offset==offset && ReferenceEquals(VisiblePhoto(),photo)
                        && photo.Bounds.Size==initial;
                }
                check(stable && requests.Count==1,
                    $"12 delayed thumbnail changes keep the same row, slot {initial}, offset and last bubble (gap {Gap():0.#})");
                var max=new Size(245,220);
                check(RoomThumbnail.Slot(rows[48] with { ImageWidth=600,ImageHeight=1200 },max)==new Size(110,220) &&
                    RoomThumbnail.Slot(rows[48] with { ImageWidth=1600,ImageHeight=800 },max)==new Size(245,123) &&
                    RoomThumbnail.Slot(rows[48],max)==new Size(212,162) && RoomThumbnail.Slot(rows[0],max)==default,
                    "Room thumbnail sizing uses declared dimensions, a bounded unknown slot and no space for text rows");
            }
            finally
            {
                if (VisiblePhoto() is { } visible) visible.Source=original;
                layout();
            }
        }
        else check(false,"Expected a realized photo near the last message");

        QueueScroll();
        ReadHistory();
        scroll.Offset=new Vector(0,scroll.Offset.Y-350);
        layout();
        var held=FirstVisible();
        var heldOffset=scroll.Offset;
        Append(rows[^1] with { Id="bottom-50", Time=rows[^1].Time+1000, ServerMessageId=10_050 },scroll:false);
        QueueScroll();
        layout();
        var after=FirstVisible();
        check(!nearBottom && !TailVisible(scroll) && Gap()>1 && scroll.Offset==heldOffset &&
            held!=null && after!=null && after.Id==held.Id &&
            Math.Abs(after.Y-held.Y)<3 && requests.Count==1,
            $"An upward gesture cancels pending bottom alignment and new messages preserve the reading position ({held} to {after}, gap {Gap()}, near {nearBottom}, requests {requests.Count})");
        Latest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        layout();
        check(AtEnd(),"Latest resumes automatic bottom alignment");

        state=new RoomReadState();
        state.Seen(active.Id,channel,true,rows[10]);
        state.Probe(active.Id,channel,true,rows,state.Get(channel.Id));
        Open(state.Get(channel.Id));
        check(AtEnd() && firstUnread?.Message.Id==rows[11].Id && JumpUnread.IsVisible &&
            messages.Count(m=>m.StartsUnread)==1 && requests.SequenceEqual([0L,0L]),
            "An unread room opens at the bottom and offers the first unread ID even within the same millisecond");
        var heldDivider=firstUnread;
        CaptureUnread(read);
        layout();
        check(AtEnd() && entryMark==null && firstUnread==null && heldDivider is { StartsUnread:false } &&
            messages.All(m=>!m.StartsUnread) && !JumpUnread.IsVisible,
            "Reactivating a read room clears the previous divider and jump button on retained rows");
        CaptureUnread(state.Get(channel.Id));
        QueueScroll();
        layout();
        JumpUnread.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        layout();
        var target=firstUnread==null ? null : Feed.ContainerFromItem(firstUnread)?.TranslatePoint(default,scroll);
        check(!nearBottom && !JumpUnread.IsVisible && target is { Y:>=0 } && target.Value.Y<scroll.Viewport.Height,
            "Only the unread button scrolls back to the first unread message");

        Latest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Open(null);
        check(AtEnd() && firstUnread==null && !JumpUnread.IsVisible && requests.SequenceEqual([0L,0L,0L]),
            "Opening another room discards pending alignment and prior unread state");

        var olderPage=new TaskCompletionSource<HistoryPage>();
        sampleHistory=(_,_)=>olderPage.Task;
        Previous.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        bool pendingHistory=reading && !nearBottom;
        Latest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        layout();
        var previous=rows[0] with { Id="older",Time=rows[0].Time-1000,ServerMessageId=9999 };
        olderPage.SetResult(new HistoryPage([previous],0,previous.Time,true));
        layout();
        check(pendingHistory && !reading && AtEnd() && messages[0].Message==previous,
            "An older page that arrives after clicking Latest cannot restore the previous history anchor");
    }

    private void CheckHistoryResume(Action<bool,string> check,Action layout,Action away,Action back)
    {
        if (!Sample || !mounted || direct || active==null) throw new InvalidOperationException();
        var id=active.Id;
        ClearMessages();
        for (int i=0;i<40;i++)
            Append(new ChatMessage("resume-"+i,1_776_000_000_000L+i*1000L,active.Name,id,"",
                "阅读历史 "+i,"","","",""));
        layout();
        var scroll=MessageScroll() ?? throw new InvalidOperationException("Missing room viewport.");
        scroll.Offset=new Vector(0,scroll.Offset.Y/2);
        layout();
        var anchor=FirstVisible();
        away();
        layout();
        back();
        layout();
        var restored=FirstVisible();
        check(active?.Id==id && !nearBottom && anchor!=null && restored!=null &&
            anchor.Id==restored.Id && Math.Abs(anchor.Y-restored.Y)<3,
            $"Returning to the same open tab restores the intentionally browsed history row and its offset ({anchor} to {restored}, near {nearBottom})");
        BeginThread();
        layout();
    }
}
