using System.Globalization;

namespace Desktop48.Social;

// UI-owned index. A member ID is available before the server map request, so opening
// the sidebar can resolve the image locally even if the IM service is unavailable.
internal sealed class RoomIconCache
{
    internal const int Limit = 400;
    internal const int HitSeconds = 6 * 3600, MissSeconds = 30 * 60;
    private const int LifetimeSeconds = 7 * 86400;
    private readonly record struct Icon(string Url, long CheckedAt);
    private readonly Dictionary<string, Icon> entries = [];
    private readonly string? file;
    private static readonly object Gate = new();
    private static Task writes = Task.CompletedTask;
    private int revision;
    private int generation = Images.CacheGeneration;

    internal RoomIconCache(string? account = null)
    {
        if (account != null && ValidId(account))
            file = Path.Combine(AppState.DataFolder, "thumbs", "rooms-" +
                Path.ChangeExtension(RoomPins.FileName(account), ".icons"));
    }

    private static bool ValidId(string id) => id.Length is > 0 and <= 32 && id[0] != '0' && id.All(char.IsAsciiDigit);
    internal static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    internal string Get(string id) => generation == Images.CacheGeneration && entries.TryGetValue(id, out var icon) ? icon.Url : "";
    internal bool Fresh(string id, long now) => generation == Images.CacheGeneration && entries.TryGetValue(id, out var icon) &&
        icon.CheckedAt <= now && now - icon.CheckedAt < (icon.Url.Length == 0 ? MissSeconds : HitSeconds);

    internal void Set(string id, string url, long now)
    {
        if (!ValidId(id)) return;
        // A still-open sidebar must not write an old snapshot after a clear.
        if (generation != Images.CacheGeneration)
        {
            entries.Clear();
            generation = Images.CacheGeneration;
        }
        if (entries.Count == Limit && !entries.ContainsKey(id))
            entries.Remove(entries.MinBy(pair => pair.Value.CheckedAt).Key);
        entries[id] = new(url, now);
    }

    // Do not store a signed URL, query, credentials, fragment, arbitrary external
    // address or authenticated API envelope. An empty URL is an explicit miss.
    private static bool Safe(string url) => url.Length == 0 || (url.Length <= 2048 &&
        url.IndexOfAny(['?', '#', '\r', '\n', '\t']) < 0 &&
        url.StartsWith("https://", StringComparison.Ordinal) && ChatMessage.MediaUrl(url, true) == url);

    internal static RoomIconCache Open(string? account, long now)
    {
        var result = new RoomIconCache(account);
        if (result.file == null || !Images.PendingClear.IsCompletedSuccessfully) return result;
        try
        {
            using var stream = new FileStream(result.file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 1_048_576) return result;
            using var reader = new StreamReader(stream);
            for (int i = 0; i < Limit && reader.ReadLine() is { } line; i++)
            {
                var fields = line.Split('\t', 3);
                if (fields.Length != 3 || !ValidId(fields[0]) ||
                    !long.TryParse(fields[1], NumberStyles.None, CultureInfo.InvariantCulture, out var at) ||
                    at <= 0 || at > now || now - at >= LifetimeSeconds || !Safe(fields[2])) continue;
                if (fields[2].Length != 0 || now - at < MissSeconds)
                    result.entries[fields[0]] = new(fields[2], at);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return result;
    }

    internal Task SaveAsync()
    {
        if (file == null || generation != Images.CacheGeneration) return Task.CompletedTask;
        int version = Interlocked.Increment(ref revision);
        int savingGeneration = generation;
        var snapshot = entries.ToArray();
        bool Current() => version == Volatile.Read(ref revision) && savingGeneration == Images.CacheGeneration;
        // Serialize replacements across rapid close/reopen cycles. Superseded writes can skip I/O.
        lock (Gate)
            return writes = writes.ContinueWith(async _ =>
            {
                await Images.PendingClear.ConfigureAwait(false);
                if (!Current()) return;
                string temp = file + "." + Path.GetRandomFileName();
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllLines(temp, snapshot.Where(pair => Safe(pair.Value.Url)).Select(pair =>
                        FormattableString.Invariant($"{pair.Key}\t{pair.Value.CheckedAt}\t{pair.Value.Url}")));
                    if (Current()) Images.CommitFile(temp, file, savingGeneration);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                finally
                {
                    try { File.Delete(temp); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                }
            }, TaskScheduler.Default).Unwrap();
    }
}
