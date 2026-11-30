using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using QingzhouDock.Infrastructure;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

// This is the native Shell menu opened by an Explorer-style "Show more options" action.
// Its COM objects and modal Win32 menu run on the same Shell apartment.
internal sealed class WindowsExtendedMenu : IDisposable
{
    private const uint FirstCommand = 1;
    private const uint LastCommand = 0x7FFF;
    private const uint AsyncVerbState = 0x00000400;
    private const uint CancelMode = 0x001F;
    private const uint ReturnCommandAndAllowRightButton = 0x0102;
    private readonly HwndSource host;
    private nint id;
    private nint popup;
    private IShellFolder? folder;
    private IContextMenu? context;

    private WindowsExtendedMenu()
    {
        var parameters = new HwndSourceParameters("QingzhouDock Shell menu", 1, 1)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x00000080,
            PositionX = -32000,
            PositionY = -32000
        };
        host = new HwndSource(parameters);
    }

    internal static WindowsExtendedMenu? Prepare(ShellSourceIdentity source, Func<bool> canContinue)
    {
        string? name = ShellIdentity.ParsingName(source);
        if ((name is null && source.AbsolutePidl.IsEmpty) || !canContinue())
            return null;

        var menu = new WindowsExtendedMenu();
        bool ready = false;
        try
        {
            menu.id = source.AbsolutePidl.IsEmpty
                ? ShellNative.ParsePath(Environment.ExpandEnvironmentVariables(name!))
                : ShellNative.CopyPidl(source.AbsolutePidl);
            if (!canContinue())
                return null;

            Guid folderGuid = typeof(IShellFolder).GUID;
            Marshal.ThrowExceptionForHR(SHBindToParent(menu.id, folderGuid, out var folderHandle, out var child));
            menu.folder = Unwrap<IShellFolder>(folderHandle);
            if (!canContinue())
                return null;

            Guid menuGuid = typeof(IContextMenu).GUID;
            menu.folder.GetUIObjectOf(menu.host.Handle, 1, in child, menuGuid, 0, out var contextHandle);
            menu.context = Unwrap<IContextMenu>(contextHandle);
            if (!canContinue())
                return null;

            menu.popup = CreatePopupMenu();
            if (menu.popup == 0)
                throw new Win32Exception(Marshal.GetLastWin32Error());
            Marshal.ThrowExceptionForHR(menu.context.QueryContextMenu(menu.popup, 0, FirstCommand, LastCommand, AsyncVerbState));
            ready = canContinue() && GetMenuItemCount(menu.popup) > 0;
            return ready ? menu : null;
        }
        finally
        {
            if (!ready)
                menu.Dispose();
        }
    }

    internal ShellMenuResult Show(ShellMenuRequest request, CancellationToken cancellationToken,
        Action tracking, Action invoking)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var preparedContext = context!;
        nint owner = host.Handle;
        nint previous = GetForegroundWindow();
        bool invoked = false;
        HwndSourceHook hook = (nint hwnd, int message, nint wParam, nint lParam, ref bool handled) =>
            Forward(preparedContext, message, wParam, lParam, ref handled);
        host.AddHook(hook);
        try
        {
            ShowWindow(owner, 4);
            uint command = Track(popup, owner, request.Position, cancellationToken, tracking);
            if (cancellationToken.IsCancellationRequested || command < FirstCommand || command > LastCommand)
                return new(request.Generation, ShellMenuStatus.Canceled);

            var invocation = new InvokeCommandInfo
            {
                Size = (uint)Marshal.SizeOf<InvokeCommandInfo>(),
                Window = request.OwnerHwnd != 0 && IsWindow(request.OwnerHwnd) ? request.OwnerHwnd : owner,
                Verb = (nint)(command - FirstCommand),
                Show = 1
            };
            invoking();
            preparedContext.InvokeCommand(invocation);
            invoked = true;
            return new(request.Generation, ShellMenuStatus.CommandDispatched);
        }
        finally
        {
            host.RemoveHook(hook);
            if (!invoked && previous != 0 && GetForegroundWindow() == owner)
                SetForegroundWindow(previous);
        }
    }

    public void Dispose()
    {
        if (popup != 0) DestroyMenu(popup);
        if (context is not null) Marshal.ReleaseComObject(context);
        if (folder is not null) Marshal.ReleaseComObject(folder);
        if (id != 0) Marshal.FreeCoTaskMem(id);
        host.Dispose();
    }

    private static uint Track(nint popup, nint owner, ScreenPixelPoint position, CancellationToken cancellationToken,
        Action tracking)
    {
        SetForegroundWindow(owner);
        uint ownerThread = GetWindowThreadProcessId(owner, out _);
        // Desktop and taskbar clicks can leave the foreground unchanged. Observe outside clicks only
        // while the native menu is tracking and leave them unhandled for the clicked window.
        using var outsideClick = new WindowsMouseDownWatch(point =>
        {
            if (!IsOverThreadMenu(ownerThread, point))
                PostMessageW(owner, CancelMode, 0, 0);
        });
        if (!outsideClick.IsActive && GetForegroundWindow() != owner)
            return 0;
        using var cancellation = cancellationToken.Register(() => PostMessageW(owner, CancelMode, 0, 0));
        cancellationToken.ThrowIfCancellationRequested();
        tracking();
        uint command = TrackPopupMenuEx(popup, ReturnCommandAndAllowRightButton, position.X, position.Y, owner, 0);
        _ = PostMessageW(owner, 0, 0, 0);
        return command;
    }

    private static bool IsOverThreadMenu(uint thread, ScreenPixelPoint point)
    {
        // The low-level hook runs before the click is delivered. Inspect only this
        // apartment's native menu rectangles, since hit testing can synchronously
        // send messages to a window whose input thread is waiting for the hook.
        var name = new StringBuilder(8);
        return !EnumThreadWindows(thread, (window, _) =>
            !IsWindowVisible(window) || GetClassNameW(window, name, name.Capacity) == 0 || name.ToString() != "#32768" ||
            !GetWindowRect(window, out var rect) ||
            point.X < rect.Left || point.X >= rect.Right || point.Y < rect.Top || point.Y >= rect.Bottom, 0);
    }

    private static nint Forward(IContextMenu context, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int menuChar = 0x0120;
        if (message is not (0x002B or 0x002C or 0x0117 or menuChar))
            return 0;

        if (context is IContextMenu3 menu3 &&
            menu3.HandleMenuMsg2((uint)message, wParam, lParam, out var result) == 0)
        {
            handled = true;
            return result;
        }
        if (message != menuChar && context is IContextMenu2 menu2 &&
            menu2.HandleMenuMsg((uint)message, wParam, lParam) == 0)
            handled = true;
        return 0;
    }

    private static T Unwrap<T>(nint pointer) where T : class
    {
        try { return (T)Marshal.GetObjectForIUnknown(pointer); }
        finally { Marshal.Release(pointer); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    private delegate bool ThreadWindow(nint window, nint parameter);

    [StructLayout(LayoutKind.Sequential)]
    private struct InvokeCommandInfo
    {
        public uint Size, Mask;
        public nint Window, Verb, Parameters, Directory;
        public int Show;
        public uint HotKey;
        public nint Icon;
    }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellFolder
    {
        void ParseDisplayName();
        void EnumObjects();
        void BindToObject();
        void BindToStorage();
        void CompareIDs();
        void CreateViewObject();
        void GetAttributesOf();
        void GetUIObjectOf(nint owner, uint count, in nint child, in Guid interfaceId, nint reserved, out nint result);
    }

    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(in InvokeCommandInfo command);
        void GetCommandString(nint command, uint flags, nint reserved, nint text, uint capacity);
    }

    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu2
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(in InvokeCommandInfo command);
        void GetCommandString(nint command, uint flags, nint reserved, nint text, uint capacity);
        [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
    }

    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IContextMenu3
    {
        [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
        void InvokeCommand(in InvokeCommandInfo command);
        void GetCommandString(nint command, uint flags, nint reserved, nint text, uint capacity);
        [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
        [PreserveSig] int HandleMenuMsg2(uint message, nint wParam, nint lParam, out nint result);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHBindToParent(nint id, in Guid interfaceId, out nint folder, out nint child);
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint CreatePopupMenu();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetMenuItemCount(nint menu);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool EnumThreadWindows(uint thread, ThreadWindow enumerate, nint parameter);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int capacity);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PostMessageW(nint window, uint message, nint wParam, nint lParam);
}
