using System.Globalization;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Desktop48.Social;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48.Media;

internal sealed partial class LiveChatPanel
{
    internal sealed record Contributor(string Name,string Avatar,long? Amount);
    private readonly TextBlock _onlineValue=Label("—",14,TextColor,true);
    private readonly TextBlock _totalValue=Label("—",14,GiftColor,true);
    private readonly ScrollViewer _rankScroll=new()
    {
        IsVisible=false,HorizontalScrollBarVisibility=Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled
    };
    private readonly StackPanel _rankList=new() { Spacing=3,Margin=new Thickness(10,8,16,8) };
    private readonly TextBlock _rankCaption=Label("",12,Secondary);
    private Grid _chatBody=null!,_metrics=null!,_connection=null!;
    private FeedTabs _tabs=null!;
    private Contributor[]? _leaders;
    private long? _people,_amount;
    private bool _rankDirty=true;
    private static string L(string chinese,string english)=>Appearance.English ? english : chinese;

    private StackPanel BuildLiveHeader()
    {
        _tabs=new FeedTabs([(L("互动","Chat"),Glyph.Chat),(L("贡献榜","Top gifts"),Glyph.Trophy)],
            index=>SelectRank(index==1)) {Height=32,HorizontalAlignment=HorizontalAlignment.Center};
        _tabs.SetPadding(14);
        _tabs.Select(0);
        var tabs=new Border { Background=Skin.ControlFill,CornerRadius=new CornerRadius(20),Padding=new Thickness(3),
            HorizontalAlignment=HorizontalAlignment.Center,Child=_tabs };
        _rankCaption.Margin=new Thickness(6,4,4,7);
        _rankCaption.HorizontalAlignment=HorizontalAlignment.Center;
        var ranks=Column(_rankList,_rankCaption);
        ranks.VerticalAlignment=VerticalAlignment.Top;
        _rankScroll.Content=ranks;
        _status.MaxLines=1;
        _connection=Row("*,Auto",_status,_retry);
        Grid Stat(Glyph glyph,string caption,TextBlock value,IBrush ink,string tip)
        {
            var stat=Row("Auto,Auto,*",Symbol(glyph,15,ink),Label(caption,12,Secondary),value);
            stat.ColumnSpacing=5;
            ToolTip.SetTip(stat,tip);
            return stat;
        }
        _metrics=Row("*,Auto,*",
            Stat(Glyph.People,L("在线","Online"),_onlineValue,NameColor,
                L("直播聊天室在线人数，约每 15 秒刷新。仅计入聊天室连接。","Chat connections only. Updates about every 15 seconds.")),
            new Border { Width=1,Height=12,Background=Divider },
            Stat(Glyph.Gift,L("礼物","Gifts"),_totalValue,GiftColor,
                L("平台推送的本场累计礼物流水，缺失时显示 —。","Cumulative gifts for this stream. A dash means unavailable.")));
        _metrics.IsVisible=false;
        var line=Row("Auto,*",_indicator,new Grid { Children={_metrics,_connection} });
        line.Height=26;
        var header=Column(tabs,line);
        header.Spacing=5;
        return header;
    }

    private void ShowMetrics(bool connected)
    {
        _metrics.IsVisible=connected;
        _connection.IsVisible=!connected;
    }

    internal void SelectRank(bool show)
    {
        if (_disposed || show==_rankScroll.IsVisible) return;
        _tabs.Select(show ? 1 : 0);
        _rankScroll.IsVisible=show;
        _chatBody.IsVisible=!show;
        if (show) RenderRank();
        else RenderMessages();
        if (!StartupProbe.Active && MainWindow.MotionAllowed())
            Entrance.Animate(show ? _rankScroll : _chatBody,show ? 8 : -8,0,0,150,.65f);
    }

    private static long? CountOf(string raw)=>long.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out var n)
        && n is >=0 and <=999_999_999_999 ? n : null;

    private static Contributor[]? ParseLeaders(JsonElement list)
    {
        if (list.ValueKind!=JsonValueKind.Array) return null;
        var result=new List<Contributor>();
        var seen=new HashSet<string>();
        foreach (var item in list.EnumerateArray().Take(100))
        {
            if (item.ValueKind!=JsonValueKind.Object) continue;
            var profile=Nested(item,"user");
            var id=profile.Str("userId","id");
            if (id.Length==0) id=item.Str("userId");
            var name=Shorten(profile.Str("userName","nickName","nickname"),40);
            if (name.Length==0 && id.Length==0) continue;
            if (id.Length>0 && !seen.Add(id)) continue;
            var avatar=Images.Normalize(profile.Str("userAvatar","avatar","headerUrl","avatarUrl"));
            if (!Uri.TryCreate(avatar,UriKind.Absolute,out var uri) || !AttachmentHttp.Trusted(uri)) avatar="";
            result.Add(new(name,avatar,CountOf(item.Str("money"))));
        }
        return result.ToArray();
    }

    // Keep only the most recent platform snapshot. No history, disk writes or per-gift addition.
    private void ApplyLiveUpdate(long? money,Contributor[]? leaders)
    {
        if (money.HasValue && money!=_amount)
        {
            _amount=money;
            PublishMetrics();
        }
        if (leaders==null || _leaders!=null && _leaders.SequenceEqual(leaders)) return;
        _leaders=leaders;
        _rankDirty=true;
        if (_rankScroll.IsVisible && IsEffectivelyVisible) RenderRank();
    }
    private void PublishMetrics()
    {
        static string Format(long? value)=>value?.ToString("N0") ?? "—";
        _onlineValue.Text=Format(_people);
        _totalValue.Text=Format(_amount);
        var online=_people==null ? "" : _onlineValue.Text+L(" 在线"," online");
        var gifts=_amount==null ? "" : _totalValue.Text+L(" 礼物"," gifts");
        AudienceChanged?.Invoke(online.Length>0 && gifts.Length>0 ? online+"  ·  "+gifts : online+gifts);
    }
    private void ResetMetrics()
    {
        _statusUntil=0;
        _people=_amount=null;
        _leaders=null;
        _rankList.Children.Clear();
        _rankDirty=true;
        ShowMetrics(false);
        PublishMetrics();
        if (!_disposed && _rankScroll.IsVisible) RenderRank();
    }
    private void RenderRank()
    {
        if (!_rankDirty) return;
        _rankDirty=false;
        var children=_rankList.Children;
        _rankCaption.IsVisible=_leaders is {Length:>0};
        _rankCaption.Text=L($"仅展示平台推送的 {_leaders?.Length} 个名次",$"Showing {_leaders?.Length} ranks provided by Pocket");
        if (_leaders is not {Length:>0})
        {
            children.Clear();
            var empty=Label(_leaders==null ? L("等待本场榜单推送…","Waiting for live rankings…") :
                L("本场暂无贡献记录","No gifts yet"),13,Secondary);
            empty.HorizontalAlignment=HorizontalAlignment.Center;
            empty.Margin=new Thickness(0,24);
            children.Add(empty);
            return;
        }
        // Update in place so a new gift never resets the scroll position or reloads unchanged avatars.
        for (int i=0;i<_leaders.Length;i++)
        {
            var entry=_leaders[i];
            if (i<children.Count && Equals(children[i].Tag,entry)) continue;
            var name=entry.Name.Length>0 ? entry.Name : L("匿名用户","Anonymous");
            var rank=Label((i+1).ToString(),12,i<3 ? Brushes.White : Secondary,true);
            rank.HorizontalAlignment=HorizontalAlignment.Center;
            var medal=new Border { Width=22,Height=22,CornerRadius=new CornerRadius(11),Child=rank,
                Background=i switch { 0=>Brush.Parse("#BC790E"),1=>Brush.Parse("#72809E"),
                    2=>Brush.Parse("#B3674C"),_=>Brushes.Transparent } };
            var label=Label(name,13,TextColor,true);
            ToolTip.SetTip(label,name);
            var first=StringInfo.GetNextTextElement(name);
            var amount=Label(entry.Amount?.ToString("N0") ?? "—",13,i<3 ? NameColor : TextColor,true);
            var avatar=new Border { Background=Skin.Surface,CornerRadius=new CornerRadius(19),Padding=new Thickness(2),
                Child=Portrait(entry.Avatar,first,34) };
            var row=Row("22,38,*,Auto",medal,avatar,label,amount);
            row.ColumnSpacing=7;
            var tile=new Border { Tag=entry,CornerRadius=new CornerRadius(12),Padding=new Thickness(9,9),
                Background=i==0 ? Skin.Soft : i<3 ? Skin.ControlFill : Brushes.Transparent,Child=row };
            if (i<children.Count) children[i]=tile;
            else children.Add(tile);
        }
        if (children.Count>_leaders.Length) children.RemoveRange(_leaders.Length,children.Count-_leaders.Length);
    }

    private async Task ReadPeople(NimSession session,CancellationToken token)
    {
        try
        {
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(15));
            do
            {
                if (token.IsCancellationRequested || session!=_session || session.Completion.IsCompleted) break;
                long? n=null;
                bool stop=false;
                try { n=ReadOnline(await session.RequestAsync(13,13,[],token,8000)); }
                catch (NimException ex) when (ex.Status is 401 or 403 or 429) { stop=true; }
                catch (Exception e) when (e is not OutOfMemoryException) { }
                if (token.IsCancellationRequested || session!=_session || session.Completion.IsCompleted) break;
                if (n!=_people) { _people=n; PublishMetrics(); }
                if (stop) break;
            } while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) { }
    }

    // Room-info responses may wrap the property map. Keep decoding bounded, and reject malformed values.
    internal static long? ReadOnline(byte[] bytes)
    {
        if (bytes.Length is 0 or >65536) return null;
        int budget=64;
        long? Read(byte[] body,int offset,int depth)
        {
            if (--budget<0 || depth>4) return null;
            try
            {
                var fields=NimWire.Decode(body,ref offset);
                if (fields.TryGetValue(101,out var raw) && raw.Length is >0 and <=10)
                    return CountOf(fields.Text(101));
                foreach (var value in fields.Values)
                {
                    if (budget<=0) break;
                    if (value.Length>=4 && Read(value,0,depth+1) is long count) return count;
                }
            }
            catch (Exception e) when (e is InvalidDataException or OverflowException or ArgumentOutOfRangeException) { }
            return null;
        }
        for (int i=0;i<Math.Min(8,bytes.Length) && budget>0;i++)
            if (Read(bytes,i,0) is long n) return n;
        return null;
    }
}
