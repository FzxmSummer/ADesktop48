using System.Runtime.InteropServices;
using System.Text.Json;
using Desktop48.Media;
using Microsoft.Win32.SafeHandles;

namespace Desktop48;

internal enum RenameStatus { Success, Invalid, Exists, Changed, Failed, MetadataError }

internal sealed partial class ResourceRecycle
{
    // Rename the pinned file, never whatever happens to occupy its old path later.
    // FILE_RENAME_INFO has a pointer-sized RootDirectory. ReplaceIfExists stays false.
    [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
    private static extern unsafe bool SetFileInformationByHandle(SafeFileHandle file, int type, byte* buffer, uint size);

    private unsafe bool RenamePinned(string path)
    {
        int lengthOffset=2*IntPtr.Size;
        int offset=lengthOffset+sizeof(uint);
        int bytes=path.Length*sizeof(char);
        Span<byte> buffer=stackalloc byte[offset+bytes+sizeof(char)];
        buffer.Clear();
        BitConverter.TryWriteBytes(buffer[lengthOffset..],bytes);
        MemoryMarshal.AsBytes(path.AsSpan()).CopyTo(buffer[offset..]);
        fixed (byte* data=buffer)
            return SetFileInformationByHandle(guard!,3,data,(uint)buffer.Length);
    }

    internal static RenameStatus Rename(RecycleTarget expected,string name,out RecycleTarget? updated)
    {
        updated=null;
        var source=expected.File;
        string path=source.FileName;
        string ext=Path.GetExtension(path);
        name=name.Trim();
        var device=name.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (name.Length==0 || name.EndsWith('.') || name.Length+ext.Length>255 ||
            name.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
            name.Any(ch=>char.GetUnicodeCategory(ch)==System.Globalization.UnicodeCategory.Format) ||
            device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            device.Length==4 && (device.StartsWith("COM") || device.StartsWith("LPT")) && "0123456789¹²³".Contains(device[3]))
            return RenameStatus.Invalid;
        string destination=Path.Combine(Path.GetDirectoryName(path)!,name+ext);
        if (destination.Length>=260 || !DownloadIndex.Local(destination)) return RenameStatus.Invalid;
        if (destination==path) return RenameStatus.Invalid;
        using var operation=new ResourceRecycle();
        if (operation.Pin(source,rename:true)!=expected) return RenameStatus.Changed;
        var next=expected with { File=source with { FileName=destination } };
        var status=DownloadIndex.Rename(source,destination,operation.RenamePinned);
        if (status is RenameStatus.Success or RenameStatus.MetadataError) updated=next;
        return status;
    }
}

internal static partial class DownloadIndex
{
    internal static RenameStatus Rename(SavedMedia file,string destination,Func<string,bool> rename)
    {
        lock (Sync)
        {
            string source=file.FileName;
            string tmp=Index+"."+Guid.NewGuid().ToString("N")+".tmp";
            string from=CommentArchive.Address(source), to=CommentArchive.Address(destination);
            bool moved=false, archived=false;
            try
            {
                if (!source.Equals(destination,StringComparison.OrdinalIgnoreCase) &&
                    (File.Exists(destination) || Directory.Exists(destination))) return RenameStatus.Exists;
                bool comments=file.Kind!=FileKind.Photo && CommentArchive.Available(new FileInfo(source));
                if (file.HasComments && !comments) return RenameStatus.Changed;
                if (file.Kind!=FileKind.Photo && from!=to && File.Exists(to)) return RenameStatus.Exists;

                // Stage the new index before changing the file. Preserve other files' overrides,
                // malformed lines and individually registered files outside scanned folders.
                using (var writer=new StreamWriter(new FileStream(tmp,FileMode.CreateNew,FileAccess.Write)))
                {
                    if (File.Exists(Index))
                        foreach (var line in File.ReadLines(Index))
                        {
                            if (Parse(line) is { } row && (row.FileName.Equals(source,StringComparison.OrdinalIgnoreCase) ||
                                row.FileName.Equals(destination,StringComparison.OrdinalIgnoreCase))) continue;
                            writer.WriteLine(line);
                        }
                    writer.WriteLine(JsonSerializer.Serialize(new SavedLocation(destination,file.Member),LocationJson.Default.SavedLocation));
                }
                if (!rename(destination)) return File.Exists(destination) ? RenameStatus.Exists : RenameStatus.Failed;
                moved=true;
                if (comments && from!=to) { File.Move(from,to); archived=true; }
                File.Move(tmp,Index,true);
                return RenameStatus.Success;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if (!moved) return RenameStatus.Failed;
                if (!rename(source)) return RenameStatus.MetadataError;
                if (archived) File.Move(to,from);
                return RenameStatus.Failed;
            }
            finally
            {
                try { File.Delete(tmp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
    }
}
