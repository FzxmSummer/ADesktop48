using System.Buffers;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;

namespace Desktop48.Media;

/// <summary>Replay text files contain one [hh:mm:ss]name TAB message per line.</summary>
internal sealed class ReplayComments
{
    internal readonly record struct Entry(long Milliseconds, string Text, int BodyStart);
    private readonly Entry[] _entries;
    private ReplayComments(Entry[] entries) => _entries = entries;

    private const int ByteLimit = 4 * 1024 * 1024;
    private const int EntryLimit = 60_000;
    private static readonly SemaphoreSlim Slots = new(2);
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
        ConnectTimeout = TimeSpan.FromSeconds(5), PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = ByteLimit };

    public static Uri? TrustedAddress(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > 4096) return null;
        if (raw.StartsWith("//", StringComparison.Ordinal)) raw = "https:" + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            !uri.IsDefaultPort || uri.UserInfo.Length != 0 || uri.HostNameType != UriHostNameType.Dns ||
            (uri.IdnHost != "48.cn" && !uri.IdnHost.EndsWith(".48.cn", StringComparison.OrdinalIgnoreCase)))
            return null;
        return uri.Scheme == "https" ? uri : new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri;
    }

    public static async Task<ReplayComments> LoadAsync(Uri address, CancellationToken token)
    {
        if (TrustedAddress(address.AbsoluteUri) != address) throw new InvalidDataException();
        await Slots.WaitAsync(token).ConfigureAwait(false);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            using var response = await Client.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > ByteLimit) throw new InvalidDataException();
            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            return await ReadAsync(source, timeout.Token).ConfigureAwait(false);
        }
        finally { Slots.Release(); }
    }

    // Only one line and one IO block are needed. Do not hold the entire response,
    // a second copy of its bytes and a decoded multi-megabyte string at once.
    internal static async Task<ReplayComments> ReadAsync(Stream source, CancellationToken token)
    {
        var bytes = ArrayPool<byte>.Shared.Rent(16384);
        var line = ArrayPool<byte>.Shared.Rent(16384);
        var chars = ArrayPool<char>.Shared.Rent(16384);
        List<Entry> entries = [];
        int length = 0, total = 0;
        void Flush()
        {
            if (length > 0 && length <= 16384)
            {
                int n = Encoding.UTF8.GetChars(line.AsSpan(0, length), chars);
                AddLine(entries, chars.AsSpan(0, n).TrimStart('\uFEFF'));
            }
            length = 0;
        }
        try
        {
            while (entries.Count < EntryLimit)
            {
                token.ThrowIfCancellationRequested();
                int count = await source.ReadAsync(bytes.AsMemory(0, 16384), token).ConfigureAwait(false);
                if (count == 0) { Flush(); break; }
                if ((total += count) > ByteLimit) throw new InvalidDataException();
                for (int i = 0; i < count; i++)
                {
                    if (bytes[i] is 10 or 13)
                    {
                        Flush();
                        if (entries.Count == EntryLimit) break;
                    }
                    else if (length < 16384) line[length++] = bytes[i];
                    else length = 16385; // Skip through the next newline without growing the buffer.
                }
            }
            return Finish(entries);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(bytes);
            ArrayPool<byte>.Shared.Return(line);
            ArrayPool<char>.Shared.Return(chars);
        }
    }

    internal static ReplayComments Parse(string text, CancellationToken token = default)
    {
        List<Entry> entries = [];
        foreach (var line in text.AsSpan().TrimStart('\uFEFF').EnumerateLines())
        {
            token.ThrowIfCancellationRequested();
            AddLine(entries, line);
            if (entries.Count == EntryLimit) break;
        }
        return Finish(entries);
    }

    private static void AddLine(List<Entry> entries, ReadOnlySpan<char> line)
    {
        if (line.Length is < 10 or > 4096 || line[0] != '[') return;
        int close = line.IndexOf(']');
        if (close is < 6 or > 20) return;
        var time = line[1..close];
        int colon = time.IndexOf(':');
        int last = time.LastIndexOf(':');
        if (colon <= 0 || last <= colon ||
            !int.TryParse(time[..colon], NumberStyles.None, CultureInfo.InvariantCulture, out var h) || h > 99 ||
            !int.TryParse(time[(colon + 1)..last], NumberStyles.None, CultureInfo.InvariantCulture, out var m) || m > 59 ||
            !decimal.TryParse(time[(last + 1)..], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var s) || s >= 60) return;
        var body = line[(close + 1)..];
        int tab = body.IndexOf('\t');
        if (tab < 0) return;
        var author = body[..tab].Trim();
        var content = body[(tab + 1)..].Trim();
        if (content.IsEmpty) return;
        var stamp = (h * 3600 + m * 60) * 1000L + (long)(s * 1000);
        ReadOnlySpan<char> label = author.Length == 0 ? "观众" : author[..Math.Min(40, author.Length)];
        var message = content[..Math.Min(300, content.Length)];
        string value = $"{h:00}:{m:00}:{(int)s:00}   {label}　{message}";
        entries.Add(new Entry(stamp, value.Replace('\t', ' '), value.Length-message.Length));
    }

    private static ReplayComments Finish(List<Entry> entries)
    {
        for (int i = 1; i < entries.Count; i++)
            if (entries[i].Milliseconds < entries[i - 1].Milliseconds)
                return new(entries.OrderBy(x => x.Milliseconds).ToArray()); // Stable on ties.
        return new(entries.ToArray());
    }

    internal IEnumerable<CommentArchive.Line> Messages()
    {
        foreach (var e in _entries) yield return new(e.Milliseconds,e.Text[e.BodyStart..]);
    }

    public int Count => _entries.Length;

    // Recompute from the actual VLC time. This also handles backward seeks and replay.
    public int Cursor(long now)
    {
        int left = 0, right = _entries.Length;
        while (left < right)
        {
            int middle = left + (right - left) / 2;
            if (_entries[middle].Milliseconds <= now) left = middle + 1;
            else right = middle;
        }
        return left;
    }

    public string Line(int index) => index >= 0 && index < _entries.Length ? _entries[index].Text : "";
}
