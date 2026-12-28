using System.Threading.Channels;
using Avalonia.Threading;

namespace Desktop48.Media;

internal partial class PlayerWindow
{
    private CancellationTokenSource? _biliChat;
    private Task _biliWorker = Task.CompletedTask;

    private void StartBiliChat()
    {
        if (_closed || !_ready || !_showComments || !Source.HasBiliComments || _biliChat!=null ||
            StartupProbe.Active && !_probeBiliPlayer || Source.CanReopen?.Invoke()==false) return;
        var owner=_biliChat=new CancellationTokenSource();
        var source=Source;
        if (source.Show!=null)
            OnLine("",Appearance.English ? "Looking for an official simulcast…" : "正在匹配官方同步直播…",false);
        _biliWorker=Task.Run(()=>WatchChat(source,owner));
    }

    private void StopBiliChat()
    {
        var owner=_biliChat;
        _biliChat=null;
        owner?.Cancel();
    }

    private async Task WatchChat(StreamSource source,CancellationTokenSource owner)
    {
        var ct=owner.Token;
        void Status(string zh,string en,bool connected=false)
        {
            Dispatcher.UIThread.Post(()=>
            {
                if (_biliChat!=owner || _closed) return;
                string message=Appearance.English ? en : zh;
                Caption.Describe(CommentsButton,Ui.L("隐藏弹幕   D")+" · "+message);
                if (!connected || !_feed.Top) OnLine("",message,false);
            });
        }
        try
        {
            long room=source.BiliRoom;
            if (source.Show is { } show)
            {
                room=await BiliView.FindStage(show,ct);
                if (room==0)
                {
                    Status("未找到同场官方直播，暂无弹幕","No matching official simulcast");
                    return;
                }
            }
            int[] delays=[0,2000,6000,15000];
            for (int i=0;i<delays.Length;i++)
            {
                await Task.Delay(delays[i],ct);
                if (source.CanReopen?.Invoke()==false) return;
                // Backpressure applies only to rendering. The socket must keep reading
                // heartbeats even in busy rooms or when the UI thread is occupied.
                var queue=Channel.CreateBounded<(string Name,string Text)>(new BoundedChannelOptions(5)
                {
                    FullMode=BoundedChannelFullMode.DropOldest, SingleReader=true, SingleWriter=true
                });
                using var attempt=CancellationTokenSource.CreateLinkedTokenSource(ct);
                var reader=RenderComments(queue.Reader,owner,attempt.Token);
                try
                {
                    await BiliDanmaku.Listen(room,()=>Status($"已连接 B 站弹幕 · {room}",$"Bilibili chat · {room}",true),
                        (name,text)=>
                        {
                            if (CommentCapture.Key(source) is { } key) CommentCapture.Receive(key,text);
                            queue.Writer.TryWrite((name,text));
                        },attempt.Token,i);
                    return;
                }
                catch (BiliDanmaku.Unavailable) { throw; }
                catch (Exception ex) when (!ct.IsCancellationRequested && i<delays.Length-1 &&
                    ex is IOException or System.Net.WebSockets.WebSocketException or HttpRequestException or OperationCanceledException)
                {
                    if (i==0) Status("弹幕连接中断，正在重连…","Reconnecting to chat…");
                }
                finally
                {
                    attempt.Cancel();
                    queue.Writer.TryComplete();
                    try { await reader; } catch (OperationCanceledException) { }
                }
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!ct.IsCancellationRequested)
                Status("弹幕暂不可用，可重新打开弹幕重试","Chat unavailable. Toggle chat to retry.");
        }
        finally
        {
            await Dispatcher.UIThread.InvokeAsync(()=>
            {
                if (_biliChat==owner) _biliChat=null;
                owner.Dispose();
            });
        }
    }

    private async Task RenderComments(ChannelReader<(string Name,string Text)> reader,
        CancellationTokenSource owner,CancellationToken ct)
    {
        await foreach (var row in reader.ReadAllAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            await Dispatcher.UIThread.InvokeAsync(()=>
            {
                if (_closed || owner!=_biliChat || ct.IsCancellationRequested) return;
                if (Source.CanReopen?.Invoke()==false) { StopBiliChat(); return; }
                if (!_ready || _paused) return;
                OnLine(row.Name,row.Text,false);
                if (_probeBiliPlayer) _probeCommentCount++;
            },DispatcherPriority.Background);
            await Task.Delay(300,ct);
        }
    }
}
