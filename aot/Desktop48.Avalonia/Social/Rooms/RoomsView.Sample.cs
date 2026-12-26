using Avalonia;
using Avalonia.Media;
using Desktop48.Members;

namespace Desktop48.Social;

public partial class RoomsView
{
    private const string SamplePicture = "fixture:evening";

    // Isolated interactive examples for --check-ui. No account mutation, HTTP or file requests.
    private void LoadSample()
    {
        if (!Sample) return;
        var names = new[] { "林晚晴", "许知夏", "唐小满", "顾南乔", "陆心悦", "陈语桐", "江初宁", "苏澄", "周星雨", "孟晴" };
        var previews = new[] { "今晚七点，直播间见～[呲牙]", "今天的排练结束啦！[比心]", "分享一下今天的天空", "大家记得带伞呀", "语音消息",
            "周末剧场见！", "照片收到啦，谢谢大家", "一起去看日落吧", "演出顺利～", "今天也辛苦了" };
        var teams = new[] { "SII", "NII", "HII", "X", "G", "NIII", "Z", "B", "E", "J" };
        var colors = new[] { "479CD7", "C979B6", "ED8B53", "80BA42", "62BBC6", "E76E7C", "D6A331", "8064CA", "58ACAB", "4D9BDA" };
        long now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        for (int i = 0; i < names.Length; i++)
        {
            string id = (1001 + i).ToString();
            if (!direct) directoryById[id] = new Member
            {
                UserId = id, Name = names[i], Team = "Team " + teams[i],
                Group = i < 4 ? "SNH48" : i < 7 ? "GNZ48" : "BEJ48", TeamColor = colors[i]
            };
            peers.Add(new Peer(id, id, names[i], "", previews[i], now - i * i * 210000L, i switch
            {
                1 => 3, 3 => 12, 6 => 1, _ => 0
            }, teams[i]) { IsRoom = !direct });
        }
        if (!direct && !sampleReady) pins = new(initial: ["1001", "1002"]);
        binding = true;
        if (!direct && !sampleReady) Scope.SelectedIndex = (int)MessageScope.All;
        binding = false;
        sampleReady = true;
        resume ??= peers[0];
        RestoreSelection();
    }

    private bool sampleReady;
    private void SampleMessages(Peer peer, bool restored = false)
    {
        if (!Sample) return;
        long now = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        void Add(int minutes, string sender, string id, string body, long level, string quote = "", string picture = "",
            bool vip = false, bool decorated = false, bool voice = false, FlipCard? flip = null)
        {
            var note = voice ? new VoiceNote("fixture:voice", 18_000) : null;
            var row = new ChatMessage("sample-" + messages.Count, now - minutes * 60_000L,
                sender, id, decorated ? SamplePicture : "", body, quote, picture, note?.Url ?? "", voice ? Ui.L("播放语音") : "")
            {
                Level = level, Vip = vip, IsMember = id == peer.Id, BubbleId = vip ? 1 : 0, HasFrame = decorated, Voice = note, Flip = flip,
                ImageWidth = picture == SamplePicture ? 220 : 0, ImageHeight = picture == SamplePicture ? 104 : 0
            };
            messageIds.Add(row.Id);
            InsertMessage(row);
        }
        if (direct)
        {
            Add(42, "小羽", "9000", "排练结束了吗？", 6, Ui.L("翻牌提问"), flip: new("121", false, FlipStatus.Expired));
            Add(36, "小羽", "9000", "明天的行程确定了吗？", 6, Ui.L("翻牌提问"), flip: new("122", false, FlipStatus.Withdrawn));
            Add(18, "小羽", "9000", "这次公演最喜欢哪一首歌呀？", 6, Ui.L("翻牌提问"), flip: new("123", false));
            Add(15, peer.Name, peer.Id, "最喜欢最后一首！大家一起唱的时候特别开心[龇牙][爱心]", 0, Ui.L("翻牌回答"), flip: new("123", true));
            Add(3, "小羽", "9000", "", 6, voice: true);
            RoomLine.SyncQuestionStatuses(messages);
        }
        else
        {
            if (room == null)
            {
                room = new RoomChannel(peer.Id, "1", Ui.L("主房间"));
                SetChannels([room, new(peer.Id, "2", "星空の下で · 晚安交流放送局"),
                    new(peer.Id, "3", "劇場のある毎日 · 每周练习日记、演出花絮与成员特别问答收集频道"),
                    new(peer.Id, "4", Appearance.English ? "Show announcements" : "公演公告")]);
            }
            if (restored) { SampleComposer(); return; }
            Add(4, peer.Name, peer.Id, "", 0, picture: SamplePicture);
            if (Scope.SelectedIndex == (int)MessageScope.All)
                Add(3, "柠檬汽水", "7101", "像打翻了调色盘[比心] 今晚还有直播吗？[可爱]", 15, vip: true);
            if (FollowingLive)
                Add(2, "小羽", "9000", "", 6, decorated: true, voice: true);
            Add(0, peer.Name, peer.Id, peer.Preview, 0, "柠檬汽水 · 今晚还有直播吗？[可爱]");
        }
        SampleComposer();
        if (Details.IsVisible) RefreshGallery();
        QueueScroll();
    }

    private void SampleComposer()
    {
        ConnectionDot.Fill = Brushes.MediumSeaGreen;
        LiveStatus.Text = direct ? Ui.L("私信记录") : FollowingLive ? Ui.L("实时消息已连接") : Ui.L("历史消息");
        SetComposerState(true, true, true);
    }

    private static DrawingImage? scene;
    private static DrawingImage SampleScene()
    {
        if (scene != null) return scene;
        var sky = new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft, EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
            GradientStops = [new(Color.Parse("#6860B4"), 0), new(Color.Parse("#E49BAD"), .39),
                new(Color.Parse("#FFD5A5"), .62), new(Color.Parse("#BB83B1"), 1)]
        };
        var layers = new DrawingGroup();
        void Layer(IBrush color, Geometry shape) =>
            layers.Children.Add(new GeometryDrawing { Brush = color, Geometry = shape });
        Layer(sky, new RectangleGeometry(new Rect(0, 0, 220, 104)));
        Layer(Brush.Parse("#FFF5C7"), new EllipseGeometry(new Rect(141, 40, 24, 24)));
        Layer(Brush.Parse("#A474A2"), Geometry.Parse("M0,73 L40,45 75,64 95,54 125,71 152,61 185,70 220,49 220,80 0,80 Z"));
        Layer(Brush.Parse("#634E87"), Geometry.Parse("M0,57 L42,71 68,64 103,77 142,68 168,73 220,62 220,86 0,86 Z"));
        Layer(Brush.Parse("#E6A5AD"), new RectangleGeometry(new Rect(0, 76, 220, 28)));
        Layer(Brush.Parse("#FFE0A9"), Geometry.Parse("M149,77 L157,77 168,80 142,80 Z M143,83 L162,83 171,85 136,85 Z M131,89 L176,89 151,92 Z"));
        Layer(Brush.Parse("#403A67"), Geometry.Parse("M0,68 L33,83 69,85 95,94 138,100 180,91 220,82 220,104 0,104 Z"));
        return scene = new DrawingImage { Drawing = layers };
    }
}

