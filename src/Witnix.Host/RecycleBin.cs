using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using Microsoft.Win32;

namespace Witnix.Host;

/// Where deleted recordings go.
interface IRecycleBin
{
    /// False when Windows would delete the folder for good instead (no bin there, or too big).
    bool CanRecycle(string directory);

    /// Moves the folder, as one item, to the bin. False when the shell would not be able to: then
    /// nothing has changed. Throws IOException when it fails (a file in use).
    bool Recycle(string directory);
}

/// No bin: every delete has to be confirmed as a permanent one.
sealed class NoRecycleBin : IRecycleBin
{
    public bool CanRecycle(string directory) => false;
    public bool Recycle(string directory) => false;
}

readonly record struct BinLimit(long MaxBytes, bool NukeOnDelete);

sealed partial class WindowsRecycleBin(Func<string, BinLimit?>? limitOf = null) : IRecycleBin
{
    // the shell does not tell beforehand about an item over the bin's quota: it just deletes it
    public bool CanRecycle(string directory) =>
        (limitOf ?? LimitOf)(directory) is { NukeOnDelete: false } limit
        // on disk it takes more than the files' lengths, and past the quota it is gone: keep a margin
        && new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length + PerFile) <= limit.MaxBytes / 100 * 95;

    const long PerFile = 1 << 20;

    public bool Recycle(string directory) => Shell(directory, flags => (flags & RecycleIfPossible) != 0);

    /// The volume's Recycle Bin settings; null for a network drive or a volume that has none.
    internal static unsafe BinLimit? LimitOf(string directory)
    {
        const int length = 260;
        var mount = stackalloc char[length];
        var volume = stackalloc char[length];
        if (!GetVolumePathName(Path.GetFullPath(directory), mount, length)
            || !GetVolumeNameForVolumeMountPoint(new string(mount), volume, length)) return null;
        var name = new string(volume); // \\?\Volume{guid}\
        var start = name.IndexOf('{');
        if (start < 0) return null;
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Explorer\BitBucket\Volume\" + name[start..].TrimEnd('\\'));
        return key?.GetValue("MaxCapacity") is int megabytes
            ? new BinLimit((long)(uint)megabytes << 20, key.GetValue("NukeOnDelete") is int nuke && nuke != 0)
            : null;
    }

    const uint RecycleIfPossible = 0x80; // TSF_DELETE_RECYCLE_IF_POSSIBLE

    // silent, no confirmation, no error window, warn before a permanent delete, recycle, stop at the first failure
    const uint Flags = 0x0004 | 0x0010 | 0x0400 | 0x4000 | 0x00080000 | 0x00100000;

    /// Asks the shell to delete the folder; `allow` sees how it would (TRANSFER_SOURCE_FLAGS) and
    /// can refuse, which leaves everything as it was and returns false.
    internal static bool Shell(string directory, Func<uint, bool> allow)
    {
        Exception? failed = null;
        var recycled = false;
        var thread = new Thread(() => // the shell's file operations need a single-threaded apartment
        {
            try { recycled = Delete(Path.GetFullPath(directory), allow); }
            catch (Exception e) { failed = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return failed is null ? recycled : throw new IOException(failed.Message, failed);
    }

    static bool Delete(string directory, Func<uint, bool> allow)
    {
        Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(directory, 0, typeof(IShellItem).GUID, out var item));
        Marshal.ThrowExceptionForHR(CoCreateInstance(new Guid("3ad05575-8857-4850-9277-11b85bdb8e09"), 0, 1, typeof(IFileOperation).GUID, out var operation));
        var sink = new Sink(allow);
        operation.SetOperationFlags(Flags);
        operation.Advise(sink, out var cookie);
        operation.DeleteItem(item!, 0);
        var performed = operation.PerformOperations();
        operation.Unadvise(cookie);
        if (sink.Refused) return false;
        var hr = sink.Result is { } r && r < 0 ? r : performed;
        if (hr < 0 || Directory.Exists(directory))
            throw new IOException($"It could not be moved to the Recycle Bin; is a file open in another program? (0x{hr:X8})");
        return true;
    }

    [GeneratedComClass]
    internal sealed partial class Sink(Func<uint, bool> allow) : IProgressSink
    {
        public bool Refused { get; private set; }
        public int? Result { get; private set; }

        public int PreDeleteItem(uint flags, nint item)
        {
            if (allow(flags)) return 0;
            Refused = true;
            return unchecked((int)0x80004004); // E_ABORT
        }

        public int PostDeleteItem(uint flags, nint item, int hr, nint newlyCreated)
        {
            Result = hr;
            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int hr) => 0;
        public int PreRenameItem(uint flags, nint item, nint name) => 0;
        public int PostRenameItem(uint flags, nint item, nint name, int hr, nint newItem) => 0;
        public int PreMoveItem(uint flags, nint item, nint destination, nint name) => 0;
        public int PostMoveItem(uint flags, nint item, nint destination, nint name, int hr, nint newItem) => 0;
        public int PreCopyItem(uint flags, nint item, nint destination, nint name) => 0;
        public int PostCopyItem(uint flags, nint item, nint destination, nint name, int hr, nint newItem) => 0;
        public int PreNewItem(uint flags, nint destination, nint name) => 0;
        public int PostNewItem(uint flags, nint destination, nint name, nint template, uint attributes, int hr, nint newItem) => 0;
        public int UpdateProgress(uint total, uint soFar) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [GeneratedComInterface, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe")]
    internal partial interface IShellItem;

    // only the vtable order matters; the methods not called take nint
    [GeneratedComInterface, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8")]
    internal partial interface IFileOperation
    {
        void Advise(IProgressSink sink, out uint cookie);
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
        void DeleteItem(IShellItem item, nint sink);
        void DeleteItems(nint items);
        void NewItem(nint destination, uint attributes, nint name, nint template, nint sink);
        [PreserveSig] int PerformOperations();
    }

    [GeneratedComInterface, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2")]
    internal partial interface IProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hr);
        [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
        [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int hr, nint newItem);
        [PreserveSig] int PreMoveItem(uint flags, nint item, nint destination, nint name);
        [PreserveSig] int PostMoveItem(uint flags, nint item, nint destination, nint name, int hr, nint newItem);
        [PreserveSig] int PreCopyItem(uint flags, nint item, nint destination, nint name);
        [PreserveSig] int PostCopyItem(uint flags, nint item, nint destination, nint name, int hr, nint newItem);
        [PreserveSig] int PreDeleteItem(uint flags, nint item);
        [PreserveSig] int PostDeleteItem(uint flags, nint item, int hr, nint newlyCreated);
        [PreserveSig] int PreNewItem(uint flags, nint destination, nint name);
        [PreserveSig] int PostNewItem(uint flags, nint destination, nint name, nint template, uint attributes, int hr, nint newItem);
        [PreserveSig] int UpdateProgress(uint total, uint soFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [LibraryImport("shell32", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint bindContext, in Guid riid, out IShellItem? item);

    [LibraryImport("ole32")]
    private static partial int CoCreateInstance(in Guid clsid, nint outer, uint context, in Guid iid, out IFileOperation operation);

    [LibraryImport("kernel32", EntryPoint = "GetVolumePathNameW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumePathName(string path, char* mount, int length);

    [LibraryImport("kernel32", EntryPoint = "GetVolumeNameForVolumeMountPointW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetVolumeNameForVolumeMountPoint(string mount, char* volume, int length);
}
