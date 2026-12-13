using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace AegisSync.Infrastructure;

// Runs the shell removal without UI and reads the shell's actual disposal result.
[SupportedOSPlatform("windows")]
internal static class WindowsRecycleBin
{
    private const uint Silent = 0x0004;
    private const uint NoConfirmation = 0x0010;
    private const uint AllowUndo = 0x0040;
    private const uint NoErrorUi = 0x0400;
    private const uint RecycleOnDelete = 0x00080000;
    private const uint StopOnError = 0x00100000;
    private const uint NoCopyHooks = 0x00800000;
    private static readonly Guid FileOperationClass = new("3AD05575-8857-4850-9277-11B85BDB8E09");

    public static MirrorFileDisposition? TryRemove(string path)
    {
        var root = Path.GetPathRoot(path)!;
        if (root.StartsWith(@"\\", StringComparison.Ordinal) || new DriveInfo(root).DriveType == DriveType.Network)
            return null;

        MirrorFileDisposition? disposition = null;
        Exception? error = null;
        var worker = new Thread(() =>
        {
            try { disposition = RemoveInShell(path); }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true, Name = "AegisSync Recycle Bin" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        worker.Join();
        if (error is not null)
            throw new IOException($"The Recycle Bin operation failed for '{path}'.", error);
        return disposition;
    }

    // The per-item callback distinguishes a recycled shell item from a successful permanent deletion.
    private static MirrorFileDisposition? RemoveInShell(string path)
    {
        IFileOperation? operation = null;
        IShellItem? item = null;
        try
        {
            var shellType = Type.GetTypeFromCLSID(FileOperationClass, throwOnError: true)!;
            operation = (IFileOperation)Activator.CreateInstance(shellType)!;
            operation.SetOperationFlags(Silent | NoConfirmation | AllowUndo | NoErrorUi | RecycleOnDelete | StopOnError | NoCopyHooks);
            var itemId = typeof(IShellItem).GUID;
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, in itemId, out item));
            var sink = new RemovalObserver();
            operation.DeleteItem(item!, sink);
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out var aborted);
            if (sink.Disposition is { } disposition)
                return disposition;
            if (sink.Result is < 0 and var failure)
                Marshal.ThrowExceptionForHR(failure);
            throw new IOException(aborted
                ? "The shell stopped before removing the file."
                : "The shell did not return a verified removal outcome.");
        }
        catch (Exception ex) when (ex.HResult is
            unchecked((int)0x80040154) or // class not registered
            unchecked((int)0x80004001) or // not implemented
            unchecked((int)0x80070032) or // operation not supported
            unchecked((int)0x8007007B) or // name unsupported by the shell
            unchecked((int)0x800700CE) or // name too long for the shell
            unchecked((int)0x80270036) or // COPYENGINE_E_RECYCLE_FORCE_NUKE
            unchecked((int)0x80270037) or // COPYENGINE_E_RECYCLE_SIZE_TOO_BIG
            unchecked((int)0x80270038) or // COPYENGINE_E_RECYCLE_PATH_TOO_LONG
            unchecked((int)0x8027003A))   // COPYENGINE_E_RECYCLE_BIN_NOT_FOUND
        {
            return null;
        }
        finally
        {
            if (item is not null)
                Marshal.ReleaseComObject(item);
            if (operation is not null)
                Marshal.ReleaseComObject(operation);
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHCreateItemFromParsingName(
        string path, IntPtr bindContext, in Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItem? item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem;

    // The declarations retain the native interface's vtable order, including slots unused here.
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        void Advise(IntPtr observer, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage(IntPtr message);
        void SetProgressDialog(IntPtr dialog);
        void SetProperties(IntPtr values);
        void SetOwnerWindow(IntPtr owner);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, IntPtr name, IntPtr observer);
        void RenameItems(IntPtr items, IntPtr name);
        void MoveItem(IntPtr item, IntPtr folder, IntPtr name, IntPtr observer);
        void MoveItems(IntPtr items, IntPtr folder);
        void CopyItem(IntPtr item, IntPtr folder, IntPtr name, IntPtr observer);
        void CopyItems(IntPtr items, IntPtr folder);
        void DeleteItem(IShellItem item, IFileOperationProgressSink observer);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr folder, uint attributes, IntPtr name, IntPtr template, IntPtr observer);
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
    {
        void StartOperations();
        void FinishOperations(int result);
        void PreRenameItem(uint flags, IntPtr item, IntPtr name);
        void PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created);
        void PreMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name);
        void PostMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr created);
        void PreCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name);
        void PostCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr created);
        void PreDeleteItem(uint flags, IntPtr item);
        void PostDeleteItem(uint flags, IntPtr item, int result, IntPtr recycled);
        void PreNewItem(uint flags, IntPtr folder, IntPtr name);
        void PostNewItem(uint flags, IntPtr folder, IntPtr name, IntPtr template, uint attributes, int result, IntPtr created);
        void UpdateProgress(uint total, uint completed);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class RemovalObserver : IFileOperationProgressSink
    {
        public MirrorFileDisposition? Disposition { get; private set; }
        public int? Result { get; private set; }

        public void PostDeleteItem(uint flags, IntPtr item, int result, IntPtr recycled)
        {
            Result = result;
            if (result == 0 || (result >= 0 && recycled != IntPtr.Zero))
                Disposition = recycled == IntPtr.Zero ? MirrorFileDisposition.PermanentlyDeleted : MirrorFileDisposition.Recycled;
        }

        public void StartOperations() { }
        public void FinishOperations(int result) { }
        public void PreRenameItem(uint flags, IntPtr item, IntPtr name) { }
        public void PostRenameItem(uint flags, IntPtr item, IntPtr name, int result, IntPtr created) { }
        public void PreMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name) { }
        public void PostMoveItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr created) { }
        public void PreCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name) { }
        public void PostCopyItem(uint flags, IntPtr item, IntPtr folder, IntPtr name, int result, IntPtr created) { }
        public void PreDeleteItem(uint flags, IntPtr item) { }
        public void PreNewItem(uint flags, IntPtr folder, IntPtr name) { }
        public void PostNewItem(uint flags, IntPtr folder, IntPtr name, IntPtr template, uint attributes, int result, IntPtr created) { }
        public void UpdateProgress(uint total, uint completed) { }
        public void ResetTimer() { }
        public void PauseTimer() { }
        public void ResumeTimer() { }
    }
}
