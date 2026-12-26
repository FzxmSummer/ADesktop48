using System.Text.Json;

namespace Desktop48.Social;

// Transaction IDs describe individual sends. A giftId is only a product ID.
// Keep neither the raw message nor its profile, receipt or catalog payload.
internal sealed record GiftNotice(string Kind, string Sender, string Name, string Amount, string Product,
    string Event, string Server, bool Pushed = false)
{
    private static readonly string[] EventKeys = ["giftOrderId", "orderId", "giftRecordId", "presentRecordId",
        "giftSendId", "sendRecordId", "transactionId", "orderNo", "requestId"];

    internal static GiftNotice From(string kind, string sender, string name, string amount,
        JsonElement gift, JsonElement body, JsonElement outer, string server = "")
    {
        static string Key(string id) => id.Length is > 0 and <= 128 && id is not ("0" or "-1" or "null") ? id : "";
        var order = Key(gift.Str(EventKeys));
        if (order == "") order = Key(body.Str(EventKeys));
        if (order == "") order = Key(outer.Str(EventKeys));
        return new(kind, Key(sender), name.Trim(), amount.Trim(), Key(gift.Str("giftId", "presentId")), order, Key(server));
    }
}

// One bounded tracker per live session or selected channel, before either UI
// surface sees the event. Distinct notification forms are paired one-to-one.
internal sealed class GiftDeliveries
{
    private sealed class Received(GiftNotice notice, string id, long time)
    {
        public readonly GiftNotice Notice = notice;
        public readonly long Time = time;
        public readonly string Id = id;
        public string? Partner;
        public string? PartnerServer;
        public string? OtherTransport;
        public string? OtherServer;
        public string Event = notice.Event;
    }
    private readonly List<Received> recent = [];
    internal void Clear() => recent.Clear();
    internal void Forget(string id) => recent.RemoveAll(e => e.Id == id);

    internal bool Accept(GiftNotice gift, string id, long time)
    {
        int partner = -1;
        for (int i = recent.Count - 1; i >= 0; i--)
        {
            var entry = recent[i];
            var first = entry.Notice;
            if (id.Length > 0 && (entry.Id == id || entry.Partner == id || entry.OtherTransport == id) ||
                gift.Server.Length > 0 && (first.Server == gift.Server || entry.PartnerServer == gift.Server ||
                    entry.OtherServer == gift.Server)) return false;
            if (gift.Sender != first.Sender || gift.Amount != first.Amount || gift.Name != first.Name ||
                gift.Product.Length > 0 && first.Product.Length > 0 && gift.Product != first.Product) continue;
            if (gift.Event.Length > 0 && entry.Event.Length > 0)
            {
                if (gift.Event == entry.Event) return false;
                continue;
            }
            if (gift.Sender == "" || time <= 0 || entry.Time <= 0 || Math.Abs(time - entry.Time) > 1000) continue;
            // A push can have only a client ID and the HTTP replica only a server
            // ID. Match exact timestamps (or the same truncated second) once.
            if (first.Pushed != gift.Pushed && entry.OtherTransport == null &&
                (first.Server == "" || gift.Server == "") &&
                (time == entry.Time || time/1000 == entry.Time/1000 && (time%1000 == 0 || entry.Time%1000 == 0)))
            {
                entry.OtherTransport = id;
                entry.OtherServer = gift.Server;
                if (entry.Event == "") entry.Event = gift.Event;
                return false;
            }
            // Pair different notification forms one-to-one. Do not suppress
            // repeated sends of the same form or two distinct identified orders.
            if (entry.Partner == null && first.Kind != gift.Kind && Pairable(first.Kind) && Pairable(gift.Kind))
                partner = i;
        }
        if (partner >= 0)
        {
            var matched = recent[partner];
            matched.Partner = id;
            matched.PartnerServer = gift.Server;
            if (matched.Event == "") matched.Event = gift.Event;
            return false;
        }
        if (recent.Count == 256) recent.RemoveAt(0);
        recent.Add(new(gift, id, time));
        return true;
    }

    private static bool Pairable(string kind) => kind is "PRESENT_NORMAL" or "GIFT_NORMAL" or "PRESENT_TEXT" or "GIFT_TEXT";
}

public partial class RoomsView
{
    private readonly GiftDeliveries roomGifts = new();

    private bool RegisterMessage(ChatMessage row)
    {
        if (row.Gift != null && !roomGifts.Accept(row.Gift, row.Id, row.Time)) return false;
        return messageIds.Add(row.Id);
    }
}
