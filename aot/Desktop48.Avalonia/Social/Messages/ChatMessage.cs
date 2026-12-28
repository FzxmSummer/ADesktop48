using System.Text.Json;

namespace Desktop48.Social;

/// <summary>Unifies Pocket48 room, preview and direct-message payloads without retaining the JSON documents.</summary>
internal sealed record ChatMessage(
    string Id, long Time, string Sender, string SenderId, string Avatar, string Body,
    string Quote, string Picture, string PlayUrl, string PlayLabel)
{
    // Keep the small presentation fields used by realized rows, never the raw IM envelope.
    public long Level { get; init; }
    internal ulong ServerMessageId { get; init; }
    public bool IsMember { get; init; }
    public bool Vip { get; init; }
    public bool HasFrame { get; init; }
    public VoiceNote? Voice { get; init; }
    internal GiftNotice? Gift { get; init; }
    internal FlipCard? Flip { get; init; }
    public long BubbleId { get; init; }
    public int ImageWidth { get; init; }
    public int ImageHeight { get; init; }
    public bool IsSticker { get; init; }
    public bool IsSmallPicture => ImageWidth > 0 && ImageHeight > 0 && Math.Min(ImageWidth, ImageHeight) < 240;
    public bool HasLevel => Level > 0;
    public string LevelLabel => "Lv." + Level;

    internal ChatMessage WithProfile(JsonElement user, long bubbleId = 0)
    {
        return this with
        {
            Level = Math.Clamp(user.Num("level"), 0, 9999), IsMember = user.Num("roleId") > 1,
            Vip = user.Str("vip") is "true" or "1",
            // Keep only the decoration flag. pfUrl is an overlay, never the sender's portrait.
            HasFrame = user.At("pfUrl") is { ValueKind: JsonValueKind.String } frame &&
                frame.GetString()?.Trim() is { Length: > 1 } and not "null" and not "false",
            BubbleId = Math.Max(0, bubbleId)
        };
    }

    public string TimeLabel => FormatTime(Time);
    public string Initial => Sender.Length > 0 ? System.Globalization.StringInfo.GetNextTextElement(Sender) : "·";
    public bool HasPicture => Picture.Length > 0;
    public bool HasPlayer => PlayUrl.Length > 0;
    public bool HasVideo => HasPlayer && Voice == null;
    internal bool MissingPhoto { get; init; }
    internal bool MissingVideo { get; init; }
    internal RoomBroadcast? Share { get; init; }
    public bool HasPlayableCover => HasVideo || Share != null;
    public bool HasAttachment => HasPicture || HasPlayableCover;
    public string CoverCaption => Share?.Action ?? VideoDuration;
    public bool IsPhoto => HasPicture && !HasPlayableCover;
    public string AttachmentLabel => Share?.Action ?? (HasVideo ? PlayLabel : Ui.L("查看大图"));
    public string VideoDuration { get; init; } = "";
    public bool HasQuote => Quote.Length > 0;
    public bool HasBody => Body.Length > 0;
    public string Preview => HasBody ? Body : Share != null ? Share.Action : HasPlayer ? PlayLabel.Replace(Appearance.English ? "Play " : "播放", "") : Ui.L("图片消息");

    internal static string FormatTime(long time, bool compact = false)
    {
        if (time is <= 0 or > 253402300799999) return "";
        var local = DateTimeOffset.FromUnixTimeMilliseconds(time < 10_000_000_000 ? time * 1000 : time).LocalDateTime;
        return local.ToString(compact ? local.Date == DateTime.Today ? "HH:mm" : "MM-dd" : "yyyy-MM-dd  HH:mm");
    }

    internal static JsonElement Object(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object) return value;
        if (value.ValueKind == JsonValueKind.String && value.GetString()?.TrimStart().StartsWith('{') == true)
        {
            try
            {
                using var doc = JsonDocument.Parse(value.GetString()!);
                return doc.RootElement.Clone();
            }
            catch (JsonException) { }
        }
        return default;
    }

    private static JsonElement Nested(JsonElement source, params string[] keys)
    {
        foreach (var key in keys)
        {
            var child = Object(source.At(key));
            if (child.ValueKind == JsonValueKind.Object) return child;
        }
        return source;
    }

    private static string First(params string[] values) => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? "";

    internal static string MediaUrl(string value, bool image = false)
    {
        var path = value.Trim();
        if (path.Length is 0 or > 8192 || path is "0" or "null" or "undefined" or "false" or "/" ||
            path.StartsWith('{') || path.Contains('\\') || path.Any(char.IsControl)) return "";
        if (path.StartsWith('[') && path.EndsWith(')') && path.IndexOf("](", StringComparison.Ordinal) is > 0 and var left)
            path = path[(left + 2)..^1];
        if (path.Length == 0 || path.StartsWith('[')) return "";
        string origin = image ? "https://source.48.cn/" : "https://mp4.48.cn/";
        if (!Uri.TryCreate(new Uri(origin), path, out var uri) || uri.Scheme is not ("https" or "http")
            || uri.UserInfo.Length > 0 || !uri.IsDefaultPort) return "";
        var host = uri.IdnHost;
        return host.EndsWith(".48.cn", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".snh48.com", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".yunxinsvr.com", StringComparison.OrdinalIgnoreCase)
            ? uri.AbsoluteUri : "";
    }

    private static string PictureUrl(JsonElement data, bool poster = false)
    {
        ReadOnlySpan<string> keys = poster
            ? ["coverUrl","cover","firstFrame","picUrl","previewImg","poster","thumbnailUrl","thumbUrl","snapshotUrl"]
            : ["emotionRemote","url","imageUrl","imgUrl","image","originalUrl","picUrl","path","thumbnailUrl","thumbUrl"];
        foreach (string key in keys)
        {
            if (data.At(key) is { ValueKind:JsonValueKind.String } field &&
                MediaUrl(field.Str(), true) is { Length: > 0 } url) return url;
        }
        return "";
    }

    private static string Attachment(JsonElement data, bool audio, bool reply, bool direct)
    {
        // Ordinary room audio uses url, while the reply envelope's voiceUrl holds
        // the actual answer. Never trade a valid second choice for a malformed first one.
        ReadOnlySpan<string> fields = audio
            ? reply ? ["voiceUrl", "url", "audioUrl", "playUrl"] : ["url", "audioUrl", "voiceUrl", "playUrl", "path"]
            : direct ? ["videoUrl", "url", "mp4Url", "playUrl", "videoPath", "path"]
                     : ["url", "videoUrl", "videoPath", "mp4Url", "playUrl", "path"];
        foreach (string field in fields)
        {
            if (data.At(field) is not { ValueKind: JsonValueKind.String } raw) continue;
            var value = raw.Str().Trim();
            if (value is "" or "0" or "null" or "undefined") continue;
            if (MediaUrl(value) is { Length: > 0 } url) return url;
        }
        return "";
    }

    internal static ChatMessage? Parse(JsonElement item, bool direct)
    {
        var raw = direct ? item.At("content") : item.At("bodys");
        var body = Object(raw);
        if (body.ValueKind != JsonValueKind.Object || !body.EnumerateObject().Any())
        {
            var fallback = item.At("msgContent");
            var content = Object(fallback);
            if (content.ValueKind == JsonValueKind.Object || raw.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                raw = fallback;
                body = content;
            }
        }
        var kind = First(item.Str("msgType", "messageType"), body.Str("messageType")).Trim().ToUpperInvariant();
        if (!direct) kind = kind switch
        {
            "1" => "IMAGE", "2" => "AUDIO", "3" => "VIDEO",
            "100" => body.Str("messageType").ToUpperInvariant(), _ => kind
        };
        if (kind == "DELETE" || !direct && kind is "TEAM_VOICE" or "VOICE_OPERATE") return null;
        var extra = direct ? default : Object(item.At("extInfo"));
        var user = direct ? item.At("user") : extra.At("user");
        if (user.ValueKind != JsonValueKind.Object) user = item.At("user");
        var club = item.At("club");
        string senderId = First(user.Str("userId", "id"), club.Str("clubId"), item.Str("senderUserId", "senderId", "userId"));
        string sender = First(user.Str("nickName", "nickname", "userName"), club.Str("clubName"), item.Str("starName", "senderName", "nickName"), "口袋48");
        string avatar = Portrait(user);
        if (avatar.Length == 0) avatar = Portrait(item);
        if (avatar.Length == 0) avatar = MediaUrl(club.Str("clubAvatar"), true);
        long time = direct ? item.Num("timestamp") : item.Num("msgTime");
        string text = body.Str("text");
        if (body.ValueKind == JsonValueKind.Undefined && raw.ValueKind == JsonValueKind.String) text = raw.Str();
        string quote = "", picture = "", play = "", label = "";
        GiftNotice? notice = null;
        RoomBroadcast? broadcast = null;
        JsonElement media = body;
        bool sticker=false;
        bool audio = kind.StartsWith("AUDIO") || kind == "FLIPCARD_AUDIO";
        bool video = kind is "VIDEO" or "FLIPCARD_VIDEO";
        switch (kind)
        {
            case "IMAGE":
            case "EXPRESSIMAGE":
                sticker=kind=="EXPRESSIMAGE" || body.Str("messageType").Equals("EXPRESSIMAGE",StringComparison.OrdinalIgnoreCase) ||
                    Object(body.At("expressImgInfo")).ValueKind==JsonValueKind.Object ||
                    Object(extra.At("expressImgInfo")).ValueKind==JsonValueKind.Object;
                media = Nested(body,"expressImgInfo","imageInfo","imgInfo","attachment","image");
                picture = PictureUrl(media);
                if (picture.Length == 0) picture = PictureUrl(body);
                if (picture.Length == 0) picture = PictureUrl(Object(body.At("text")));
                if (picture.Length == 0)
                {
                    var alternate = Object(item.At("msgContent"));
                    sticker|=Object(alternate.At("expressImgInfo")).ValueKind==JsonValueKind.Object;
                    media = Nested(alternate,"expressImgInfo","imageInfo","imgInfo","attachment","image");
                    picture = First(PictureUrl(media),PictureUrl(alternate));
                }
                if (picture.Length == 0 && raw.ValueKind == JsonValueKind.String &&
                    raw.Str().Trim() is var path && (path.StartsWith('/') || path.StartsWith("http",StringComparison.OrdinalIgnoreCase)))
                    picture = MediaUrl(path,true);
                if (picture.Length > 0 && (text == raw.Str() || Object(body.At("text")).ValueKind == JsonValueKind.Object)) text = "";
                if (picture.Length == 0) text = Ui.L("[图片不可用]");
                break;
            case "REPLY":
            case "GIFTREPLY":
            case "AUDIO_REPLY":
            case "AUDIO_GIFT_REPLY":
                media = Nested(body, "replyInfo", "giftReplyInfo");
                quote = string.Join(" · ", new[] { media.Str("replyName"), media.Str("replyText") }.Where(x => x.Length > 0));
                text = First(media.Str("text"), text);
                break;
            case "FLIPCARD":
            case "FLIPCARD_AUDIO":
            case "FLIPCARD_VIDEO":
                var flip = Nested(body, "flipCardAudioInfo", "flipCardVideoInfo", "filpCardAudioInfo",
                    "filpCardVideoInfo", "flipCardInfo", "filpCardInfo");
                quote = flip.Str("question");
                text = flip.Str("answer");
                media = Object(flip.At("answer"));
                if (media.ValueKind == JsonValueKind.Object) text = "";
                break;
            case "FLIPCARD_ANSWER":
                audio = body.Num("answerType") == 2;
                video = body.Num("answerType") == 3;
                quote = Ui.L("翻牌回答");
                break;
            case "FLIPCARD_QUESTION":
                quote = Ui.L("翻牌提问");
                break;
            case "LIVEPUSH":
            case "OPEN_LIVE":
            case "SHARE_LIVE":
            case "SHARE_PLAYBACK":
            case "PLAYBACK_SHARE":
            case "SHARE_WEB":
                var share = Nested(body, "shareInfo", "livePushInfo");
                if (kind != "SHARE_WEB") broadcast = RoomBroadcast.Parse(kind, share, body, item);
                quote = kind == "SHARE_WEB" ? Ui.L("分享") : broadcast?.Replay == true
                    ? (Appearance.English ? "Shared replay" : "回放分享") : Ui.L("直播分享");
                text = First(share.Str("shareTitle", "liveTitle", "title", "shareDesc"),
                    body.Str("shareTitle", "liveTitle", "title", "shareDesc"), text);
                picture = First(RoomBroadcast.Cover(share), RoomBroadcast.Cover(body));
                break;
            case "PRESENT_NORMAL":
            case "PRESENT_TEXT":
            case "GIFT_NORMAL":
            case "GIFT_TEXT":
            case "RED_PACKET_2024":
                var gift = Nested(body, "giftInfo", "presentInfo", "present", "gift");
                string giftName = First(gift.Str("giftName", "presentName", "name"), body.Str("giftName"), Ui.L("礼物"));
                string quantity = First(gift.Str("giftNum", "presentNum", "num", "count"), body.Str("giftNum", "num"), "1");
                text = giftName + " × " + quantity;
                if (kind != "RED_PACKET_2024")
                    notice = GiftNotice.From(kind, senderId, giftName, quantity, gift, body, item, item.Str("msgIdServer"));
                break;
            case "VOTE": text = Ui.L("[投票]"); break;
            case "DISABLE_SPEAK": text = Ui.L("[禁言通知]"); break;
            case "CLOSE_ROOM_CHAT": text = Ui.L("[房间聊天已关闭]"); break;
        }
        var envelope = media;
        JsonElement textMedia = default;
        if (broadcast == null && (direct || audio || video) && picture.Length == 0)
        {
            // Prefer the native room fields over quoted JSON, and preserve typed Q&A
            // attachments even when signed CDN paths have no filename extension.
            textMedia = Object(envelope.At("text"));
            if (direct)
                media = textMedia.ValueKind == JsonValueKind.Object ? textMedia
                    : audio ? Nested(envelope, "audioInfo", "voiceInfo")
                    : video ? Nested(envelope, "videoInfo","attachment")
                    : Nested(envelope, "audioInfo", "voiceInfo", "videoInfo");
            if (!audio && !video)
            {
                string file = MediaUrl(media.Str("url", "voiceUrl", "audioUrl", "videoUrl"));
                var ext = file.Length == 0 ? "" : Path.GetExtension(new Uri(file).AbsolutePath).ToLowerInvariant();
                audio = ext is ".aac" or ".m4a" or ".mp3" or ".wav" or ".ogg" or ".opus" or ".amr" or ".flac"
                    || media.Str("voiceUrl", "audioUrl").Length > 0;
                video = !audio && (ext is ".mp4" or ".mov" or ".m4v" or ".webm" ||
                    media.Str("videoUrl", "videoPath", "mp4Url").Length > 0 || body.At("videoInfo").ValueKind == JsonValueKind.Object);
            }
        }
        if (audio || video)
        {
            bool reply = kind is "AUDIO_REPLY" or "AUDIO_GIFT_REPLY";
            play = Attachment(media, audio, reply, direct);
            if (play.Length == 0)
            {
                var alternate = audio ? Nested(envelope, "audioInfo", "voiceInfo") : Nested(envelope, "videoInfo","attachment","video");
                if (Attachment(alternate, audio, reply, direct) is { Length: > 0 } alternative)
                {
                    play = alternative;
                    media = alternate;
                }
                else if (!direct && Attachment(textMedia, audio, reply, direct) is { Length: > 0 } fromText)
                {
                    play = fromText;
                    media = textMedia;
                }
                else play = First(Attachment(envelope, audio, reply, direct), Attachment(body, audio, reply, direct));
            }
            if (textMedia.ValueKind == JsonValueKind.Object) text = "";
            if (video)
            {
                if (play.Length == 0)
                {
                    var alternate = Object(item.At("msgContent"));
                    media = Nested(alternate,"videoInfo","attachment","video");
                    play = First(Attachment(media,false,false,direct),Attachment(alternate,false,false,direct));
                }
                if (play.Length == 0 && raw.ValueKind == JsonValueKind.String &&
                    raw.Str().Trim() is var path && (path.StartsWith('/') || path.StartsWith("http",StringComparison.OrdinalIgnoreCase)))
                {
                    play = MediaUrl(path);
                    if (play.Length > 0) text = "";
                }
                picture = PictureUrl(media,true);
                if (picture.Length == 0) picture = PictureUrl(body,true);
                if (picture == play || play.Length == 0) picture = "";
            }
            label = audio ? Ui.L("播放语音") : Ui.L("播放视频");
            if (play.Length == 0) text = audio ? Ui.L("[语音不可用]") : Ui.L("[视频不可用]");
        }
        text = text.Replace("\uFFFC", "").Trim();
        if (text.Length == 0 && play.Length == 0 && picture.Length == 0 && broadcast == null) text = Ui.L("[消息内容不可预览]");
        string id = item.Str("msgIdClient");
        if (id is "" or "0") id = item.Str("msgIdServer", "messageId");
        if (id is "" or "0") id = $"{time}:{senderId}:{text}:{picture}:{broadcast?.Id ?? play}";
        int Side(string key,string alias,string shortKey)
        {
            if (picture.Length == 0 && !video) return 0;
            var value = media.Str(key,alias,shortKey);
            if (!int.TryParse(value,out var size) || size<=0) int.TryParse(body.Str(key,alias,shortKey),out size);
            return Math.Max(0,size);
        }
        var seconds = video ? VoiceNote.DurationOf(media,body)/1000 : 0;
        return new ChatMessage(id, time, sender, senderId, avatar, text, quote, picture, play, label)
        {
            ServerMessageId = ulong.TryParse(item.Str("msgIdServer"),out var serverId) ? serverId : 0,
            Gift = notice, Share = broadcast, IsSticker=sticker,
            MissingPhoto = kind is "IMAGE" or "EXPRESSIMAGE" && picture.Length == 0,
            MissingVideo = video && play.Length == 0,
            Flip = direct ? FlipCard.Parse(kind, item, body) : null,
            Voice = audio && play.Length > 0 ? new VoiceNote(play, VoiceNote.DurationOf(media, body)) : null,
            ImageWidth = Side("width","imgWidth","w"), ImageHeight = Side("height","imgHeight","h"),
            VideoDuration = seconds > 0 ? $"{seconds/60}:{seconds%60:00}" : ""
        }.WithProfile(user, extra.Num("bubbleId"));
    }

    private static string Portrait(JsonElement user)
    {
        if (user.ValueKind != JsonValueKind.Object) return "";
        foreach (string key in PortraitFields)
        {
            if (!user.TryGetProperty(key, out var value) || value.ValueKind != JsonValueKind.String) continue;
            string path = value.GetString()!.Trim();
            if (path is "" or "0" or "/" or "null" or "false") continue;
            if (MediaUrl(path, true) is { Length: > 0 } url) return url;
        }
        return "";
    }

    private static readonly string[] PortraitFields = ["avatar", "userAvatar", "avatarUrl", "headImg"];
}
