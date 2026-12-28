using Avalonia.Controls;
using static Desktop48.Members.DirectoryUi;
using Glyph = FluentIcons.Common.Icon;

namespace Desktop48;

public sealed partial class SettingsView
{
    private CheckBox Option(string name, string caption, bool initial, Action<bool> set, Action? apply = null)
    {
        var box = new CheckBox { Name = name, Content = caption, IsChecked = initial };
        box.Click += (_, _) =>
        {
            var next = box.IsChecked == true;
            set(next);
            if (!AppState.Save())
            {
                set(!next);
                box.IsChecked = !next;
                info.Text = Ui.L("无法写入设置，请检查数据目录权限。");
                return;
            }
            apply?.Invoke();
        };
        return box;
    }

    private Border AlertOptions()
    {
        var p = AppState.Settings;
        var video = Option("AlertVideo",Ui.L("直播"),p.AlertVideo,v=>p.AlertVideo=v,FollowAlerts.Reconfigure);
        var radio = Option("AlertRadio",Text("电台","Radio"),p.AlertRadio,v=>p.AlertRadio=v,FollowAlerts.Reconfigure);
        var mic = Option("AlertMic",Text("上麦","Room audio"),p.AlertMic,v=>p.AlertMic=v,FollowAlerts.Reconfigure);
        var types = Section(Glyph.Live,Text("提醒类型","Activity"),
            Label(Text("上麦需登录，按关注列表分批检查，可能延迟。","Room audio requires sign-in. Checks are staggered."),13,Muted),video,radio,mic);
        types.IsEnabled = p.FollowAlerts;
        var enabled = Option("FollowAlerts",Text("开启","Enable"),p.FollowAlerts,v=>p.FollowAlerts=v,()=>
        {
            types.IsEnabled = p.FollowAlerts;
            FollowAlerts.Reconfigure();
        });
        var sound = Option("AlertSound",Text("提示音","Sound"),p.AlertSound,v=>p.AlertSound=v);
        var test = ActionButton(Text("测试提醒","Preview"), FollowAlerts.Preview);
        test.Name = "PreviewAlert";
        return Group(Section(Glyph.Alert,Text("桌面提醒","Desktop alerts"),
            Label(Text("本地和口袋关注的成员有新动态时，在右下角短暂显示。收起到托盘后仍会提醒。",
                "Show a brief corner notification for local and Pocket follows, even in the tray."),13,Muted),enabled),
            types,Section(Glyph.Speaker2,Text("提醒声音","Notification sound"),
                Label(Text("关闭后只显示气泡。测试提醒会使用当前声音设置。","Mute the sound without hiding alerts. Preview uses this setting."),13,Muted),sound,test));
    }

    private Grid StageSourceOptions()
    {
        var p=AppState.Settings;
        var source=new ComboBox { Name="StageSource",Width=205,
            ItemsSource=new[]{Text("口袋 48","Pocket 48"),Text("优先 B 站","Prefer Bilibili")},
            SelectedIndex=p.PreferBiliStage ? 1 : 0 };
        source.SelectionChanged+=(_,_) =>
        {
            if (source.SelectedIndex<0 || p.PreferBiliStage==(source.SelectedIndex==1)) return;
            p.PreferBiliStage=source.SelectedIndex==1;
            if (AppState.Save()) return;
            p.PreferBiliStage=!p.PreferBiliStage;
            source.SelectedIndex=p.PreferBiliStage ? 1 : 0;
            info.Text=Ui.L("无法写入设置，请检查数据目录权限。");
        };
        return Section(Glyph.Video,Text("公演直播源","Stage live source"),
            Label(Text("播放与录制优先使用所选直播源。B 站未匹配同场或取流失败时使用口袋 48，回放不受影响。",
                "Live playback and recording fall back to Pocket 48 if no Bilibili stream matches. Replays stay on Pocket 48."),13,Muted),source);
    }

    private Grid ArchiveOptions() => Section(Glyph.ChatSettings, Text("随视频保存弹幕","Save comments with videos"),
        Label(Text("保存回放自带的弹幕和录制时播放器收到的文字，不含昵称。直播请保持播放器和弹幕开启。",
            "Saves replay and player chat without names. Keep live playback and comments on while recording."),13,Muted),
        Option("ArchiveComments", Text("保存弹幕","Save comments"), AppState.Settings.ArchiveComments,
            v => AppState.Settings.ArchiveComments = v));
}
