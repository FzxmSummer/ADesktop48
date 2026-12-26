using System.Text.Json;
using System.Text.Json.Serialization;

namespace Desktop48.Social;

// Persist only numeric identifiers and counters. A client ID may be a synthetic key
// containing the message itself, so it must never become a persisted watermark.
internal sealed record RoomMark(string Member, string Server, string Channel, bool Main,
    long Seen, ulong SeenId, long Latest, ulong LatestId, int Count);
[JsonSerializable(typeof(RoomMark[]))]
internal partial class RoomMarkJson : JsonSerializerContext;

internal sealed class RoomReadState
{
    private readonly Dictionary<string, RoomMark> marks = [];
    internal IEnumerable<RoomMark> Entries => marks.Values;
    internal RoomMark? Get(string channel) => marks.GetValueOrDefault(channel);
    internal int Badge(string channel) => Get(channel)?.Count ?? 0;
    private static bool Valid(string? id) => id is { Length: > 0 and <= 32 } && id[0] != '0' && id.All(char.IsAsciiDigit);

    private static string FileName(string account) => Path.Combine(AppState.DataFolder, "room-unread",
        Path.ChangeExtension(RoomPins.FileName(account), ".json"));

    internal static RoomReadState Open(string account)
    {
        var state = new RoomReadState();
        if (!Valid(account)) return state;
        try
        {
            string path = FileName(account);
            if (new FileInfo(path) is not { Exists: true, Length: > 0 and <= 2_097_152 }) return state;
            var saved = JsonSerializer.Deserialize(File.ReadAllBytes(path),RoomMarkJson.Default.RoomMarkArray);
            foreach (var m in saved ?? [])
                if (m != null && Valid(m.Member) && Valid(m.Server) && Valid(m.Channel) &&
                    m.Latest >= m.Seen && m.Latest <= 253402300799999 && m.Seen >= 0 && m.Count is >= 0 and <= 50)
                    state.marks[m.Channel] = ApplyBadgePolicy(m);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return state;
    }

    internal static bool Save(string account, RoomMark[] snapshot)
    {
        if (!Valid(account)) return false;
        string path = FileName(account);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(snapshot,RoomMarkJson.Default.RoomMarkArray));
            File.Move(temp,path,true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
            return false;
        }
    }

    internal bool Reconcile(string member, RoomChannel main)
    {
        bool changed = false;
        foreach (var m in Entries.Where(m=>m.Member==member &&
            (m.Server!=main.ServerId || m.Main && m.Channel!=main.Id)).ToArray())
            changed |= marks.Remove(m.Channel);
        return changed;
    }

    internal bool Prune(HashSet<string> watched)
    {
        bool changed = false;
        foreach (var m in Entries.Where(m => !watched.Contains(m.Member)).ToArray())
            changed |= marks.Remove(m.Channel);
        return changed;
    }

    // 袋王 still advances previews and ordering, including marks from older profiles.
    internal const string DaiWang = "63";
    private static RoomMark ApplyBadgePolicy(RoomMark mark) =>
        mark.Member == DaiWang && mark.Count != 0
            ? mark with { Seen = mark.Latest, SeenId = mark.LatestId, Count = 0 }
            : mark;

    private bool Set(RoomMark next)
    {
        next = ApplyBadgePolicy(next);
        if (!Valid(next.Member) || !Valid(next.Channel) || !Valid(next.Server) || Get(next.Channel)==next) return false;
        marks[next.Channel] = next;
        return true;
    }

    private static bool Older(ChatMessage row, RoomMark m) => row.Time < m.Latest ||
        row.Time==m.Latest && row.ServerMessageId>0 && row.ServerMessageId<m.LatestId;

    // The owner endpoint is ordered newest-first; ParseHistory presents it oldest-first.
    // Compute the count from the whole latest page, never from the one-line preview.
    internal bool Probe(string member, RoomChannel channel, bool main, ChatMessage[] rows, RoomMark? expected)
    {
        if (!ReferenceEquals(Get(channel.Id),expected)) return false;
        if (rows.Length==0)
        {
            // A successfully read empty channel is also a baseline. Its very
            // first later message must be observable while the user is away.
            if (expected==null) return Set(new(member,channel.ServerId,channel.Id,main,0,0,0,0,0));
            return expected.Count>0 && Set(expected with { Count=0 });
        }
        var latest = rows[^1];
        if (latest.Time <= 0 || expected!=null && Older(latest,expected)) return false;
        if (member == DaiWang || expected == null || expected.Member!=member || expected.Server!=channel.ServerId)
            return Seen(member,channel,main,latest);
        int anchor = expected.SeenId==0 ? -1 : Array.FindLastIndex(rows,r=>r.ServerMessageId==expected.SeenId);
        int count = anchor>=0 ? rows.Length-anchor-1 : rows.Count(r=>r.Time>expected.Seen ||
            r.Time==expected.Seen && expected.SeenId>0 && r.ServerMessageId>expected.SeenId);
        return Set(expected with { Latest=latest.Time, LatestId=latest.ServerMessageId, Count=Math.Min(50,count), Main=main });
    }

    internal bool Seen(string member, RoomChannel channel, bool main, ChatMessage row)
    {
        var old = Get(channel.Id);
        if (row.Time<=0 || old!=null && (old.Member!=member || old.Server!=channel.ServerId || Older(row,old))) return false;
        return Set(new(member,channel.ServerId,channel.Id,main,row.Time,row.ServerMessageId,row.Time,row.ServerMessageId,0));
    }

    // The whole public page can consist of fan messages newer than the last
    // owner post. Acknowledge only the owner watermark already verified by
    // the monitor. Never save a fan's timestamp or ID as an owner read mark.
    internal bool SeenBeforePage(string member,RoomChannel channel,long earliest)
    {
        var mark=Get(channel.Id);
        if (mark is not { Count:>0 } || mark.Member!=member || mark.Server!=channel.ServerId ||
            mark.Latest<=0 || mark.Latest>=earliest) return false;
        return Set(mark with { Seen=mark.Latest, SeenId=mark.LatestId, Count=0 });
    }

    internal bool Push(string member, RoomChannel channel, bool main, ChatMessage row)
    {
        var old = Get(channel.Id);
        if (row.Time<=0 || row.SenderId!=member || row.SenderId=="121569667" ||
            old!=null && (old.Member!=member || old.Server!=channel.ServerId || Older(row,old) ||
                row.Time==old.Latest && (row.ServerMessageId==0 || row.ServerMessageId==old.LatestId))) return false;
        if (member == DaiWang) return Seen(member,channel,main,row);
        return Set(new(member,channel.ServerId,channel.Id,main,old?.Seen ?? row.Time-1,old?.SeenId ?? 0,
            row.Time,row.ServerMessageId,Math.Min(50,(old?.Count ?? 0)+1)));
    }

    internal bool Clear()
    {
        bool changed = false;
        foreach (var m in Entries.Where(m=>m.Count>0).ToArray())
            changed |= Set(m with { Seen=m.Latest, SeenId=m.LatestId, Count=0 });
        return changed;
    }
}
