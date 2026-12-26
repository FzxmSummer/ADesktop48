using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Desktop48;

internal enum RecycleResult { Recycled, IndexError, Unavailable, Changed, Failed }
internal sealed record RecycleTarget(SavedMedia File, uint Volume, ulong FileId, ulong Created, ulong Written);

// A path alone is not an identity. Take the first snapshot before enabling Confirm,
// then re-open the chain from the root, holding each directory through the Shell call.
internal sealed class ResourceRecycle : IDisposable
{
    private const FileAttributes Unsafe = FileAttributes.System | FileAttributes.Hidden | FileAttributes.ReparsePoint |
        FileAttributes.Offline | FileAttributes.Device;
    private const uint Read = 0x80000000, ListDirectory = 1, OpenExisting = 3,
        OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private readonly List<SafeFileHandle> directories = [];
    private SafeFileHandle? guard, original;

    internal static RecycleTarget? CaptureDownload(string path, long bytes)
    {
        try
        {
            if (DownloadIndex.Classify(path) is not { } kind) return null;
            return Inspect(new SavedMedia(Path.GetFullPath(path), kind, "", bytes, File.GetLastWriteTime(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    internal static RecycleTarget? Inspect(SavedMedia file)
    {
        using var operation = new ResourceRecycle();
        return operation.Pin(file);
    }

    private RecycleTarget? Pin(SavedMedia file)
    {
        try
        {
            string path = file.FileName;
            if (!DownloadIndex.Local(path) || DownloadIndex.Classify(path) != file.Kind ||
                path != Path.GetFullPath(path) || path.Length >= 260 ||
                path.Any(ch => char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format) ||
                path.AsSpan(3).IndexOfAny(Path.GetInvalidPathChars()) >= 0) return null;
            var drive = new DriveInfo(path[..3]);
            if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS") return null;

            string parent = path[..3];
            string[] parts = path[3..].Split('\\');
            foreach (string part in parts)
            {
                if (part.Length == 0 || part[^1] is '.' or ' ' || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) return null;
                var directory = CreateFileW(parent, ListDirectory, FileShare.Read, 0, OpenExisting,
                    OpenReparsePoint | BackupSemantics, 0);
                directories.Add(directory);
                if (directory.IsInvalid || !GetFileInformationByHandle(directory, out var info) ||
                    (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                    return null;
                parent = Path.Combine(parent, part);
            }
            // Deny renames and writes until PreDeleteItem validates the actual Shell item.
            guard = Open(path, FileShare.Read);
            return Identify(guard, file);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
    }

    private static SafeFileHandle Open(string path, FileShare share) =>
        CreateFileW(path, Read, share, 0, OpenExisting, OpenReparsePoint, 0);

    private static RecycleTarget? Identify(SafeFileHandle handle, SavedMedia file)
    {
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info) || info.LinkCount != 1 ||
            (info.Attributes & (Unsafe | FileAttributes.Directory | FileAttributes.ReadOnly)) != 0 ||
            info.Length != (ulong)file.Bytes || info.Id == 0 || DateTime.FromFileTime((long)info.Written) != file.Date)
            return null;
        var name = new char[512];
        uint length = GetFinalPathNameByHandleW(handle, name, (uint)name.Length, 0);
        if (length == 0 || length >= name.Length ||
            !new string(name, 0, (int)length).Equals(@"\\?\" + file.FileName, StringComparison.OrdinalIgnoreCase))
            return null;
        return new(file, info.Volume, info.Id, info.Created, info.Written);
    }

    // The Shell must be able to move this file. Keep a handle to the original
    // (preventing writes and file-ID reuse) and release only the rename guard.
    private bool Authorize(RecycleTarget target, string? actualPath)
    {
        if (guard == null || !target.File.FileName.Equals(actualPath, StringComparison.OrdinalIgnoreCase)) return false;
        original = Open(target.File.FileName, FileShare.Read | FileShare.Delete);
        if (Identify(original, target.File) != target) return false;
        guard.Dispose();
        guard = null;
        return true;
    }

    internal static Task<RecycleResult> RunAsync(RecycleTarget target, Func<string, bool>? simulate = null)
    {
        // Never let a probe reach the real Shell or inject a callback in normal use.
        if (StartupProbe.Active != (simulate != null)) return Task.FromResult(RecycleResult.Unavailable);
        var task = new TaskCompletionSource<RecycleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try { task.TrySetResult(Run(target, simulate)); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { task.TrySetResult(RecycleResult.Failed); }
        }) { IsBackground = true, Name = "Desktop48 recycle" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return task.Task;
    }

    private static RecycleResult Run(RecycleTarget target, Func<string, bool>? simulate)
    {
        string path = target.File.FileName;
        using (var operation = new ResourceRecycle())
        {
            if (operation.Pin(target.File) != target) return RecycleResult.Changed;
            bool moved = simulate == null
                ? WindowsRecycleBin.Move(path, current => operation.Authorize(target, current))
                : operation.Authorize(target, path) && simulate(path);
            if (!moved || operation.original == null || Identify(operation.original, target.File) == target)
                return RecycleResult.Failed;
        }
        // An individually saved photo can share a directory with downloads.jsonl.
        // Drop all directory guards before atomically replacing our own index.
        return DownloadIndex.Forget(path) ? RecycleResult.Recycled : RecycleResult.IndexError;
    }

    public void Dispose()
    {
        guard?.Dispose();
        original?.Dispose();
        foreach (var directory in directories) directory.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInfoByHandle
    {
        public FileAttributes Attributes;
        public uint CreatedLow, CreatedHigh, AccessedLow, AccessedHigh, WrittenLow, WrittenHigh;
        public uint Volume, SizeHigh, SizeLow, LinkCount, IdHigh, IdLow;
        public readonly ulong Created => ((ulong)CreatedHigh << 32) | CreatedLow;
        public readonly ulong Written => ((ulong)WrittenHigh << 32) | WrittenLow;
        public readonly ulong Length => ((ulong)SizeHigh << 32) | SizeLow;
        public readonly ulong Id => ((ulong)IdHigh << 32) | IdLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint access, FileShare share, nint security,
        uint mode, uint flags, nint template);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInfoByHandle info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint count, uint flags);
}
