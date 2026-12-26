using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Desktop48.Social;

public partial class RoomsView
{
    private void CheckRoomSwitch(Action<bool,string> check,Action layout)
    {
        if (!Sample || direct || !mounted || active==null || !FollowingLive)
            throw new InvalidOperationException("Expected the isolated main room.");
        var first=active;
        var other=displayed.First(x=>x.Peer.Id!=first.Id).Peer;
        var scroll=MessageScroll() ?? throw new InvalidOperationException("Expected the room viewport.");
        var page=Enumerable.Range(0,50).Select(i=>new ChatMessage("switch-"+i,
            1_776_000_000_000L+i*1000L,first.Name,first.Id,"",
            i%5==0 ? "第一行\n第二行\n第三行" : "消息 "+i,"",i==48 ? SamplePicture : "","","")
            { ServerMessageId=(ulong)(1000+i) }).ToArray();
        HistoryPage initial=new(page,page[0].Time,page[0].Time,false);
        int changes=0,empty=0,loading=0,scrolled=0;
        void Changed(object? sender,NotifyCollectionChangedEventArgs args)
        {
            changes++;
            if (messages.Count==0) empty++;
        }
        void Loading(object? sender,AvaloniaPropertyChangedEventArgs args)
        {
            if (args.Property==IsVisibleProperty && ThreadLoading.IsVisible) loading++;
        }
        void Scrolled(object? sender,ScrollChangedEventArgs args) => scrolled++;
        bool BeforePaint()
        {
            // Normal jobs run ahead of Render. A post-render correction would
            // pass a final-layout check but still show the old offset for a frame.
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            return !scrollQueued && nearBottom && TailVisible(scroll);
        }
        BeginThread();
        layout();
        ClearMessages();
        messages.CollectionChanged+=Changed;
        ThreadLoading.PropertyChanged+=Loading;
        scroll.ScrollChanged+=Scrolled;
        try
        {
            sampleHistory=(_,_)=>Task.FromResult(initial);
            _=ReadAsync(0,threadSource!.Token,first:true);
            check(BeforePaint() && changes==1 && messages.Count==50 && !ThreadLoading.IsVisible,
                "First room page displays all 50 rows at the measured bottom before the initial paint");
            sampleHistory=null;
            layout();
            var saved=messages.ToArray();
            var geometry=(Heading.Bounds,HistoryTools.Bounds,Feed.Bounds,Composer.Bounds);
            var progress=Progress.Text;
            SelectMember(other.Id);
            layout();
            changes=empty=loading=0;
            SelectMember(first.Id);
            bool instant=messages.SequenceEqual(saved) && ReferenceEquals(Feed.ItemsSource,messages) &&
                changes==1 && empty==0 && loading==0 && !ThreadLoading.IsVisible;
            bool aligned=BeforePaint();
            layout();
            check(instant && aligned && TailVisible(scroll) && Progress.Text==progress &&
                geometry==(Heading.Bounds,HistoryTools.Bounds,Feed.Bounds,Composer.Bounds),
                "A to B to A restores the same rows in one update before paint with no blank frame, loader or toolbar shift");

            changes=empty=loading=scrolled=0;
            var offset=scroll.Offset;
            var pending=new TaskCompletionSource<HistoryPage>();
            sampleHistory=(_,_)=>pending.Task;
            _=ReadAsync(0,threadSource!.Token,first:true,refresh:true);
            layout();
            bool stable=reading && Previous.IsEnabled && messages.SequenceEqual(saved) && Progress.Text==progress;
            pending.SetResult(new HistoryPage([..page[..^1],page[^1] with { Id="http-client-id" }],
                page[0].Time,page[0].Time,false));
            bool idle=!scrollQueued;
            layout();
            check(stable && idle && !reading && changes==0 && loading==0 && scrolled==0 &&
                scroll.Offset==offset && messages.SequenceEqual(saved),
                "A delayed duplicate page with a changed client ID causes no row notifications, loading state or scroll");

            var next=page[^1] with { Id="switch-50",Time=page[^1].Time+1000,ServerMessageId=1050 };
            sampleHistory=(_,_)=>Task.FromResult(new HistoryPage([page[^1],next],0,page[^1].Time,false));
            _=ReadAsync(0,threadSource.Token,refresh:true);
            bool updated=BeforePaint();
            layout();
            check(updated && changes==1 && empty==0 && loading==0 && messages.Count==51 &&
                messages.Take(50).SequenceEqual(saved) && messages[^1].Message==next && TailVisible(scroll),
                "A background refresh appends only its new row and preserves all previously bound messages");

            scroll.Offset=new Vector(0,scroll.Offset.Y/2);
            layout();
            var anchor=FirstVisible();
            var newer=next with { Id="switch-51",Time=next.Time+1000,ServerMessageId=1051 };
            sampleHistory=(_,_)=>Task.FromResult(new HistoryPage([next,newer],0,next.Time,false));
            _=ReadAsync(0,threadSource.Token,refresh:true);
            layout();
            var after=FirstVisible();
            check(!nearBottom && anchor!=null && after!=null && anchor.Id==after.Id &&
                Math.Abs(anchor.Y-after.Y)<3 && messages[^1].Message==newer,
                "A silent refresh preserves a manual history position while adding a newer message");

            int before=messages.Count;
            Append(newer with { Id="replayed-client-id" },scroll:false);
            Append(newer with { Id="same-time",ServerMessageId=1052 },scroll:false);
            layout();
            check(messages.Count==before+1 && messages[^2].Message==newer && messages[^1].Message.Id=="same-time",
                "Server ID deduplication preserves separate messages with equal content and timestamps");

            var switchedAccount=new TaskCompletionSource<HistoryPage>();
            sampleHistory=(_,_)=>switchedAccount.Task;
            _=ReadAsync(0,threadSource.Token,first:true,refresh:true);
            var originalOwner=owner;
            try
            {
                owner="other-fixture";
                switchedAccount.SetResult(new HistoryPage([newer with { Id="wrong-owner",ServerMessageId=1053 }],0,0,true));
                layout();
                check(!reading && !messageIds.Contains("wrong-owner") && !serverIds.Contains(1053) && messages.Count==before+1,
                    "A delayed response cannot update the feed or its indexes after the active account changes");
            }
            finally { owner=originalOwner; }

            var late=new TaskCompletionSource<HistoryPage>();
            sampleHistory=(_,_)=>late.Task;
            var token=threadSource.Token;
            _=ReadAsync(0,token,first:true,refresh:true);
            SelectMember(other.Id);
            SelectMember(first.Id);
            SelectMember(other.Id);
            var untouched=messages.ToArray();
            late.SetResult(new HistoryPage([newer with { Id="late",ServerMessageId=1054 }],0,0,true));
            layout();
            check(token.IsCancellationRequested && messages.SequenceEqual(untouched) && !reading &&
                !ThreadLoading.IsVisible && !scrollQueued && TailVisible(scroll),
                "A late room refresh and queued scrolls cannot overwrite the current member after rapid A-B-A-B switching");

            var snapshot=recent.Single(r=>r.Id==first.Id && r.Scope==Scope.SelectedIndex);
            var main=CurrentChannel ?? throw new InvalidOperationException("Expected an isolated channel.");
            SetCurrentChannel(new RoomChannel(main.ServerId,"2","副频道"));
            RememberRoom();
            check(!recent.Any(r=>r.Id==other.Id && r.Scope==Scope.SelectedIndex),
                "A secondary channel cannot overwrite its member's main room snapshot");
            SetCurrentChannel(main);
            int scope=Scope.SelectedIndex;
            binding=true;
            try
            {
                Scope.SelectedIndex=scope==0 ? 1 : 0;
                check(TakeRoom(first)==null,"Room history from a different message filter remains isolated");
            }
            finally { Scope.SelectedIndex=scope; binding=false; }
            recent[recent.IndexOf(snapshot)]=snapshot with { At=snapshot.At-RecentLifetimeMs };
            check(TakeRoom(first)==null,"An expired room snapshot is discarded before opening");

            SelectMember(first.Id);
            ClearMessages();
            StartChat(CurrentChannel ?? throw new InvalidOperationException("Expected an isolated room channel."));
            var opening=new TaskCompletionSource<HistoryPage>();
            sampleHistory=(_,_)=>opening.Task;
            _=ReadAsync(0,threadSource!.Token,first:true);
            var pushed=page[^1] with { Id="first-push" };
            OnPush(pushed);
            layout();
            bool live=messages.Count==1 && messages[0].Message==pushed && !ThreadLoading.IsVisible;
            changes=empty=loading=0;
            opening.SetResult(initial);
            bool atTail=BeforePaint();
            layout();
            check(live && atTail && changes==1 && empty==0 && loading==0 && messages.Count==50 &&
                messages[^1].Message==pushed && messages[0].Message==page[0] && TailVisible(scroll),
                "A push arriving before the first page remains visible and the remaining 49 rows are committed once");
        }
        finally
        {
            messages.CollectionChanged-=Changed;
            ThreadLoading.PropertyChanged-=Loading;
            scroll.ScrollChanged-=Scrolled;
            sampleHistory=null;
            StopChat();
            SelectMember(first.Id);
            BeginThread();
            layout();
        }
    }
}
