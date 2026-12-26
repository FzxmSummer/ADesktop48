using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace Desktop48;

// Windows 8+ IFileOperation, with source-generated COM bindings for Native AOT.
// SHFileOperation/FOF_ALLOWUNDO can fall back to a permanent delete and must not be used here.
internal static class WindowsRecycleBin
{
    private const uint RecycleOnDelete = 0x00080000, AddUndoRecord = 0x20000000,
        EarlyFailure = 0x00100000, NoCopyHooks = 0x00800000, NoUi = 0x614,
        NoRecursion = 0x1000, NoConnectedElements = 0x2000;
    private static readonly StrategyBasedComWrappers Wrappers = new();
    private static readonly Guid ClassId = new("3ad05575-8857-4850-9277-11b85bdb8e09");
    private static readonly Guid OperationId = typeof(IRecycleOperation).GUID, ItemId = typeof(IRecycleItem).GUID;
    private const uint OperationFlags = RecycleOnDelete | AddUndoRecord | EarlyFailure | NoCopyHooks | NoUi |
        NoRecursion | NoConnectedElements;

    internal static bool Move(string path, Func<string?, bool> authorize)
    {
        if (StartupProbe.Active || !OperatingSystem.IsWindowsVersionAtLeast(6, 2) || CoInitializeEx(0, 2) < 0)
            return false;
        nint operation = 0, item = 0;
        ComObject? wrapper = null;
        try
        {
            if (CoCreateInstance(in ClassId, 0, 1, in OperationId, out operation) < 0 ||
                SHCreateItemFromParsingName(path, 0, in ItemId, out item) < 0) return false;

            wrapper = Wrap(operation);
            var files = (IRecycleOperation)(object)wrapper;
            var sink = new RecycleSink(authorize);
            files.SetOperationFlags(OperationFlags);
            files.DeleteItem(item, sink);
            files.PerformOperations();
            return files.GetAnyOperationsAborted() == 0 && sink.Recycled;
        }
        finally
        {
            wrapper?.FinalRelease();
            if (item != 0) Marshal.Release(item);
            if (operation != 0) Marshal.Release(operation);
            CoUninitialize();
        }
    }

    // Exercise the AOT COM wrappers against a generated fixture. The operation
    // stays empty, has no file attached and is never executed.
    internal static bool CheckBindings(string path)
    {
        if (!StartupProbe.Active || !DownloadIndex.Local(path) || CoInitializeEx(0, 2) < 0) return false;
        nint operation = 0, item = 0;
        ComObject? wrapper = null;
        try
        {
            if (CoCreateInstance(in ClassId, 0, 1, in OperationId, out operation) < 0 ||
                SHCreateItemFromParsingName(path, 0, in ItemId, out item) < 0) return false;
            wrapper = Wrap(operation);
            var files = (IRecycleOperation)(object)wrapper;
            files.SetOperationFlags(OperationFlags);
            var sink = new RecycleSink(actual => string.Equals(actual,path,StringComparison.OrdinalIgnoreCase));
            files.Advise(sink, out uint cookie);
            files.Unadvise(cookie);
            return sink.PreDeleteItem(0x80,item) == 0 && sink.PreDeleteItem(0x80,item) < 0 &&
                sink.PostDeleteItem(0x80,item,0,0) == 0 && !sink.Recycled;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException) { return false; }
        finally
        {
            wrapper?.FinalRelease();
            if (item != 0) Marshal.Release(item);
            if (operation != 0) Marshal.Release(operation);
            CoUninitialize();
        }
    }

    private static ComObject Wrap(nint ptr) =>
        (ComObject)Wrappers.GetOrCreateObjectForComInstance(ptr, CreateObjectFlags.UniqueInstance);

    internal static string? ItemPath(nint ptr)
    {
        if (ptr == 0) return null;
        var wrapper = Wrap(ptr);
        nint text = 0;
        try
        {
            text = ((IRecycleItem)(object)wrapper).GetDisplayName(0x80058000); // SIGDN_FILESYSPATH
            return Marshal.PtrToStringUni(text);
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
            wrapper.FinalRelease();
        }
    }

    [DllImport("ole32.dll")] private static extern int CoInitializeEx(nint reserved, uint apartment);
    [DllImport("ole32.dll")] private static extern void CoUninitialize();
    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid clsid, nint outer, uint context,
        in Guid iid, out nint instance);
    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHCreateItemFromParsingName(string path, nint context, in Guid iid, out nint item);
}

// Keep SDK vtable order. Only methods through the last method used are required.
// Generated outbound calls translate failed HRESULTs to exceptions.
[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
internal partial interface IRecycleItem
{
    void BindToHandler(nint context, in Guid handler, in Guid iid, out nint result);
    void GetParent(out nint parent);
    nint GetDisplayName(uint mode);
}

[GeneratedComInterface(Options = ComInterfaceOptions.ComObjectWrapper)]
[Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
internal partial interface IRecycleOperation
{
    void Advise(IRecycleSink sink, out uint cookie);
    void Unadvise(uint cookie);
    void SetOperationFlags(uint flags);
    void SetProgressMessage(nint message);
    void SetProgressDialog(nint dialog);
    void SetProperties(nint properties);
    void SetOwnerWindow(nint window);
    void ApplyPropertiesToItem(nint item);
    void ApplyPropertiesToItems(nint items);
    void RenameItem(nint item, nint name, nint sink);
    void RenameItems(nint items, nint name);
    void MoveItem(nint item, nint destination, nint name, nint sink);
    void MoveItems(nint items, nint destination);
    void CopyItem(nint item, nint destination, nint name, nint sink);
    void CopyItems(nint items, nint destination);
    void DeleteItem(nint item, IRecycleSink sink);
    void DeleteItems(nint items);
    void NewItem(nint destination, uint attributes, nint name, nint template, nint sink);
    void PerformOperations();
    int GetAnyOperationsAborted();
}

[GeneratedComInterface(Options = ComInterfaceOptions.ManagedObjectWrapper)]
[Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
internal partial interface IRecycleSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
    [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint created);
    [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint name);
    [PreserveSig] int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created);
    [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint name);
    [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created);
    [PreserveSig] int PreDeleteItem(uint flags, nint item);
    [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);
    [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);
    [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created);
    [PreserveSig] int UpdateProgress(uint total, uint completed);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}

[GeneratedComClass]
internal sealed partial class RecycleSink(Func<string?, bool> authorize) : IRecycleSink
{
    private const int Abort = unchecked((int)0x80004004); // E_ABORT cancels the whole operation
    private const uint Recycle = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE
    private int submitted;
    private bool allowed;
    internal bool Recycled { get; private set; }

    public int PreDeleteItem(uint flags, nint item)
    {
        // A subsequent delete (including a fallback when recycling fails) is never authorized.
        if (Interlocked.Exchange(ref submitted, 1) != 0 || (flags & Recycle) == 0) return Abort;
        try
        {
            allowed = authorize(WindowsRecycleBin.ItemPath(item));
            return allowed ? 0 : Abort;
        }
        catch (Exception) { return Abort; }
    }

    public int PostDeleteItem(uint flags, nint item, int result, nint created)
    {
        Recycled = allowed && result >= 0 && created != 0;
        return 0;
    }

    public int StartOperations() => 0;
    public int FinishOperations(int result) => 0;
    public int PreRenameItem(uint flags, nint item, nint name) => Abort;
    public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => Abort;
    public int PreMoveItem(uint flags, nint item, nint folder, nint name) => Abort;
    public int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created) => Abort;
    public int PreCopyItem(uint flags, nint item, nint folder, nint name) => Abort;
    public int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created) => Abort;
    public int PreNewItem(uint flags, nint folder, nint name) => Abort;
    public int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created) => Abort;
    public int UpdateProgress(uint total, uint completed) => 0;
    public int ResetTimer() => 0;
    public int PauseTimer() => 0;
    public int ResumeTimer() => 0;
}
