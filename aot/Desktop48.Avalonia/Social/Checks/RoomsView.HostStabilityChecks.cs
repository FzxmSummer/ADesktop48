using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Desktop48.Social;

public partial class RoomsView
{
    // Reproduce the mixed photo/placeholder host feed in both window modes.
    internal void CheckHostStability(Action<bool,string> check,Action layout)
    {
        if (!Sample || direct || !mounted || active==null) throw new InvalidOperationException();
        var peer=active;
        var other=displayed.First(x=>x.Peer.Id!=peer.Id).Peer;
        int scope=Scope.SelectedIndex;
        Scope.SelectedIndex=(int)MessageScope.Member;
        BeginThread();
        layout();
        ClearMessages();
        var rows=Enumerable.Range(0,50).Select(i=>new ChatMessage(
            $"host-{i}",1_776_000_000_000L+i*55000L,peer.Name,peer.Id,"",
            i%4==0 ? "今天的演出很开心！\n谢谢大家来看我～" : "",
            i%7==0 ? "照片分享" : "",i%4==0 ? "" : i%3==0 ? "fixture:placeholder" : SamplePicture,"","")
            {
                ServerMessageId=(ulong)(5000+i),
                ImageWidth=i%3==0 ? 0 : i%2==0 ? 600 : 1400,
                ImageHeight=i%3==0 ? 0 : i%2==0 ? 1400 : 600
            }).ToArray();
        int requests=0,events=0;
        var scroll=MessageScroll() ?? throw new InvalidOperationException("Missing chat scroll viewer.");
        void Scrolled(object? sender,ScrollChangedEventArgs args) => events++;
        int SwapSources(int i)
        {
            var photos=Feed.GetVisualDescendants().OfType<RoomThumbnail>().Where(image=>
                image.IsEffectivelyVisible && image.DataContext is RoomLine { Message.HasPicture:true }).ToArray();
            foreach (var photo in photos) photo.Source=i%2==0 ? null : SampleScene();
            return photos.Length;
        }
        bool StableTail(int cycles)
        {
            // Observe from the first paint, not just after the layout queue drains.
            Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
            if (scrollQueued || !nearBottom || !TailVisible(scroll) || messages.Count!=50) return false;
            var offset=scroll.Offset;
            var extent=scroll.Extent;
            var last=Feed.ContainerFromIndex(49);
            events=0;
            for (int i=0;i<cycles;i++)
            {
                if (SwapSources(i)==0) return false;
                layout();
                if (scroll.Offset!=offset || scroll.Extent!=extent || events>0 || scrollQueued ||
                    !nearBottom || !TailVisible(scroll) || !ReferenceEquals(last,Feed.ContainerFromIndex(49)) ||
                    reading || ThreadLoading.IsVisible) return false;
            }
            return true;
        }
        var label="Full";
        try
        {
            sampleHistory=(_,_)=>{ requests++; return Task.FromResult(new HistoryPage(rows,rows[0].Time,rows[0].Time,false)); };
            _=ReadAsync(0,threadSource!.Token,first:true);
            scroll.ScrollChanged+=Scrolled;
            bool firstStable=StableTail(24);
            layout();
            check(firstStable && TailVisible(scroll) && requests==1 && messages.Count==50 && !ThreadLoading.IsVisible,
                $"{label} host-only page with 50 photos, placeholders and text stays at the measured bottom from first paint through 24 image changes ({events} scroll events)");

            // Force a different scroll range. Alternate both cached rooms while
            // their visible image sources repeatedly change after the switch.
            var firstRows=messages.ToArray();
            SelectMember(other.Id);
            ClearMessages();
            var secondRows=rows.Select((row,i)=>row with
            {
                Id="second-"+i, Sender=other.Name,SenderId=other.Id,
                ImageWidth=600,ImageHeight=1500,Picture=i%4==0 ? "" : SamplePicture
            }).ToArray();
            sampleHistory=(_,_)=>{ requests++; return Task.FromResult(new HistoryPage(secondRows,rows[0].Time,rows[0].Time,false)); };
            _=ReadAsync(0,threadSource!.Token,first:true);
            bool switched=StableTail(8);
            var otherRows=messages.ToArray();
            int failures=switched ? 0 : 1;
            for (int i=0;i<11;i++)
            {
                SelectMember(i%2==0 ? peer.Id : other.Id);
                if (!StableTail(4) || !messages.SequenceEqual(i%2==0 ? firstRows : otherRows)) failures++;
            }
            check(failures==0 && requests==2 && !scrollQueued && !historyQueued && active?.Id==peer.Id,
                $"{label} 12 host room changes keep the last row and scroll offset from first paint without reloading ({failures} unstable switches, {requests} requests)");

            int steps=0;
            bool stayed=true;
            for (;steps<18 && scroll.Offset.Y>400;steps++)
            {
                scroll.Offset=new Vector(0,scroll.Offset.Y-132);
                layout();
                stayed &= !nearBottom && !scrollQueued && !restoringViewport &&
                    scroll.Extent.Height-scroll.Viewport.Height-scroll.Offset.Y>20;
            }
            var anchor=FirstVisible();
            check(steps>=10 && stayed && anchor!=null && requests==2,
                label+" continuous upward scrolling over variable-height photos never snaps back to the tail");

            var geometry=(Feed.Bounds,Composer.Bounds,Heading.Bounds,HistoryTools.Bounds);
            int changed=0;
            for (int i=0;i<24;i++)
            {
                changed+=SwapSources(i);
                layout();
                stayed &= !nearBottom && !scrollQueued && requests==2 && !ThreadLoading.IsVisible &&
                    geometry==(Feed.Bounds,Composer.Bounds,Heading.Bounds,HistoryTools.Bounds);
            }
            var after=FirstVisible();
            check(changed>0 && stayed && after!=null && anchor!=null && anchor.Id==after.Id &&
                Math.Abs(anchor.Y-after.Y)<3,
                $"{label} delayed image changes keep the reading anchor ({anchor?.Id} {anchor?.Y:0.#} to {after?.Id} {after?.Y:0.#})");

            events=0;
            var position=scroll.Offset;
            for (int i=0;i<32;i++) layout();
            check(events==0 && position==scroll.Offset && !nearBottom && !scrollQueued && !historyQueued &&
                !restoringViewport && !reading && requests==2,
                $"{label} parked host feed stays idle across 32 layout cycles ({events} scroll events)");

            // An older cached tail can be shorter than today's first HTTP page.
            // Include a wide photo between text rows and an optional own gift.
            ChatMessage[] Page(Peer member,bool gift)
            {
                var result=rows.Select((row,i)=>row with
                {
                    Id=member.Id+"-"+i, Sender=member.Name, SenderId=member.Id,
                    Picture=i==47 ? SamplePicture : "",
                    ImageWidth=1400,ImageHeight=650,Quote="",
                    Body=i==47 ? "" : "晚安，明天见！ "+i
                }).ToArray();
                if (gift) result[^1]=result[^1] with
                {
                    Sender="小羽", SenderId="9000", Body="荧光棒-E × 1",
                    Gift=new("PRESENT_NORMAL","9000","荧光棒-E","1","7","test-order","5049")
                };
                return result;
            }
            void LoadForty(ChatMessage[] page)
            {
                ClearMessages();
                sampleHistory=(_,_)=>Task.FromResult(new HistoryPage(page[10..],page[10].Time,page[10].Time,false));
                _=ReadAsync(0,threadSource!.Token,first:true);
                layout();
            }
            void Backfill(Peer member,ChatMessage[] page,bool browse)
            {
                SelectMember(member.Id);
                layout();
                var response=new TaskCompletionSource<HistoryPage>();
                sampleHistory=(_,_)=>response.Task;
                _=ReadAsync(0,threadSource!.Token,first:true,refresh:true);
                bool restored=messages.Count==40 && TailVisible(scroll) && !ThreadLoading.IsVisible;
                if (browse)
                {
                    scroll.Offset=new Vector(0,scroll.Offset.Y-540);
                    layout();
                }
                var held=FirstVisible();
                response.SetResult(new HistoryPage(page,page[0].Time,page[0].Time,false));
                Dispatcher.UIThread.RunJobs(DispatcherPriority.Normal);
                var firstPaint=FirstVisible();
                bool settled=browse ? !nearBottom : StableTail(8);
                layout();
                var final=FirstVisible();
                bool Same(HistoryAnchor? row)=>held!=null && row?.Id==held.Id && Math.Abs(row.Y-held.Y)<2;
                check(restored && settled && Same(firstPaint) && Same(final) && messages.Count==50 && older==page[0].Time &&
                    messages[^1].Message==page[^1] && !reading && !scrollQueued && !ThreadLoading.IsVisible,
                    $"{label} 40 to 50 rows, gift={page[^1].Gift!=null}, history={browse}, preserve the visible anchor ({held} to {firstPaint} to {final})");
            }
            var a=Page(peer,false);
            var b=Page(other,true);
            LoadForty(a);
            SelectMember(other.Id);
            LoadForty(b);
            Backfill(peer,a,false);
            Backfill(other,b,false);
            LoadForty(b);
            SelectMember(peer.Id);
            Backfill(other,b,true);
            SelectMember(peer.Id);
            layout();
        }
        finally
        {
            scroll.ScrollChanged-=Scrolled;
            sampleHistory=null;
            recent.RemoveAll(r=>r.Id==other.Id && r.Scope==Scope.SelectedIndex);
            Scope.SelectedIndex=scope;
            BeginThread();
            layout();
        }
    }
}
