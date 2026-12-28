using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Desktop48.Media;

namespace Desktop48;

internal enum CommentFormat { None, Srt, Ass, Txt, Json }
internal sealed record ExportOptions(bool Media, bool Folders, bool Manifest, CommentFormat Comments);
internal sealed record ExportResult(string Folder,int Media,int Comments,int Skipped,int Errors);

// One sequential worker per export. All outputs go to a fresh tree, never back to input files.
internal static class ResourceExport
{
    internal static ExportResult Run(SavedMedia[] items,string target,ExportOptions options,
        IProgress<double>? progress,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string root=Path.Combine(target,$"ADesktop48_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}");
        if (!DownloadIndex.Local(root) || Directory.Exists(root)) throw new IOException();
        Directory.CreateDirectory(root);
        int copies=0,comments=0,skipped=0,errors=0;
        var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var clock=Stopwatch.StartNew();
        long total=items.Sum(x=>options.Media ? x.Bytes : 1L), completed=0;
        using var csv=options.Manifest ? new StreamWriter(File.Open(Path.Combine(root,"index.csv"),FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(true)) : null;
        csv?.WriteLine("Member,Date,Original file,Bytes,Media,Comments");
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            long unit=options.Media ? item.Bytes : 1L;
            string video="",chat="";
            try
            {
                var src=new FileInfo(item.FileName);
                if (!DownloadIndex.Local(src.FullName) || !src.Exists || src.Length!=item.Bytes || src.LastWriteTime!=item.Date ||
                    (src.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Offline))!=0) throw new IOException();
                for (var dir=src.Directory; dir!=null; dir=dir.Parent)
                    if (dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw new IOException();

                var folder=options.Folders ? Path.Combine(root,SafeSegment(item.Category),item.Date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)) : root;
                string name=Path.GetFileNameWithoutExtension(src.Name);
                if (name.Length==0) name="media";
                string stem=Path.Combine(folder,name);
                for (int i=2;!used.Add(stem);i++) stem=Path.Combine(folder,$"{name} ({i})");
                if (options.Media || item.HasComments && options.Comments!=CommentFormat.None) Directory.CreateDirectory(folder);
                if (options.Media)
                {
                    var path=stem+src.Extension;
                    Write(path,stream=>
                    {
                        using var input=new FileStream(src.FullName,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan);
                        if (input.Length!=item.Bytes || File.GetLastWriteTime(src.FullName)!=item.Date) throw new IOException();
                        var buffer=System.Buffers.ArrayPool<byte>.Shared.Rent(262144);
                        try
                        {
                            int n;
                            while ((n=input.Read(buffer))>0)
                            {
                                token.ThrowIfCancellationRequested();
                                stream.Write(buffer,0,n);
                                Report(input.Position);
                            }
                            if (stream.Length!=item.Bytes) throw new IOException();
                        }
                        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
                    },token);
                    copies++;
                    video=Path.GetRelativePath(root,path);
                }
                if (options.Comments!=CommentFormat.None)
                {
                    if (!item.HasComments) skipped++;
                    else
                    {
                        string path=stem+"."+options.Comments.ToString().ToLowerInvariant();
                        Write(path,stream=>Subtitles(stream,src,options.Comments,token),token);
                        comments++;
                        chat=Path.GetRelativePath(root,path);
                    }
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
            { errors++; }
            csv?.WriteLine($"{Cell(item.Category)},{item.Date:yyyy-MM-dd HH:mm:ss},{Cell(Path.GetFileName(item.FileName))},{item.Bytes},{Cell(video)},{Cell(chat)}");
            completed+=unit;
            Report(0);
        }
        progress?.Report(100);
        return new(root,copies,comments,skipped,errors);

        void Report(long extra)
        {
            if (clock.ElapsedMilliseconds<125) return;
            progress?.Report((completed+extra)*100d/Math.Max(1,total));
            clock.Restart();
        }
    }

    private static string Cell(string s)
    {
        if (s.TrimStart() is [ '=' or '+' or '-' or '@', .. ]) s="'"+s;
        return "\""+s.Replace("\"","\"\"")+"\"";
    }

    internal static string SafeSegment(string s)
    {
        var invalid=Path.GetInvalidFileNameChars();
        s=new string(s.Select(c=>invalid.Contains(c) ? '_' : c).ToArray()).Trim(' ','.');
        var first=s.Split('.')[0].TrimEnd().ToUpperInvariant();
        return first is "" or "CON" or "NUL" or "PRN" or "AUX" || first.StartsWith("COM") || first.StartsWith("LPT") ? "_"+s : s;
    }

    private static void Write(string path,Action<Stream> write,CancellationToken token)
    {
        string temporary=path+"."+Guid.NewGuid().ToString("N")+".part";
        try
        {
            using (var output=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write)) write(output);
            token.ThrowIfCancellationRequested();
            File.Move(temporary,path);
        }
        finally { File.Delete(temporary); }
    }

    private static string Time(long ms,bool ass=false) => ass ?
        $"{ms/3600000}:{ms/60000%60:00}:{ms/1000%60:00}.{ms%1000/10:00}" :
        $"{ms/3600000:00}:{ms/60000%60:00}:{ms/1000%60:00},{ms%1000:000}";

    private static void Subtitles(Stream stream,FileInfo file,CommentFormat format,CancellationToken token)
    {
        using var json=format==CommentFormat.Json ? new Utf8JsonWriter(stream) : null;
        using var text=json==null ? new StreamWriter(stream,new UTF8Encoding(true),leaveOpen:true) : null;
        json?.WriteStartArray();
        if (format==CommentFormat.Ass)
        {
            text!.WriteLine("[Script Info]\nScriptType: v4.00+\nPlayResX: 1920\nPlayResY: 1080\nWrapStyle: 2\n\n[V4+ Styles]");
            text.WriteLine("Format: Name,Fontname,Fontsize,PrimaryColour,SecondaryColour,OutlineColour,BackColour,Bold,Italic,Underline,StrikeOut,ScaleX,ScaleY,Spacing,Angle,BorderStyle,Outline,Shadow,Alignment,MarginL,MarginR,MarginV,Encoding");
            text.WriteLine("Style: Chat,Microsoft YaHei,40,&H10FFFFFF,&H10FFFFFF,&H60000000,&H80000000,0,0,0,0,100,100,0,0,1,2,0,7,0,0,0,1\n\n[Events]");
            text.WriteLine("Format: Layer,Start,End,Style,Name,MarginL,MarginR,MarginV,Effect,Text");
        }
        int i=0;
        foreach (var (ms,body) in CommentArchive.Read(file))
        {
            token.ThrowIfCancellationRequested();
            i++;
            switch (format)
            {
                case CommentFormat.Json:
                    json!.WriteStartObject();
                    json.WriteNumber("ms",ms);
                    json.WriteString("text",body);
                    json.WriteEndObject();
                    if (json.BytesPending>32768) json.Flush();
                    break;
                case CommentFormat.Ass:
                    var safe=body.Replace('{','｛').Replace('}','｝').Replace('\\','＼');
                    int y=24+(i-1)%12*54;
                    text!.WriteLine($@"Dialogue: 0,{Time(ms,true)},{Time(ms+8000,true)},Chat,,0,0,0,,{{\move(1920,{y},-{Math.Max(200,44*safe.Length)},{y})}}{safe}");
                    break;
                case CommentFormat.Srt:
                    text!.WriteLine($"{i}\r\n{Time(ms)} --> {Time(ms+3000)}\r\n{body.Replace('<','＜').Replace('>','＞')}\r\n");
                    break;
                case CommentFormat.Txt: text!.WriteLine($"[{Time(ms).Replace(',','.')}] {body}"); break;
            }
        }
        if (i==0) throw new InvalidDataException();
        json?.WriteEndArray();
    }
}
