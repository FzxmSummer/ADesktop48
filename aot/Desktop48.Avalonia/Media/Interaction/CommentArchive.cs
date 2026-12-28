using System.Security.Cryptography;
using System.Text;

namespace Desktop48.Media;

// Only reuse messages delivered to the player. Recording must never open another chat session.
internal sealed class CommentCapture : IDisposable
{
    private static event Action<string,string>? Received;
    internal static void Receive(string key,string text) => Received?.Invoke(key,text);
    private readonly string key;
    private readonly List<CommentArchive.Line> lines = [];
    private readonly long started = Environment.TickCount64;
    private int chars;
    private bool closed;

    internal static string? Key(StreamSource source) => source.BroadcastKey ??
        (source.BiliRoom>0 ? $"bili:{source.BiliRoom}" : null);

    internal CommentCapture(string key)
    {
        this.key = key;
        Received += Append;
    }

    private void Append(string id,string text)
    {
        if (id!=key || string.IsNullOrWhiteSpace(text) || !AppState.Settings.ArchiveComments) return;
        lock (lines)
        {
            if (closed || lines.Count>=60000 || chars>=2_000_000) return;
            text=text[..Math.Min(text.Length,300)];
            chars+=text.Length;
            lines.Add(new(Environment.TickCount64-started,text));
        }
    }

    internal IEnumerable<CommentArchive.Line> Finish()
    {
        Dispose();
        return lines;
    }

    public void Dispose()
    {
        lock (lines)
        {
            if (closed) return;
            closed=true;
            Received-=Append;
        }
    }
}

internal static class CommentArchive
{
    internal readonly record struct Line(long Ms,string Text);
    private static string Folder => Path.Combine(AppState.DataFolder,"comments");
    internal static bool Exists => Directory.Exists(Folder);
    internal static string Address(string path) => Path.Combine(Folder,Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())))+".chat");
    private static string Header(FileInfo file) => FormattableString.Invariant($"v1 {file.Length} {file.LastWriteTimeUtc.Ticks}");
    internal static void Forget(string path)
    {
        var file=Address(path);
        if (File.Exists(file)) File.Delete(file);
    }

    internal static bool Available(FileInfo file)
    {
        try
        {
            var path=Address(file.FullName);
            return File.Exists(path) && File.ReadLines(path).FirstOrDefault()==Header(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static async Task SaveReplayAsync(string path,Uri address)
    {
        try
        {
            var file=new FileInfo(path);
            file.Refresh();
            var replay=await ReplayComments.LoadAsync(address,CancellationToken.None).ConfigureAwait(false);
            if (AppState.Settings.ArchiveComments && Store(file,replay.Messages())) DownloadIndex.NotifyChanged();
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* Optional, never fail the media transfer. */ }
    }

    internal static bool Store(FileInfo file,IEnumerable<Line> lines)
    {
        string? tmp=null;
        try
        {
            if (!file.Exists) return false;
            string header=Header(file);
            var path=Address(file.FullName);
            Directory.CreateDirectory(Folder);
            tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            int count=0;
            using (var writer=new StreamWriter(new FileStream(tmp,FileMode.CreateNew,FileAccess.Write)))
            {
                writer.WriteLine(header);
                foreach (var entry in lines)
                {
                    if (entry.Ms<0 || string.IsNullOrWhiteSpace(entry.Text)) continue;
                    writer.WriteLine($"{entry.Ms}\t{entry.Text.ReplaceLineEndings(" ").Replace('\t',' ')}");
                    count++;
                }
            }
            file.Refresh();
            if (count==0 || !file.Exists || header!=Header(file)) return false;
            File.Move(tmp,path,true);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally
        {
            try { if (tmp!=null) File.Delete(tmp); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    internal static IEnumerable<Line> Read(FileInfo file)
    {
        var path=Address(file.FullName);
        if (new FileInfo(path).Length>10*1024*1024) throw new InvalidDataException();
        using var input=new StreamReader(path);
        if (input.ReadLine()!=Header(file)) throw new InvalidDataException();
        while (input.ReadLine() is { } row)
        {
            int tab=row.IndexOf('\t');
            if (tab>0 && long.TryParse(row.AsSpan(0,tab),out var ms) && ms is >=0 and < 1000L*3600*1000)
                yield return new(ms,row[(tab+1)..]);
        }
    }
}
