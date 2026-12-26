using System.Security.Cryptography;
using System.Text;

namespace Desktop48.Social;

/// <summary>Only ordered member IDs are persisted. Search and account data stay out of this file.</summary>
internal sealed class RoomPins
{
    private readonly Dictionary<string, int> order = new(StringComparer.Ordinal);
    private readonly string? file;

    internal RoomPins(string? file = null, IEnumerable<string>? initial = null)
    {
        this.file = file;
        foreach (string id in initial ?? [])
            if (Valid(id)) order.TryAdd(id, order.Count);
    }

    internal static string FileName(string account) => account.Length == 0 ? "guest.txt" :
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(account))) + ".txt";

    internal static RoomPins Open(string? account)
    {
        if (account == null || StartupProbe.Active) return new();
        string path = Path.Combine(AppState.DataFolder, "room-pins", FileName(account));
        try
        {
            if (new FileInfo(path) is { Exists: true, Length: <= 1_048_576 })
                return new(path, File.ReadLines(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(path);
    }

    private static bool Valid(string id) => id.Length is > 0 and <= 32 && id[0] != '0' && id.All(char.IsAsciiDigit);
    internal bool Has(string id) => order.ContainsKey(id);
    internal int Rank(string id) => order.GetValueOrDefault(id, int.MaxValue);

    internal bool Toggle(string id)
    {
        if (!Valid(id)) return false;
        var next = order.Keys.OrderBy(Rank).ToList();
        if (!next.Remove(id)) next.Insert(0, id);
        if (file != null)
        {
            string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllLines(temp, next);
                File.Move(temp, file, overwrite: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try { File.Delete(temp); }
                catch (Exception secondary) when (secondary is IOException or UnauthorizedAccessException) { }
                return false;
            }
        }
        order.Clear();
        foreach (string value in next) order.Add(value, order.Count);
        return true;
    }

    internal IEnumerable<Peer> Filter(IEnumerable<Peer> source, string query, Func<Peer, bool> visible,
        bool byTime = true)
    {
        var rows = source.Where(p => query.Length == 0
                ? Has(p.Id) || visible(p)
                : p.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                  || p.UserId.Contains(query, StringComparison.OrdinalIgnoreCase)
                  || p.SearchText.Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => Rank(p.Id));
        // OrderBy is stable. Room views freeze their source order after the initial previews.
        return byTime ? rows.ThenByDescending(p => p.Updated) : rows;
    }
}
