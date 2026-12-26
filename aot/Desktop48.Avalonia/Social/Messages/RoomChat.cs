using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Threading;
using Desktop48.Members;
using static Desktop48.Social.NimWire;
using static Desktop48.Social.NimSession;

namespace Desktop48.Social;

/// <summary>A subscription belongs to one authorized, visible channel and one login only.</summary>
internal sealed class RoomChat(RoomChannel channel, string memberId, CancellationToken lifetime, bool official = false)
{
    private static readonly HttpClient Lbs = Pocket.NewClient(15, 1);
    private readonly string login = StartupProbe.Active ? "" : Account.Token;
    private NimSession? connection;
    private string account = "";
    private long cooldown;
    private bool sending;
    private JsonElement profileCache;
    private long profileUntil;
    private readonly Queue<(NimSession Source, ChatMessage? Message)> inbound = [];
    private bool scheduled;
    internal bool Connected => connection is { Completion.IsCompleted: false };
    internal bool CanSend { get; private set; }
    internal bool CanGift { get; private set; }
    internal event Action<string>? State;
    internal event Action<ChatMessage>? Pushed;
    internal event Action? MicChanged;
    internal bool HasView => State != null || Pushed != null;

    // Called on the UI thread after cancellation. A delayed network completion
    // or posted Drain must not retain the view, its media or account profile.
    internal void DetachView()
    {
        State = null;
        Pushed = null;
        MicChanged = null;
        profileCache = default;
        lock (inbound) inbound.Clear();
    }

    internal async Task ListenAsync()
    {
        if (StartupProbe.Active || login.Length == 0 || !ValidId(channel.Id) || !ValidId(channel.ServerId)) return;
        int attempt = 0;
        while (!lifetime.IsCancellationRequested && Account.Token == login)
        {
            State?.Invoke(attempt == 0 ? Ui.L("正在连接实时消息…") : Ui.L("正在恢复实时消息…"));
            using var nim = new NimSession();
            using var chat = new NimSession();
            void Received(NimPacket packet) => Receive(chat, packet);
            try
            {
                await PermissionsAsync();
                var credentials = await CredentialsAsync(lifetime);
                account = credentials.Account;
                var address = await ResolveAsync(account);
                var device = AppState.Settings.Device;
                await nim.ConnectAsync(address, 2, 2, Encode(
                    (3, 1), (4, "14"), (6, SdkVersion), (8, 1), (9, 1), (13, device), (14, "WIFI"), (16, 4),
                    (18, AppKey), (19, account), (25, PackageName), (27, "23013RK75C"), (28, "Xiaomi"),
                    (40, SdkHuman), (41, 1), (42, SdkAgent), (1000, credentials.Token)), lifetime);
                byte[] addresses = await nim.RequestAsync(24, 1, Encode((1, 0)), lifetime);
                await chat.ConnectAsync(ChooseAddress(addresses, attempt), 24, 2, Encode(
                    (1, AppKey), (2, account), (3, 0), (4, credentials.Token), (6, 1), (8, device),
                    (9, SdkVersion), (10, 1), (11, SdkAgent), (14, SdkHuman), (30, "14"),
                    (32, PackageName), (33, "WIFI"), (35, 4), (37, "23013RK75C"), (38, "Xiaomi")), lifetime);
                chat.Received += Received;
                await SubscribeWithRetryAsync(chat);
                lifetime.ThrowIfCancellationRequested();
                if (Account.Token != login) return;
                connection = chat;
                attempt = 0;
                State?.Invoke(CanSend ? Ui.L("实时消息已连接") : Ui.L("仅可查看消息"));
                await Task.WhenAny(nim.Completion, chat.Completion);
            }
            catch (Exception ex) when (ex is NimException { Status: 302 or 403 or 417 or 422 }
                or PocketException { Status: 401003 or 401004 or 401005 or 403 or 429 }
                or InvalidOperationException or InvalidDataException)
            {
                if (!lifetime.IsCancellationRequested)
                    State?.Invoke(ex switch
                    {
                        PocketException { Status: 401003 or 401004 or 401005 } or NimException { Status: 302 } => Ui.L("登录已过期，请重新登录口袋48。"),
                        NimException { Status: 403 or 422 } or PocketException { Status: 403 } => Ui.L("没有当前频道的实时访问权限"),
                        _ => Ui.L("实时连接未建立，点击刷新重连")
                    });
                return;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { /* Retry network failures only. */ }
            finally
            {
                connection = null;
                chat.Received -= Received;
                chat.Dispose();
                nim.Dispose();
            }
            if (lifetime.IsCancellationRequested || login != Account.Token) return;
            State?.Invoke(Ui.L("连接中断，正在使用定时刷新"));
            var delay = TimeSpan.FromSeconds(Math.Min(30, 1 << Math.Min(++attempt, 5)));
            try { await Task.Delay(delay, lifetime); }
            catch (OperationCanceledException) { return; }
        }
    }

    private static bool ValidId(string value) => value.Length is > 0 and <= 32 && value.All(char.IsAsciiDigit);

    private async Task PermissionsAsync()
    {
        var info = await Pocket.PostAsync("/im/api/v1/im/team/room/info",
            new JsonObject { ["channelId"] = channel.Id }, lifetime, login);
        lifetime.ThrowIfCancellationRequested();
        if (login != Account.Token) throw new OperationCanceledException();
        (CanSend, CanGift, cooldown) = ParsePermissions(info, official);
    }

    internal static (bool Send, bool Gift, long Cooldown) ParsePermissions(JsonElement info, bool official = false)
    {
        // Official channels may have no message board even when chat is enabled.
        // Only member rooms use these fields to detect a closed room's fallback channel.
        var meta = info.At("channelInfo");
        if (!official && (meta.Str("hasMsgBoard") is "0" or "false" || meta.Str("functionType") == "USER_LIVE"))
            return (false, false, 1500);
        var rights = info.At("userFunction");
        var send = rights.At("sendText");
        // Some channel responses omit the text switch. Only a recognized room-info
        // response can use the upstream default. An explicit denial always wins.
        bool allow = send.ValueKind == JsonValueKind.Undefined
            ? rights.ValueKind == JsonValueKind.Object && rights.At("cdTime").ValueKind is JsonValueKind.Number or JsonValueKind.String
            : send.Str() is "true" or "1";
        return (allow,
            !official && rights.At("sendGift").ValueKind == JsonValueKind.True,
            Math.Max(1500, Math.Clamp(rights.Num("cdTime"), 0, MaxCooldownSeconds) * 1000));
    }

    // room/info.followFlag may be false even on a followed server.
    internal static bool PreferVisitor(bool listReady, bool followed, bool local) =>
        !followed && (listReady || local);

    private async Task<string> ResolveAsync(string id)
    {
        var url = $"https://lbs.netease.im/lbs/conf.jsp?k={AppKey}&id={Uri.EscapeDataString(id)}&v={SdkVersion}&tp=1&dt=0";
        var data = JsonElement.Parse(await Lbs.GetByteArrayAsync(url, lifetime));
        var links = data.At("common").At("link");
        if (links.ValueKind != JsonValueKind.Array) links = data.At("link");
        return links.Items().FirstOrDefault().Str();
    }

    internal static string ChooseAddress(byte[] bytes, int attempt)
    {
        int at = 0, count = ReadVarint(bytes, ref at);
        if (count is <= 0 or > 100) throw new InvalidDataException(Ui.L("缺少圈组接入地址。"));
        int chosen = attempt % count;
        for (var i = 0; i < count; i++)
        {
            int size = ReadVarint(bytes, ref at);
            if (size > bytes.Length - at || size > 512) throw new InvalidDataException(Ui.L("圈组地址格式无效。"));
            if (i == chosen) return Encoding.UTF8.GetString(bytes, at, size).Trim();
            at += size;
        }
        throw new InvalidDataException(Ui.L("圈组地址格式无效。"));
    }

    private async Task SubscribeWithRetryAsync(NimSession session)
    {
        // An account's local favorites do not grant server membership. Let the service
        // confirm the subscription type, with the same authenticated user throughout.
        bool visitor = PreferVisitor(MemberFlags.PocketReady, MemberFlags.IsPocketFollowed(memberId),
            MemberFlags.IsLocalFollowed(memberId));
        try { await SubscribeAsync(session, visitor); }
        catch (NimException ex) when (ex.Status is 403 or 404 && !lifetime.IsCancellationRequested && login == Account.Token)
        {
            await SubscribeAsync(session, !visitor);
        }
    }

    private async Task SubscribeAsync(NimSession session, bool asVisitor)
    {
        if (asVisitor)
        {
            var response = await session.RequestAsync(25, 10, Encode((1, $"[{channel.ServerId}]")), lifetime, 4000);
            if (response.Length > 0)
            {
                int off = 0;
                int size = response[0] == '[' ? response.Length : ReadVarint(response, ref off);
                if (size < 0 || size > response.Length - off) throw new InvalidDataException(Ui.L("圈组订阅响应无效。"));
                var failures = JsonElement.Parse(response.AsSpan(off, size));
                if (failures.Items().Any(x => x.Str() == channel.ServerId)) throw new NimException(403);
            }
        }
        byte[] request = [.. Encode((1, asVisitor ? 6 : 1), (2, 1)), 1, .. Encode((1, channel.ServerId), (2, channel.Id))];
        byte service = asVisitor ? (byte)25 : (byte)24;
        byte command = asVisitor ? (byte)9 : (byte)15;
        Task<byte[]> Subscribe() => session.RequestAsync(service, command, request, lifetime, 4000);
        byte[] result;
        try { result = await Subscribe(); }
        catch (TimeoutException) when (!lifetime.IsCancellationRequested) { result = await Subscribe(); }
        int offset = 0;
        for (int section = asVisitor ? 1 : 0; section < 2 && offset < result.Length; section++)
        {
            int count = ReadVarint(result, ref offset);
            if (count > 1000) throw new InvalidDataException();
            for (int row = 0; row < count; row++)
            {
                var entry = Decode(result, ref offset);
                if (section == 1 && entry.Text(2) == channel.Id) throw new NimException(403);
            }
        }
    }

    private void Receive(NimSession source, NimPacket packet)
    {
        if (packet.Service != 24 || packet.Command != 11 || packet.Status != 200 ||
            lifetime.IsCancellationRequested || !HasView || packet.Body.Length is 0 or > 262144) return;
        Dictionary<int, byte[]> values;
        try { values = Decode(packet.Body); }
        catch (InvalidDataException) { return; }
        if (values.Text(1) != channel.ServerId || values.Text(2) != channel.Id) return;
        // Only use notifications to invalidate state. Signed URLs come from the room API.
        bool mic = RoomMic.IsSignal(values.Text(11)) || RoomMic.IsSignal(values.Text(12));
        var row = mic ? null : ParsePush(values);
        if (!mic && row == null) return;
        // Bound queued work even when a busy room outpaces the UI or the window is minimized.
        lock (inbound)
        {
            if (lifetime.IsCancellationRequested) return;
            if (inbound.Count == 128) inbound.Dequeue();
            inbound.Enqueue((source, row));
            if (scheduled) return;
            scheduled = true;
        }
        Dispatcher.UIThread.Post(Drain, DispatcherPriority.Background);
    }

    private void Drain()
    {
        for (int i = 0; i < 20; i++)
        {
            (NimSession Source, ChatMessage? Message) next;
            lock (inbound)
            {
                if (lifetime.IsCancellationRequested) inbound.Clear();
                if (!inbound.TryDequeue(out next)) { scheduled = false; return; }
            }
            if (connection != next.Source || login != Account.Token) continue;
            if (next.Message == null) MicChanged?.Invoke();
            else Pushed?.Invoke(next.Message);
        }
        Dispatcher.UIThread.Post(Drain, DispatcherPriority.Background);
    }

    internal static ChatMessage? ParsePush(Dictionary<int, byte[]> fields)
    {
        string type = fields.Text(9);
        long.TryParse(fields.Text(7), out long time);
        if (time > 0 && time < 1_000_000_000_000) time *= 1000;
        var json = new JsonObject
        {
            ["msgIdClient"] = fields.Text(13), ["msgIdServer"] = fields.Text(14),
            ["msgType"] = type switch { "1" => "IMAGE", "2" => "AUDIO", "3" => "VIDEO", "100" => "", _ => "TEXT" },
            ["msgTime"] = time,
            ["bodys"] = type is "0" or "" ? fields.Text(10) : fields.Text(11),
            ["extInfo"] = fields.Text(12), ["senderId"] = fields.Text(3), ["starName"] = fields.Text(6)
        };
        var row = ChatMessage.Parse(JsonElement.Parse(json.ToJsonString()), false);
        return row?.Gift is { } gift ? row with { Gift = gift with { Pushed = true } } : row;
    }

    // No automatic send retries. The server can acknowledge a request after the client times out.
    private const long MaxCooldownSeconds = 86_400;
    private static readonly Dictionary<string, long> LastSent = [];
    private static long nextSweep;

    internal static void ExpireCooldowns(Dictionary<string, long> sent, long now)
    {
        // Permissions can change between sends. Preserve the full maximum
        // cooldown across reconnects, then release obsolete account/channel IDs.
        foreach (var pair in sent)
            if (now - pair.Value >= MaxCooldownSeconds * 1000) sent.Remove(pair.Key);
    }

    internal async Task<ChatMessage> SendAsync(string input, ChatMessage? reply, Action<string> submitting)
    {
        string text = new(input.Where(c => !char.IsControl(c) || c is '\r' or '\n' or '\t').ToArray());
        text = text.Trim();
        if (text.Length is 0 or > 500) throw new InvalidOperationException(Ui.L("请输入 1 至 500 个字。"));
        if (sending || connection is not { } chat || !Connected || !CanSend)
            throw new InvalidOperationException(Ui.L("当前频道暂时无法发送消息。"));
        sending = true;
        try
        {
            await PermissionsAsync();
            if (!CanSend || connection != chat) throw new InvalidOperationException(Ui.L("当前频道暂时无法发言。"));
            string key = Account.UserId + "/" + channel.Id;
            long now = Environment.TickCount64;
            if (now >= nextSweep)
            {
                ExpireCooldowns(LastSent, now);
                nextSweep = now + 3_600_000;
            }
            if (LastSent.TryGetValue(key, out var last) && last + cooldown - now is > 0 and var remaining)
                throw new InvalidOperationException(Appearance.English ? $"Wait {(remaining + 999) / 1000}s before sending again." : $"请等待 {(remaining + 999) / 1000} 秒后再发送。");
            if (profileCache.ValueKind != JsonValueKind.Object || Environment.TickCount64 >= profileUntil)
            {
                // A timeout fetching optional profile decorations must not suppress a permitted send.
                // Never use a fallback for authorization, a rejected request or a changed account.
                using var budget = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
                budget.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    profileCache = Account.UserRecord(await Account.ProfileAsync(login, budget.Token));
                    profileUntil = Environment.TickCount64 + 60000;
                }
                catch (Exception ex) when (!lifetime.IsCancellationRequested && Account.Token == login &&
                    ValidId(Account.UserId) && Account.UserId != "0" &&
                    ex is OperationCanceledException or HttpRequestException { StatusCode: null })
                {
                    if (profileCache.ValueKind != JsonValueKind.Object)
                        profileCache = JsonElement.Parse(new JsonObject { ["userId"] = Account.UserId }.ToJsonString());
                    profileUntil = Environment.TickCount64 + 15000;
                }
            }
            var user = profileCache;
            lifetime.ThrowIfCancellationRequested();
            if (Account.Token != login || user.Str("userId", "id") != Account.UserId || Account.UserId is "" or "0" || chat != connection)
                throw new InvalidOperationException(Ui.L("登录状态已变更，请重新打开房间。"));
            string id = Guid.NewGuid().ToString("N");
            var payload = BuildMessage(channel, account, user, Account.Name, text, reply, id);
            submitting(id);
            LastSent[key] = Environment.TickCount64;
            var ack = await chat.RequestAsync(24, 10, payload, lifetime);
            lifetime.ThrowIfCancellationRequested();
            if (login != Account.Token || connection != chat) throw new OperationCanceledException();
            return Acknowledged(ack, id, user, Account.Name, text, reply);
        }
        finally { sending = false; }
    }

    internal static byte[] BuildMessage(RoomChannel channel, string account, JsonElement user, string name, string text, ChatMessage? reply, string id)
    {
        if (reply != null && string.IsNullOrWhiteSpace(reply.Id)) throw new InvalidOperationException(Ui.L("缺少被回复消息 ID"));
        var profile = new JsonObject
        {
            ["userId"] = Account.ApiId(user.Str("userId", "id")), ["nickName"] = name,
            ["avatar"] = user.Str("avatar", "userAvatar"), ["level"] = user.Num("level"),
            ["roleId"] = user.Num("roleId"), ["vip"] = user.At("vip").ValueKind == JsonValueKind.True,
            ["teamLogo"] = user.Str("teamLogo"), ["pfUrl"] = user.Str("pfUrl"),
            ["badge"] = new JsonArray(user.At("badge").Items().Select(x => (JsonNode?)x.Str()).ToArray())
        };
        var ext = new JsonObject { ["module"] = "QCHAT", ["channelRole"] = 0, ["user"] = profile, ["bubbleId"] = "0" };
        string attachment = "";
        if (reply != null)
            attachment = new JsonObject
            {
                ["messageType"] = "REPLY",
                ["replyInfo"] = new JsonObject { ["replyName"] = reply.Sender, ["replyText"] = reply.Preview,
                    ["replyMessageId"] = reply.Id, ["text"] = text }
            }.ToJsonString();
        return Encode((1, channel.ServerId), (2, channel.Id), (3, account), (9, reply == null ? 0 : 100),
            (10, reply == null ? text : ""), (11, attachment), (12, ext.ToJsonString()), (13, id),
            (20, 0), (21, "QChat"), (100, 1), (101, 1), (102, 1), (103, 1), (105, 1));
    }

    internal static ChatMessage Acknowledged(byte[] ack, string id, JsonElement user, string name, string text, ChatMessage? reply)
    {
        Dictionary<int, byte[]> response = ack.Length > 0 ? Decode(ack) : [];
        long.TryParse(response.Text(7), out long time);
        if (time <= 0) time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (time < 1_000_000_000_000) time *= 1000;
        return new ChatMessage(response.Text(13) is { Length: > 0 } keyId ? keyId : id, time, name, user.Str("userId", "id"),
            ChatMessage.MediaUrl(user.Str("avatar", "userAvatar"), true), text,
            reply == null ? "" : $"{reply.Sender} · {reply.Preview}", "", "", "").WithProfile(user);
    }
}

