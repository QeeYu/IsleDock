using System.Runtime.InteropServices;
using System.Text;

namespace QingzhouDock.Services;

// Explorer can use a compositor-only desktop host. Place WPF layered surfaces just above
// that host as nonactivating tool windows so Win32 hit-testing and DWM rendering agree.
public static class DesktopWindowLayer
{
    private const int OwnerIndex = -8;
    private const int Style = -16;
    private const int ExtendedStyle = -20;
    private const int Child = 0x40000000;
    private const int Popup = unchecked((int)0x80000000);
    private const int Topmost = 0x00000008;
    private const int ToolWindow = 0x00000080;
    private const int AppWindow = 0x00040000;
    private const int NoRedirectionBitmap = 0x00200000;
    private const int TopmostWindow = -1;
    private const int NonTopmostWindow = -2;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;
    private const uint FrameChanged = 0x0020;
    private const uint ShowWindow = 0x0040;
    private const uint HideWindow = 0x0080;
    private const uint NoOwnerZOrder = 0x0200;
    private const uint Parent = 1;
    private const uint Root = 2;
    private const uint PreviousWindow = 3;
    private const uint Owner = 4;
    private const string DesktopSurfaceProperty = "QingzhouDock.DesktopSurface";
    private static nint shell;
    private static nint desktopHost;

    public static bool TryAttach(nint window) => TryAttach(window, preserveVisibility: false);

    internal static bool TryAttach(nint window, bool preserveVisibility)
        => TryAttach(window, preserveVisibility, followDesktopOrder: false);

    internal static bool TryAttachDock(nint window)
        => TryAttach(window, preserveVisibility: false, followDesktopOrder: true);

    private static bool TryAttach(nint window, bool preserveVisibility, bool followDesktopOrder)
    {
        var host = FindDesktopHost();
        if (host == 0 || !IsAlive(window))
            return false;

        if (UsesSiblingPlacement(host))
            return AttachSibling(window, host, preserveVisibility, followDesktopOrder);

        if (GetAncestor(window, Parent) == host && (GetWindowLongPtr(window, Style) & Child) != 0)
            return true;

        var style = GetWindowLongPtr(window, Style);
        var extended = GetWindowLongPtr(window, ExtendedStyle);
        if (!preserveVisibility)
            SetWindowPos(window, NonTopmostWindow, 0, 0, 0, 0, NoMove | NoSize | NoActivate | HideWindow);
        SetWindowLongPtr(window, ExtendedStyle, (extended | ToolWindow) & ~(Topmost | AppWindow));
        SetWindowLongPtr(window, Style, (style | Child) & ~Popup);
        _ = SetParent(window, host);
        if (GetAncestor(window, Parent) != host)
        {
            SetWindowLongPtr(window, Style, style);
            return false;
        }

        // Insert above the desktop icon view, inside this parent only.
        RemovePropW(window, DesktopSurfaceProperty);
        return SetWindowPos(window, 0, 0, 0, 0, 0, NoMove | NoSize | NoActivate | FrameChanged);
    }

    internal static bool TryPlaceForegroundPanel(nint window, ScreenPixelRect bounds, bool raise)
    {
        if (!IsAlive(window))
            return false;

        var style = GetWindowLongPtr(window, Style);
        var wasChild = (style & Child) != 0;
        var wasSibling = RemovePropW(window, DesktopSurfaceProperty) != 0;
        if (wasChild)
        {
            _ = SetParent(window, 0);
            var parent = GetAncestor(window, Parent);
            if (parent != 0 && parent != GetDesktopWindow())
                return false;
            SetWindowLongPtr(window, Style, (style | Popup) & ~Child);
        }

        var flags = NoActivate | NoOwnerZOrder | (wasChild ? FrameChanged : 0);
        if (!raise && !wasChild && !wasSibling)
            flags |= NoZOrder;
        if (!wasChild && GetWindowRect(window, out var previous))
        {
            if (previous.Left == bounds.Left && previous.Top == bounds.Top)
                flags |= NoMove;
            if (previous.Right - previous.Left == bounds.Right - bounds.Left &&
                previous.Bottom - previous.Top == bounds.Bottom - bounds.Top)
                flags |= NoSize;
        }
        if ((flags & (NoMove | NoSize | NoZOrder)) == (NoMove | NoSize | NoZOrder))
            return true;
        if (!SetWindowPos(window, 0,
            bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, flags))
            return false;

        if (!raise || !IsWindowVisible(window) || !IsBehindOrdinaryForeground(window))
            return true;

        // When foreground rules constrain HWND_TOP, changing window bands can still raise its Z-order.
        const uint orderOnly = NoMove | NoSize | NoActivate | NoOwnerZOrder;
        return SetWindowPos(window, TopmostWindow, 0, 0, 0, 0, orderOnly) &&
            SetWindowPos(window, NonTopmostWindow, 0, 0, 0, 0, orderOnly);
    }

    private static bool IsBehindOrdinaryForeground(nint window)
    {
        var foreground = GetForegroundWindow();
        if (foreground == 0 || foreground == window || IsDesktopSibling(foreground) ||
            (GetWindowLongPtr(foreground, ExtendedStyle) & Topmost) != 0)
            return false;
        for (var previous = GetWindow(window, PreviousWindow); previous != 0; previous = GetWindow(previous, PreviousWindow))
        {
            if (previous == foreground)
                return true;
        }
        return false;
    }

    public static bool IsAttached(nint window) =>
        IsAlive(window) && FindDesktopHost() is var host && host != 0 &&
        (UsesSiblingPlacement(host) ? IsDesktopSibling(window) :
            GetAncestor(window, Parent) == host && (GetWindowLongPtr(window, Style) & Child) != 0);

    public static bool IsAtDesktopOrder(nint window)
    {
        var host = FindDesktopHost();
        if (host == 0 || !IsAlive(window))
            return false;
        if (!UsesSiblingPlacement(host))
        {
            if (GetAncestor(window, Parent) != host)
                return false;
            var view = FindWindowExW(host, 0, "SHELLDLL_DefView", null);
            for (var previous = GetWindow(window, PreviousWindow); previous != 0; previous = GetWindow(previous, PreviousWindow))
            {
                if (previous == view)
                    return false;
            }
            return true;
        }

        for (var previous = GetWindow(host, PreviousWindow); previous != 0; previous = GetWindow(previous, PreviousWindow))
        {
            if (previous == window)
                return true;
            if (IsWindowVisible(previous) && !IsDesktopSibling(previous))
                return false;
        }
        return false;
    }

    public static bool TryPosition(nint window, ScreenPixelRect physicalBounds, bool show = true)
    {
        var host = FindDesktopHost();
        if (host == 0 || !IsAlive(window))
            return false;

        bool sibling = UsesSiblingPlacement(host);
        if (sibling ? !IsDesktopSibling(window) : GetAncestor(window, Parent) != host)
            return false;

        var origin = new NativePoint(physicalBounds.Left, physicalBounds.Top);
        if (!sibling)
            _ = MapWindowPoints(0, host, ref origin, 1);
        bool preserveOrder = IsAtDesktopOrder(window);
        var after = sibling && !preserveOrder ? SiblingInsertionPoint(host, window) : 0;
        return SetWindowPos(window, after, origin.X, origin.Y, physicalBounds.Right - physicalBounds.Left,
            physicalBounds.Bottom - physicalBounds.Top,
            NoActivate | NoOwnerZOrder | (preserveOrder ? NoZOrder : 0) | (show ? ShowWindow : 0));
    }

    // Focus can move between desktop controls once the desktop itself has foreground input.
    public static bool HasDesktopForeground()
    {
        var host = FindDesktopHost();
        var foreground = GetForegroundWindow();
        if (host == 0 || foreground == 0)
            return false;
        var root = GetAncestor(foreground, Root);
        return root == GetAncestor(host, Root) || IsDesktopSibling(root) ||
            (foreground == GetShellWindow() && IsWindowVisible(host));
    }

    private static bool AttachSibling(nint window, nint host, bool preserveVisibility, bool followDesktopOrder)
    {
        if (IsDesktopSibling(window))
            return true;

        var style = GetWindowLongPtr(window, Style);
        var extended = GetWindowLongPtr(window, ExtendedStyle);
        if (!preserveVisibility)
            SetWindowPos(window, NonTopmostWindow, 0, 0, 0, 0, NoMove | NoSize | NoActivate | HideWindow);
        if ((style & Child) != 0)
        {
            _ = SetParent(window, 0);
            SetWindowLongPtr(window, Style, (style | Popup) & ~Child);
        }
        SetWindowLongPtr(window, ExtendedStyle, (extended | ToolWindow) & ~(Topmost | AppWindow));
        if (!SetPropW(window, DesktopSurfaceProperty, host))
            return false;

        // Explorer moves its owned windows with the desktop on Win+D, before foreground notifications settle.
        var previousOwner = followDesktopOrder ? GetWindow(window, Owner) : 0;
        if (followDesktopOrder)
            _ = SetWindowLongPtr(window, OwnerIndex, host);
        if (SetWindowPos(window, SiblingInsertionPoint(host, window), 0, 0, 0, 0,
            NoMove | NoSize | NoActivate | NoOwnerZOrder | FrameChanged))
            return true;
        if (followDesktopOrder)
            _ = SetWindowLongPtr(window, OwnerIndex, previousOwner);
        RemovePropW(window, DesktopSurfaceProperty);
        return false;
    }

    private static nint SiblingInsertionPoint(nint host, nint window)
    {
        var previous = GetWindow(host, PreviousWindow);
        if (previous == window)
            previous = GetWindow(previous, PreviousWindow);
        // Inserting after a topmost window would make a regular window topmost as well.
        return previous != 0 && (GetWindowLongPtr(previous, ExtendedStyle) & Topmost) == 0 ? previous : 0;
    }

    private static bool UsesSiblingPlacement(nint host) => (GetWindowLongPtr(host, ExtendedStyle) & NoRedirectionBitmap) != 0;
    private static bool IsDesktopSibling(nint window) =>
        window != 0 && desktopHost != 0 && GetPropW(window, DesktopSurfaceProperty) == desktopHost &&
        (GetWindowLongPtr(window, ExtendedStyle) & Topmost) == 0;

    public static bool IsAlive(nint window) => window != 0 && IsWindow(window);

    internal static nint FindDesktopHost()
    {
        var currentShell = GetShellWindow();
        if (currentShell == 0)
        {
            shell = desktopHost = 0;
            return 0;
        }

        if (shell == currentShell && HasDesktopView(desktopHost))
            return desktopHost;

        shell = currentShell;
        desktopHost = 0;
        if (HasDesktopView(shell))
            return desktopHost = shell;

        _ = GetWindowThreadProcessId(shell, out uint shellProcess);
        _ = EnumWindows((candidate, data) =>
        {
            _ = GetWindowThreadProcessId(candidate, out uint process);
            if (process != shellProcess || !HasDesktopView(candidate))
                return true;

            var name = new StringBuilder(64);
            _ = GetClassNameW(candidate, name, name.Capacity);
            if (name.ToString() is not ("Progman" or "WorkerW"))
                return true;

            desktopHost = candidate;
            return false;
        }, 0);
        return desktopHost;
    }

    private static bool HasDesktopView(nint host) =>
        host != 0 && IsWindow(host) && FindWindowExW(host, 0, "SHELLDLL_DefView", null) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsCallback(nint window, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetDesktopWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flag);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetParent(nint window, nint parent);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindow(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint GetPropW(nint window, string key);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool SetPropW(nint window, string key, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint RemovePropW(nint window, string key);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool EnumWindows(EnumWindowsCallback callback, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string className, string? title);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int characters);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int MapWindowPoints(nint from, nint to, ref NativePoint point, uint count);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);
}
