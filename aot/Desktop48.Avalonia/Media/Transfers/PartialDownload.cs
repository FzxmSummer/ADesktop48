using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Desktop48.Media;

// No open handle while paused. Never truncate or remove a replacement at the
// same path. Open without following a final symlink and delete by verified handle.
internal sealed class PartialDownload
{
    private const uint GenericWrite = 0x40000000, Delete = 0x10000, ReadAttributes = 0x80;
    private const uint OpenExisting = 3, OpenReparsePoint = 0x200000, Overlapped = 0x40000000;
    [StructLayout(LayoutKind.Sequential)]
    private struct Info
    {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        internal uint Volume, SizeHi, SizeLo, Links, IdHi, IdLo;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle Open(string path, uint access, uint share, IntPtr security, uint mode, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out Info info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int type, ref int data, int size);

    private readonly Info _identity;
    public string Path { get; }
    public long Length { get; set; }

    internal static string NewPath(string folder) =>
        System.IO.Path.Combine(System.IO.Path.GetFullPath(folder), $".d48-{Guid.NewGuid():N}.part");

    public PartialDownload(string folder)
    {
        Path = NewPath(folder);
        using var created = File.OpenHandle(Path, FileMode.CreateNew, FileAccess.Write);
        if (!GetFileInformationByHandle(created, out _identity)) throw new IOException();
    }

    private bool SameFile(SafeFileHandle handle, bool checkSize)
    {
        if (!GetFileInformationByHandle(handle, out var info)) throw new IOException();
        return (info.Attributes & (uint)FileAttributes.ReparsePoint) == 0 && info.Links == 1 &&
            info.Volume == _identity.Volume && info.IdHi == _identity.IdHi && info.IdLo == _identity.IdLo &&
            info.Created.dwHighDateTime == _identity.Created.dwHighDateTime &&
            info.Created.dwLowDateTime == _identity.Created.dwLowDateTime &&
            (!checkSize || (((long)info.SizeHi << 32) | info.SizeLo) == Length);
    }

    public FileStream Writer(bool append)
    {
        var handle = Open(Path, GenericWrite | ReadAttributes, 1, 0, OpenExisting, OpenReparsePoint | Overlapped, 0);
        try
        {
            if (handle.IsInvalid || !SameFile(handle, true)) throw new InvalidDataException("临时文件已更改，请删除任务后重试。");
            if (!append && Length != 0) { RandomAccess.SetLength(handle, 0); Length = 0; }
            return new FileStream(handle, FileAccess.Write, 1, true) { Position = Length };
        }
        catch { handle.Dispose(); throw; }
    }

    public bool TryDelete()
    {
        try
        {
            using var handle = Open(Path, Delete | ReadAttributes, 0, 0, OpenExisting, OpenReparsePoint, 0);
            if (handle.IsInvalid) return Marshal.GetLastWin32Error() is 2 or 3;
            if (!SameFile(handle, false)) return true; // No longer ours.
            int delete = 1;
            return SetFileInformationByHandle(handle, 4 /* FileDispositionInfo */, ref delete, sizeof(int));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }
}
