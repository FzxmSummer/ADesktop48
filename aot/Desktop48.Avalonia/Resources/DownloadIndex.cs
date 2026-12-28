using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Desktop48;

internal enum FileKind { Photo, Video, Audio }
internal sealed record SavedMedia(string FileName, FileKind Kind, string Member, long Bytes, DateTime Date)
{
    internal bool HasComments { get; init; }
    internal string Title => DownloadIndex.Caption(FileName);
    internal string Category => Member.Length == 0 ? Appearance.English ? "Unsorted" : "未分类" : Member;
    internal string Size => Bytes >= 1048576 ? $"{Bytes / 1048576d:N1} MB" : $"{Math.Max(1, Bytes / 1024d):N0} KB";
}

internal sealed record SavedLocation(string FileName, string Member);
[JsonSerializable(typeof(SavedLocation))]
internal partial class LocationJson : JsonSerializerContext;

// Only completed downloads and explicit local corrections get a record. Never store an
// address, user token or media content here. An interrupted last line is harmless.
internal static partial class DownloadIndex
{
    private static readonly object Sync = new();
    private static string Index => Path.Combine(AppState.DataFolder, "downloads.jsonl");
    internal static event Action? Changed;
    internal static void NotifyChanged() => Changed?.Invoke();
    internal static FileKind? Classify(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".jpg" or ".jpeg" or ".png" or ".webp" or ".gif" or ".bmp" => FileKind.Photo,
        ".ts" or ".mp4" or ".flv" or ".mkv" or ".m4v" or ".webm" or ".mov" or ".avi" or ".mts" or ".wmv" => FileKind.Video,
        ".amr" or ".aac" or ".m4a" or ".mp3" or ".flac" or ".wav" or ".ogg" or ".opus" or ".wma" or ".aiff" => FileKind.Audio,
        _ => null
    };

    internal static bool Local(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length <= 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            !Path.IsPathFullyQualified(path) || path.AsSpan(2).Contains(':') || path.Any(char.IsControl)) return false;
        var resolved = Path.GetFullPath(path);
        return resolved.Length > 3 && (!StartupProbe.Active ||
            resolved.StartsWith(Path.TrimEndingDirectorySeparator(AppState.DataFolder) + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"^A?Desktop48_(.+)_\d{9,}_\d{3,}(?:_\d+)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GalleryName();
    [GeneratedRegex(@"^(?:\d{8}_\d{6}_\d{3}|[a-fA-F0-9]{32})_(.+)$")]
    private static partial Regex TransferName();
    [GeneratedRegex(@"^(?:SNH|GNZ|BEJ|CKG|CGT|SHY|CNP)48[\s\-－·_]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TeamPrefix();

    internal static string Caption(string file)
    {
        string raw = Path.GetFileNameWithoutExtension(file);
        var title = TransferName().Match(raw);
        if (title.Success)
        {
            string value = title.Groups[1].Value;
            int split = value.IndexOf(" · ", StringComparison.Ordinal);
            return split > 0 && split + 3 < value.Length ? value[(split + 3)..] : value;
        }
        var room = GalleryName().Match(raw);
        return room.Success ? Clean(room.Groups[1].Value) + " · " + (Appearance.English ? "Photo" : "房间图片") : raw;
    }

    internal static string MemberOf(string file, string? folder = null)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var album = GalleryName().Match(name);
        if (album.Success) return Clean(album.Groups[1].Value);
        var transfer = TransferName().Match(name);
        if (transfer.Success) name = transfer.Groups[1].Value;
        int separator = name.IndexOf(" · ", StringComparison.Ordinal);
        if (separator > 0) return Clean(name[..separator]);
        if (TeamPrefix().IsMatch(name)) return Clean(name);
        return Clean(folder ?? "");
    }

    internal static string Clean(string name)
    {
        string value = TeamPrefix().Replace(name.Trim(), "").Trim();
        return value.Length is 0 or > 36 || value.Any(char.IsControl) || value.ToLowerInvariant() is
            "pictures" or "photos" or "videos" or "images" or "audio" or "downloads" or "desktop48" or
            "图片" or "语音" or "视频" or "录制" or "公演" or "下载" or "直播" ? "" : value;
    }

    // Call on a worker, after committing the file. A full disk must never turn
    // an already successful media save into a failure.
    internal static bool Register(string path, string? member = null)
    {
        try
        {
            if (!Local(path) || Classify(path) == null) return false;
            var entry = new SavedLocation(Path.GetFullPath(path), member == null ? MemberOf(path) : Clean(member));
            var line = JsonSerializer.Serialize(entry, LocationJson.Default.SavedLocation);
            lock (Sync)
            {
                if (!File.Exists(entry.FileName)) return false;
                Directory.CreateDirectory(AppState.DataFolder);
                File.AppendAllText(Index, line + "\n");
            }
            Changed?.Invoke();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal static int RegisterGroup(SavedMedia[] files,string member)
    {
        int count=0;
        try
        {
            lock (Sync)
            {
                Directory.CreateDirectory(AppState.DataFolder);
                using var writer=File.AppendText(Index);
                foreach (var file in files)
                {
                    var source=new FileInfo(file.FileName);
                    if (!Local(source.FullName) || !source.Exists || source.Length!=file.Bytes || source.LastWriteTime!=file.Date) continue;
                    writer.WriteLine(JsonSerializer.Serialize(new SavedLocation(source.FullName,Clean(member)),LocationJson.Default.SavedLocation));
                    count++;
                }
            }
            return count;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return 0; }
    }

    private static SavedLocation? Parse(string line)
    {
        if (line.Length > 200_000) return null;
        try
        {
            if (JsonSerializer.Deserialize(line, LocationJson.Default.SavedLocation) is
                { FileName: { } path, Member: { } label } && Local(path))
                return new(Path.GetFullPath(path), label);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or IOException) { }
        return null;
    }

    // Remove all historical overrides, preserving unrelated and even malformed lines.
    // A failed metadata update must never trigger another Shell operation.
    internal static bool ForgetMany(IEnumerable<string> paths)
    {
        try
        {
            lock (Sync)
            {
                var removed = paths.Where(p => !File.Exists(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                if (removed.Count == 0) return true;
                bool complete=true;
                foreach (var path in removed)
                {
                    try { Media.CommentArchive.Forget(path); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete=false; }
                }
                if (!File.Exists(Index)) return complete;
                var entries = File.ReadAllLines(Index);
                bool Matches(string line) => Parse(line) is { } entry && removed.Contains(entry.FileName);
                var kept = entries.Where(line => !Matches(line)).ToArray();
                if (kept.Length == entries.Length) return complete;
                string tmp = Index + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var output = new StreamWriter(new FileStream(tmp, FileMode.CreateNew, FileAccess.Write)))
                        foreach (var line in kept) output.WriteLine(line);
                    File.Move(tmp, Index, true);
                }
                finally { File.Delete(tmp); }
                return complete;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    internal static SavedMedia[] Read(string[] roots, CancellationToken token)
    {
        var known = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string,SavedMedia>(StringComparer.OrdinalIgnoreCase);
        const FileAttributes skip = FileAttributes.System | FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.Offline;
        try
        {
            using var stream = new FileStream(Index, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                token.ThrowIfCancellationRequested();
                if (Parse(line) is { } entry) known[entry.FileName] = entry.Member;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }

        bool hasArchives=Media.CommentArchive.Exists;
        void Add(FileInfo file, string? folder)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var path = file.FullName;
                if (Classify(path) is not { } type || found.ContainsKey(path) || !file.Exists ||
                    (file.Attributes & skip) != 0 || file.Length == 0) return;
                string member = known.TryGetValue(path, out var saved) ? saved : MemberOf(path, folder);
                found.Add(path, new(path, type, member, file.Length, file.LastWriteTime)
                    { HasComments=hasArchives && type!=FileKind.Photo && Media.CommentArchive.Available(file) });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        var checkedParents = new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        bool SafeParents(DirectoryInfo folder)
        {
            if (checkedParents.TryGetValue(folder.FullName, out bool ok)) return ok;
            // Check the root first; do not stat a child through a junction.
            var ancestors = new Stack<DirectoryInfo>();
            ok = true;
            for (var current = folder; current != null; current = current.Parent)
            {
                token.ThrowIfCancellationRequested();
                if (checkedParents.TryGetValue(current.FullName, out var knownSafe)) { ok = knownSafe; break; }
                ancestors.Push(current);
            }
            foreach (var ancestor in ancestors)
            {
                token.ThrowIfCancellationRequested();
                ok = checkedParents[ancestor.FullName] = ok && ancestor.Exists &&
                    (ancestor.Attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) == 0;
            }
            return ok;
        }

        // Enumerate each directory once, including overlapping roots. Check cancellation
        // between directories as well as files (a large tree may have no matching files).
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = skip };
        foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                if (!Local(root)) continue;
                var folder = new DirectoryInfo(root);
                if (!SafeParents(folder) || (folder.Attributes & skip) != 0) continue;
                var pending = new Stack<(DirectoryInfo Folder, int Depth)>();
                pending.Push((folder, 0));
                while (pending.TryPop(out var current))
                {
                    token.ThrowIfCancellationRequested();
                    if (!visited.Add(Path.TrimEndingDirectorySeparator(current.Folder.FullName))) continue;
                    try
                    {
                        foreach (var entry in current.Folder.EnumerateFileSystemInfos("*", options))
                        {
                            token.ThrowIfCancellationRequested();
                            if (entry is DirectoryInfo child && current.Depth < 12)
                                pending.Push((child, current.Depth + 1));
                            else if (entry is FileInfo file)
                                Add(file, current.Depth == 0 ? null : current.Folder.Name);
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        // Photos can be saved to any chosen destination. Read just these files,
        // never the rest of the user's unrelated destination folder.
        foreach (var path in known.Keys)
        {
            token.ThrowIfCancellationRequested();
            if (found.ContainsKey(path)) continue;
            try
            {
                var file = new FileInfo(path);
                if (file.Directory is { } parent && SafeParents(parent)) Add(file, null);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { }
        }
        token.ThrowIfCancellationRequested();
        return found.Values.OrderByDescending(item => item.Date).ThenBy(item => item.FileName).ToArray();
    }
}
