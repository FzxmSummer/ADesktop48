using Avalonia.Markup.Xaml;

namespace Desktop48;

/// <summary>Only explicit application strings go through the resource map. Chat, names,
/// search text, file paths, server payloads and input are never translated.</summary>
internal static class Ui
{
    private static readonly Lazy<Dictionary<string,string>> English = new(Build);
    internal static string L(string text) => Appearance.English ? English.Value.GetValueOrDefault(text,text) : text;
    private static Dictionary<string,string> Build()
    {
        var map = new Dictionary<string,string>(StringComparer.Ordinal);
        MemberTranslations.Add(map);
        MediaTranslations.Add(map);
        RoomTranslations.Add(map);
        map["下载与录制   Ctrl+J"]="Downloads and recordings   Ctrl+J";
        map["选择本地音视频"]="Open a local video or audio file";
        map["媒体文件"]="Media files";
        map["退出会清除未完成和已暂停的下载，并保存已录制的内容。确认退出吗？"]="Exit and discard unfinished and paused downloads? Live recordings will be saved.";
        map["最小化"]="Minimize";
        map["最大化"]="Maximize";
        map["还原"]="Restore";
        map["全部成员"]="Members";
        map["仅关注"]="Following";
        map["公演日程"]="Schedule";
        map["公演回放"]="Replays";
        map["B 站"]="Bilibili";
        map["搜索已加载的公演"]="Search loaded shows";
        map["搜索成员或标题"]="Search members or titles";
        map["刷新   F5"]="Refresh   F5";
        map["筛选团体"]="Select a group";
        map["加载更多"]="Load more";
        map["搜索回放"]="Find replays";
        map["筛选队伍或成员"]="Select a team or member";
        map["选择回放日期，或输入日期  yyyy-MM-dd"]="Choose a date or type yyyy-MM-dd";
        map["未能加载成员筛选，可到成员页刷新。"]="Member filters unavailable. Refresh on the Members page.";
        map["没有符合条件的场次"]="No matches";
        map["暂时没有内容"]="Nothing here yet";
        map["正在更新…"]="Refreshing…";
        map["进入房间"]="Open room";
        map["查看成员回放"]="View replays";
        map["正在获取播放地址…"]="Getting stream…";
        map["应用主窗口尚未初始化。"]="The main window is not ready.";
        map["退出"]="Exit";
        map["确定"]="OK";
        map["★ 已关注"]="★ Following";
        map["播放 "]="Play ";
        map["未开始 "]="Upcoming ";
        map["更多成员操作"]="More actions";
        map["已加入播放列表 · "]="Added to queue · ";
        map["缺少圈组接入地址。"]="No chat endpoint available.";
        map["圈组地址格式无效。"]="Invalid chat address.";
        map["圈组订阅响应无效。"]="Invalid channel subscription response.";
        map["日期，格式为年-月-日"]="Date in yyyy-MM-dd format";
        map["全部团体"]="Groups";
        map["下载"]="Download";
        map["关注"]="Follow";
        map["已关注"]="Following";
        map["本地关注"]="Follow locally";
        map["取消本地关注"]="Unfollow locally";
        map["口袋关注"]="Follow on Pocket48";
        map["取消口袋关注"]="Unfollow on Pocket48";
        map["未开始"]="Upcoming";
        map["录屏"]="Screen";
        map["公演"]="Shows";
        map["总选"]="Ranks";
        map["成员"]="Members";
        map["资源"]="Resources";
        map["单曲"]="Single";
        map["房间"]="Rooms";
        map["消息"]="Inbox";
        map["实时连接未建立，点击刷新重连"]="Offline. Refresh to reconnect.";
        map["没有当前频道的实时访问权限"]="You cannot access live chat in this channel.";
        map["缺少被回复消息 ID"]="Missing original message ID.";
        return map;
    }
}

public sealed class LocExtension : MarkupExtension
{
    public LocExtension(string text) => Text = text;
    public string Text { get; }
    public override object ProvideValue(IServiceProvider provider) => Ui.L(Text);
}
