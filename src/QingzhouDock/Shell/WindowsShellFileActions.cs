using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

public enum ShellFileActionStatus { CutPrepared, Recycled, Missing, AccessDenied, Canceled, Unavailable, Failed, CopyPrepared, PropertiesShown }
public sealed record ShellFileActionResult(long Generation, ShellFileActionStatus Status, int? NativeError = null);

// Explicit file commands always target the source item.
public sealed class WindowsShellFileActions : IDisposable
{
    private static readonly Guid DataObjectInterface = new("0000010E-0000-0000-C000-000000000046");
    private static readonly Guid FileOperationClass = new("3AD05575-8857-4850-9277-11B85BDB8E09");
    private readonly ShellApartment apartment;
    private IDataObject? clipboardData;

    public WindowsShellFileActions() => apartment = new("Dock Shell File Actions", ReleaseClipboard);

    public Task<ShellFileActionResult> CutAsync(
        ShellSourceIdentity source, long generation, CancellationToken cancellationToken = default) =>
        RunAsync(source, generation, path => PublishClipboard(path, move: true, cancellationToken), cancellationToken);

    public Task<ShellFileActionResult> CopyAsync(
        ShellSourceIdentity source, long generation, CancellationToken cancellationToken = default) =>
        RunAsync(source, generation, path => PublishClipboard(path, move: false, cancellationToken), cancellationToken);

    public Task<ShellFileActionResult> ShowPropertiesAsync(
        ShellSourceIdentity source, nint ownerHwnd, long generation, CancellationToken cancellationToken = default) =>
        RunAsync(source, generation, path =>
        {
            var execute = new PropertyExecuteInfo
            {
                Size = (uint)Marshal.SizeOf<PropertyExecuteInfo>(), Mask = 0x0000040C,
                Owner = ownerHwnd, Verb = "properties", File = path, Show = 1
            };
            if (ShellExecuteExW(ref execute))
                return (ShellFileActionStatus.PropertiesShown, null);
            var error = Marshal.GetLastWin32Error();
            return (Failure(error), error);
        }, cancellationToken);

    public Task<ShellFileActionResult> RecycleAsync(
        ShellSourceIdentity source, nint ownerHwnd, long generation, CancellationToken cancellationToken = default) =>
        RunAsync(source, generation, path => Recycle(path, ownerHwnd, cancellationToken), cancellationToken);

    internal Task<System.Windows.DragDropEffects> TransferAsync(string folder, string[] paths, System.Windows.DragDropEffects allowed,
        System.Windows.DragDropKeyStates modifiers, System.Windows.Point screenPoint, CancellationToken cancellationToken) =>
        apartment.RunAsync(() => WindowsFolderDropTarget.Transfer(folder, paths, allowed, modifiers, screenPoint), cancellationToken);

    private async Task<ShellFileActionResult> RunAsync(ShellSourceIdentity source, long generation,
        Func<string, (ShellFileActionStatus Status, int? Error)> action, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
            return new(generation, ShellFileActionStatus.Canceled);

        try
        {
            if (source.FileSystemPath is not { } file || !Path.IsPathFullyQualified(file) ||
                Path.GetDirectoryName(file) is null)
            {
                return new(generation, ShellFileActionStatus.Unavailable);
            }

            var result = await apartment.RunAsync(() =>
            {
                _ = File.GetAttributes(file);
                cancellationToken.ThrowIfCancellationRequested();
                return action(file);
            }, cancellationToken).ConfigureAwait(false);
            return new(generation, result.Status, result.Error);
        }
        catch (OperationCanceledException)
        {
            return new(generation, ShellFileActionStatus.Canceled);
        }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            var error = ShellErrors.Win32Code(exception.HResult);
            return new(generation, Failure(error), error);
        }
    }

    private (ShellFileActionStatus, int?) PublishClipboard(string path, bool move, CancellationToken cancellationToken)
    {
        var data = CreateClipboardData(path, move);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            Marshal.ThrowExceptionForHR(OleSetClipboard(data));
        }
        catch
        {
            Marshal.ReleaseComObject(data);
            throw;
        }

        if (clipboardData is not null)
            Marshal.ReleaseComObject(clipboardData);
        clipboardData = data;
        return (move ? ShellFileActionStatus.CutPrepared : ShellFileActionStatus.CopyPrepared, null);
    }

    internal static IDataObject CreateCutData(string path) => CreateClipboardData(path, move: true);

    internal static IDataObject CreateClipboardData(string path, bool move)
    {
        nint parent = 0;
        nint full = 0;
        IDataObject? data = null;
        try
        {
            parent = ShellNative.ParsePath(Path.GetDirectoryName(path)!);
            full = ShellNative.ParsePath(path);
            nint child = ILFindLastID(full);
            Marshal.ThrowExceptionForHR(SHCreateDataObject(parent, 1, in child, 0, in DataObjectInterface, out data));
            SetDropEffect(data, move ? 2 : 1);
            return data;
        }
        catch
        {
            if (data is not null)
                Marshal.ReleaseComObject(data);
            throw;
        }
        finally
        {
            Marshal.FreeCoTaskMem(full);
            Marshal.FreeCoTaskMem(parent);
        }
    }

    private static void SetDropEffect(IDataObject data, int effect)
    {
        const uint moveable = 0x0002;
        var format = RegisterClipboardFormatW("Preferred DropEffect");
        if (format == 0)
            throw Marshal.GetExceptionForHR(Marshal.GetHRForLastWin32Error()) ?? new COMException();

        var block = GlobalAlloc(moveable, sizeof(int));
        if (block == 0)
            throw Marshal.GetExceptionForHR(Marshal.GetHRForLastWin32Error()) ?? new COMException();
        try
        {
            var pointer = GlobalLock(block);
            if (pointer == 0)
                throw Marshal.GetExceptionForHR(Marshal.GetHRForLastWin32Error()) ?? new COMException();
            try
            {
                Marshal.WriteInt32(pointer, effect);
            }
            finally
            {
                _ = GlobalUnlock(block);
            }

            var preferredEffect = new FORMATETC
            {
                cfFormat = unchecked((short)format), dwAspect = DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = TYMED.TYMED_HGLOBAL
            };
            var value = new STGMEDIUM { tymed = TYMED.TYMED_HGLOBAL, unionmember = block };
            data.SetData(ref preferredEffect, ref value, release: true);
            block = 0; // The native data object now owns this allocation.
        }
        finally
        {
            if (block != 0)
                _ = GlobalFree(block);
        }
    }

    private void ReleaseClipboard()
    {
        if (clipboardData is null)
            return;

        if (OleIsCurrentClipboard(clipboardData) == 0)
            _ = OleFlushClipboard();
        Marshal.ReleaseComObject(clipboardData);
        clipboardData = null;
    }

    private static (ShellFileActionStatus, int?) Recycle(string path, nint ownerHwnd, CancellationToken cancellationToken)
    {
        const uint silent = 0x0004;
        const uint noErrorUi = 0x0400;
        const uint singleSource = 0x2000;
        const uint warnIfPermanent = 0x4000;
        const uint recycleOnDelete = 0x00080000;
        const uint earlyFailure = 0x00100000;
        const uint recordUndo = 0x20000000;

        // The built-in Recycle Bin is a local fixed-volume operation.
        if (new DriveInfo(Path.GetPathRoot(path)!).DriveType != DriveType.Fixed)
            return (ShellFileActionStatus.Unavailable, null);

        var type = Type.GetTypeFromCLSID(FileOperationClass, throwOnError: true)!;
        var fileOperation = (IFileOperation)Activator.CreateInstance(type)!;
        object? item = null;
        try
        {
            Marshal.ThrowExceptionForHR(fileOperation.SetOperationFlags(
                recycleOnDelete | singleSource | warnIfPermanent | recordUndo | silent | noErrorUi | earlyFailure));
            if (ownerHwnd != 0)
                Marshal.ThrowExceptionForHR(fileOperation.SetOwnerWindow(ownerHwnd));
            Marshal.ThrowExceptionForHR(ShellNative.SHCreateItemFromParsingName(path, 0, ShellNative.ShellItemInterface, out item));
            var sink = new RecycleProgressSink(cancellationToken);
            Marshal.ThrowExceptionForHR(fileOperation.DeleteItem((ShellNative.IShellItem)item, sink));
            cancellationToken.ThrowIfCancellationRequested();
            var result = fileOperation.PerformOperations();
            if (sink.Rejected)
                return (cancellationToken.IsCancellationRequested ? ShellFileActionStatus.Canceled : ShellFileActionStatus.Unavailable, null);
            if (sink.Recycled)
                return (ShellFileActionStatus.Recycled, null);
            if (result < 0 || sink.NativeResult is < 0)
            {
                var error = ShellErrors.Win32Code(sink.NativeResult is < 0 ? sink.NativeResult.Value : result);
                return (Failure(error), error);
            }

            Marshal.ThrowExceptionForHR(fileOperation.GetAnyOperationsAborted(out var aborted));
            return (aborted ? ShellFileActionStatus.Canceled : ShellFileActionStatus.Unavailable, result);
        }
        finally
        {
            if (item is not null)
                Marshal.ReleaseComObject(item);
            Marshal.ReleaseComObject(fileOperation);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PropertyExecuteInfo
    {
        public uint Size, Mask;
        public nint Owner;
        public string? Verb, File, Parameters, Directory;
        public int Show;
        public nint Instance, IdList;
        public string? Class;
        public nint ClassKey;
        public uint Hotkey;
        public nint IconOrMonitor, Process;
    }

    [DllImport("shell32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteExW(ref PropertyExecuteInfo execute);

    private static ShellFileActionStatus Failure(int error)
    {
        if (ShellErrors.IsMissing(error))
            return ShellFileActionStatus.Missing;
        if (ShellErrors.IsDenied(error))
            return ShellFileActionStatus.AccessDenied;
        if (ShellErrors.IsCanceled(error))
            return ShellFileActionStatus.Canceled;
        if (ShellErrors.IsUnavailable(error))
            return ShellFileActionStatus.Unavailable;
        return ShellFileActionStatus.Failed;
    }

    public void Dispose() => apartment.Dispose();

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class RecycleProgressSink(CancellationToken cancellationToken) : IFileOperationProgressSink
    {
        public bool Rejected { get; private set; }
        public bool Recycled { get; private set; }
        public int? NativeResult { get; private set; }

        public int PreDeleteItem(uint flags, nint item)
        {
            const uint recycle = 0x80;
            Rejected = cancellationToken.IsCancellationRequested || (flags & recycle) == 0;
            return Rejected ? unchecked((int)0x80004004) : 0;
        }

        public int PostDeleteItem(uint flags, nint item, int result, nint recycled)
        {
            NativeResult = result;
            Recycled = result >= 0 && recycled != 0;
            return 0;
        }

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, nint item, nint name) => 0;
        public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => 0;
        public int PreMoveItem(uint flags, nint item, nint folder, nint name) => 0;
        public int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created) => 0;
        public int PreCopyItem(uint flags, nint item, nint folder, nint name) => 0;
        public int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created) => 0;
        public int PreNewItem(uint flags, nint folder, nint name) => 0;
        public int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created) => 0;
        public int UpdateProgress(uint total, uint finished) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }

    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperation
    {
        [PreserveSig] int Advise(nint sink, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOperationFlags(uint flags);
        [PreserveSig] int SetProgressMessage(nint message);
        [PreserveSig] int SetProgressDialog(nint dialog);
        [PreserveSig] int SetProperties(nint properties);
        [PreserveSig] int SetOwnerWindow(nint owner);
        [PreserveSig] int ApplyPropertiesToItem(nint item);
        [PreserveSig] int ApplyPropertiesToItems(nint items);
        [PreserveSig] int RenameItem(nint item, nint name, nint sink);
        [PreserveSig] int RenameItems(nint items, nint name);
        [PreserveSig] int MoveItem(nint item, nint folder, nint name, nint sink);
        [PreserveSig] int MoveItems(nint items, nint folder);
        [PreserveSig] int CopyItem(nint item, nint folder, nint name, nint sink);
        [PreserveSig] int CopyItems(nint items, nint folder);
        [PreserveSig] int DeleteItem(ShellNative.IShellItem item, IFileOperationProgressSink sink);
        [PreserveSig] int DeleteItems(nint items);
        [PreserveSig] int NewItem(nint folder, uint attributes, nint name, nint template, nint sink);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }

    [ComImport, Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileOperationProgressSink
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
        [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint recycled);
        [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);
        [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created);
        [PreserveSig] int UpdateProgress(uint total, uint finished);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern nint ILFindLastID(nint pidl);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHCreateDataObject(nint parent, uint count, in nint children, nint inner, in Guid iid,
        [MarshalAs(UnmanagedType.Interface)] out IDataObject result);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleSetClipboard(IDataObject data);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleIsCurrentClipboard(IDataObject data);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int OleFlushClipboard();

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint RegisterClipboardFormatW(string format);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GlobalAlloc(uint flags, nuint bytes);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint GlobalLock(nint block);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GlobalFree(nint block);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(nint block);
}
