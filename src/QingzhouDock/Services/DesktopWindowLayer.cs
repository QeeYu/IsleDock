using System.Runtime.InteropServices;
using System.Text;

namespace QingzhouDock.Services;

// Dock surfaces are children next to Explorer's desktop icon view. Their z-order stays inside the desktop.
public static class DesktopWindowLayer
{
    private const int Style = -16;
    private const int ExtendedStyle = -20;
    private const int Child = 0x40000000;
    private const int Popup = unchecked((int)0x80000000);
    private const int Topmost = 0x00000008;
    private const int ToolWindow = 0x00000080;
    private const int AppWindow = 0x00040000;
    private const uint NoSize = 0x0001;
    private const uint NoMove = 0x0002;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;
    private const uint FrameChanged = 0x0020;
    private const uint ShowWindow = 0x0040;
    private const uint HideWindow = 0x0080;
    private const uint Parent = 1;
    private const uint Root = 2;
    private static nint shell;
    private static nint desktopHost;

    public static bool TryAttach(nint window)
    {
        var host = FindDesktopHost();
        if (host == 0 || !IsAlive(window))
            return false;

        if (GetAncestor(window, Parent) == host && (GetWindowLongPtr(window, Style) & Child) != 0)
            return true;

        var style = GetWindowLongPtr(window, Style);
        var extended = GetWindowLongPtr(window, ExtendedStyle);
        SetWindowPos(window, -2, 0, 0, 0, 0, NoMove | NoSize | NoActivate | HideWindow);
        SetWindowLongPtr(window, ExtendedStyle, (extended | ToolWindow) & ~(Topmost | AppWindow));
        SetWindowLongPtr(window, Style, (style | Child) & ~Popup);
        _ = SetParent(window, host);
        if (GetAncestor(window, Parent) != host)
        {
            SetWindowLongPtr(window, Style, style);
            return false;
        }

        // Insert above the desktop icon view, inside this parent only.
        return SetWindowPos(window, 0, 0, 0, 0, 0, NoMove | NoSize | NoActivate | FrameChanged);
    }

    public static bool IsAttached(nint window) =>
        IsAlive(window) && FindDesktopHost() is var host && host != 0 &&
        GetAncestor(window, Parent) == host && (GetWindowLongPtr(window, Style) & Child) != 0;

    public static bool TryPosition(nint window, ScreenPixelRect physicalBounds, bool show = true)
    {
        var host = FindDesktopHost();
        if (host == 0 || GetAncestor(window, Parent) != host)
            return false;

        var origin = new NativePoint(physicalBounds.Left, physicalBounds.Top);
        _ = MapWindowPoints(0, host, ref origin, 1);
        return SetWindowPos(window, 0, origin.X, origin.Y, physicalBounds.Right - physicalBounds.Left,
            physicalBounds.Bottom - physicalBounds.Top, NoActivate | NoZOrder | (show ? ShowWindow : 0));
    }

    // Focus can move between desktop controls once the desktop itself has foreground input.
    public static bool HasDesktopForeground()
    {
        var host = FindDesktopHost();
        var foreground = GetForegroundWindow();
        return host != 0 && foreground != 0 &&
            GetAncestor(foreground, Root) == GetAncestor(host, Root);
    }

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

    private delegate bool EnumWindowsCallback(nint window, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flag);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetParent(nint window, nint parent);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool IsWindow(nint window);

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
}
