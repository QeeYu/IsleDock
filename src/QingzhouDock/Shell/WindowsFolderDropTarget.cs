using System.Runtime.InteropServices;
using System.Windows;
using IDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace QingzhouDock.Shell;

internal sealed class WindowsFolderDropTarget : IDisposable
{
    private static readonly Guid ShellUiHandler = new("3981E225-F559-11D3-8E3A-00C04F6837D5");
    private readonly IDropTarget target;
    private bool entered;

    private WindowsFolderDropTarget(IDropTarget target) => this.target = target;

    internal static DragDropEffects Transfer(string destination, string[] paths, DragDropEffects allowed, DragDropKeyStates modifiers, Point screenPoint)
    {
        using var drop = TryOpen(destination);
        if (drop is null)
            return DragDropEffects.None;

        var data = new DataObject(DataFormats.FileDrop, paths);
        if (drop.Enter(data, modifiers | DragDropKeyStates.LeftMouseButton, screenPoint, allowed) == DragDropEffects.None)
            return DragDropEffects.None;

        return drop.Drop(data, modifiers, screenPoint, allowed);
    }

    internal static WindowsFolderDropTarget? TryOpen(string path)
    {
        object? item = null;
        try
        {
            if (ShellNative.SHCreateItemFromParsingName(path, 0, ShellNative.ShellItemInterface, out item) < 0 ||
                item is not ShellNative.IShellItem folder ||
                folder.BindToHandler(0, ShellUiHandler, typeof(IDropTarget).GUID, out var handler) < 0)
                return null;
            if (handler is IDropTarget drop)
                return new(drop);
            if (handler is not null)
                Marshal.ReleaseComObject(handler);
            return null;
        }
        finally
        {
            if (item is not null)
                Marshal.ReleaseComObject(item);
        }
    }

    internal DragDropEffects Enter(IDataObject data, DragDropKeyStates keys, Point screenPoint, DragDropEffects allowed)
    {
        var effect = unchecked((uint)allowed);
        entered = target.DragEnter(data, (uint)keys, new(screenPoint), ref effect) >= 0;
        return entered ? unchecked((DragDropEffects)effect) : DragDropEffects.None;
    }

    internal DragDropEffects Drop(IDataObject data, DragDropKeyStates keys, Point screenPoint, DragDropEffects allowed)
    {
        if (!entered)
            return DragDropEffects.None;
        entered = false;
        var effect = unchecked((uint)allowed);
        Marshal.ThrowExceptionForHR(target.Drop(data, (uint)keys, new(screenPoint), ref effect));
        return unchecked((DragDropEffects)effect);
    }

    public void Dispose()
    {
        try
        {
            if (entered)
                _ = target.DragLeave();
        }
        finally { Marshal.ReleaseComObject(target); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct DropPoint(Point point)
    {
        public readonly int X = (int)Math.Round(point.X);
        public readonly int Y = (int)Math.Round(point.Y);
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDropTarget
    {
        [PreserveSig] int DragEnter(IDataObject data, uint keys, DropPoint point, ref uint effect);
        [PreserveSig] int DragOver(uint keys, DropPoint point, ref uint effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop(IDataObject data, uint keys, DropPoint point, ref uint effect);
    }
}
