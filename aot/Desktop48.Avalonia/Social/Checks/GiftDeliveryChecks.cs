using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Desktop48.Media;

namespace Desktop48.Social;

public partial class RoomsView
{
    // Offline synthetic transport envelopes. This never builds a purchase request.
    internal void CheckGiftEchoes(Action<bool,string> check, Action layout, Action<string> save)
    {
        if (!Sample || direct || !StartupProbe.Active) throw new InvalidOperationException();
        const string one = "荧光棒-E × 1";
        long time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var before = messages.Count;
        var oldChat = chat;
        var previousSource = sampleHistory;
        var oldCursor = older;
        chat = new RoomChat(new RoomChannel("1", "2", "test"), "1001", default);
        static string Body(string kind, string order, int amount = 1, int who = 9001) =>
            $$$"""{"messageType":"{{{kind}}}","user":{"userId":"{{{who}}}","nickName":"小夏"},"giftInfo":{"giftId":"7","giftName":"荧光棒-E","giftNum":{{{amount}}},"orderId":"{{{order}}}"}}""";
        ChatMessage Push(string kind, string order, string client, long server, int delay = 0) =>
            RoomChat.ParsePush(NimWire.Decode(NimWire.Encode((3,"9001"), (6,"小夏"), (7,(time + delay).ToString()),
                (9,100), (11,Body(kind, order)), (13,client), (14,server.ToString()))))!;
        try
        {
            var normal = Push("PRESENT_NORMAL", "purchase-a", "push-1", 101);
            var text = Push("GIFT_TEXT", "purchase-a", "push-2", 102, 42);
            OnPush(normal);
            OnPush(text);
            OnPush(normal);
            // This embedded window never has foreground focus. Exercise the
            // same "Latest" action used to reveal messages after restoring it.
            JumpLatest(null, new Avalonia.Interactivity.RoutedEventArgs());
            layout();
            check(messages.Count == before+1 && messages[^1].Message.Body == one,
                "Room immediately renders one glow stick on the push path before any HTTP refresh");
            var history = ChatMessage.Parse(JsonElement.Parse($$$"""{"msgType":"PRESENT_NORMAL","msgTime":{{{time}}},"senderId":9001,"msgIdServer":101,"bodys":{{{Body("PRESENT_NORMAL", "")}}} }"""),false)!;
            sampleHistory = (_,_) => Task.FromResult(new HistoryPage([history], 0, time, true));
            ReadAsync(0, threadSource!.Token, refresh: true).GetAwaiter().GetResult();
            layout();
            check(normal.Body == one && text.Body == one && history.Body == one &&
                messages.Count == before+1 && messages[^1].Message.Body == one && messageIds.Count == messages.Count,
                "荧光棒-E × 1 / room: normal, text, redelivery and HTTP history produce one bubble");
            check(Feed.GetVisualDescendants().OfType<SelectableTextBlock>().Count(x =>
                x.IsEffectivelyVisible && x.Text == one) == 1,
                "One realized gift bubble after jumping to the latest messages and merging the history page");
            save("Room-gift-single");
            OnPush(Push("PRESENT_NORMAL", "purchase-b", "push-3", 103, 100));
            OnPush(Push("PRESENT_TEXT", "purchase-b", "push-4", 104, 105));
            check(messages.Count == before+2, "Two independent room gift orders remain visible even 100 ms apart");
        }
        finally
        {
            sampleHistory = previousSource;
            chat = oldChat;
            older = oldCursor;
            var shadow = new GiftDeliveries();
            var pushed = Push("GIFT_TEXT", "", "only-client", 0);
            var mirror = pushed.Gift! with { Pushed = false, Server = "5001" };
            check(shadow.Accept(pushed.Gift!,pushed.Id,time) && !shadow.Accept(mirror,"5001",time) &&
                !shadow.Accept(mirror,"5001",time) && shadow.Accept(mirror with { Server = "5002" },"5002",time+200),
                "Client-only push merges with its server-only HTTP replica and repeated refresh leaves one entry");
            while (messages.Count > before)
            {
                var last = messages[^1].Message;
                messageIds.Remove(last.Id);
                roomGifts.Forget(last.Id);
                messages.RemoveAt(messages.Count - 1);
            }
            layout();
        }

        var tracker = new LiveChatPanel.Deliveries();
        bool Accept(string kind, string order, string id, long milliseconds, int amount = 1, int who = 9001)
        {
            var packet = NimWire.Encode((1,id), (2,100), (3,Body(kind, order, amount, who)));
            var line = LiveChatPanel.Parse(NimWire.Decode(packet), "42", "123", "321");
            return line.IsGift && tracker.Accept(id, line, "123", milliseconds);
        }
        check(Accept("GIFT_TEXT", "a", "1", 100) && !Accept("PRESENT_NORMAL", "a", "2", 300) &&
              !Accept("GIFT_TEXT", "a", "3", 2000) && Accept("PRESENT_NORMAL", "b", "4", 2030),
            "Live: one banner and one chat event per order, including reversed and delayed echoes");
        tracker = new();
        check(Accept("PRESENT_NORMAL", "", "5", 100) && Accept("PRESENT_NORMAL", "", "6", 175) &&
              !Accept("GIFT_TEXT", "", "7", 200) && !Accept("GIFT_TEXT", "", "8", 225) &&
              Accept("GIFT_TEXT", "", "9", 250),
            "Live: missing order IDs pair text and normal packets one-to-one without swallowing successive gifts");
        tracker = new();
        check(Accept("GIFT_NORMAL", "", "10", 100) && Accept("PRESENT_TEXT", "", "11", 102, who: 9002) &&
              Accept("GIFT_TEXT", "", "12", 104, amount: 2) && Accept("GIFT_TEXT", "", "13", 1200) &&
              tracker.Accept("14", new("小夏", one, SenderId:"9001"), "123", 1205),
            "Different senders, amounts, later gifts and matching plain text remain independent");
    }
}
