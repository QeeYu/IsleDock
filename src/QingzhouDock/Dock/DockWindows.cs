using System.Runtime.InteropServices;
using System.Text;
using QingzhouDock.Services;
using Forms = System.Windows.Forms;

namespace QingzhouDock.Dock;

internal sealed record DockDisplay(ScreenPixelRect Bounds, ScreenPixelRect WorkArea)
{
    internal static DockDisplay? Find(string? deviceName)
    {
        var primary = Forms.Screen.PrimaryScreen;
        var screen = deviceName is null ? primary :
            Forms.Screen.AllScreens.FirstOrDefault(candidate => string.Equals(candidate.DeviceName, deviceName,
                StringComparison.OrdinalIgnoreCase)) ?? primary;
        return screen is null ? null : new DockDisplay(PixelRect(screen.Bounds), PixelRect(screen.WorkingArea));
    }

    private static ScreenPixelRect PixelRect(System.Drawing.Rectangle bounds) =>
        new(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom);
}

internal static class DockWindows
{
    internal const int SettingChange = 0x001A;
    internal const int DisplayChange = 0x007E;
    internal const int MouseActivate = 0x0021;
    internal const int DpiChange = 0x02E0;
    internal const int ThemeChange = 0x031A;
    internal const int AccentChange = 0x0320;
    internal const int NoActivate = 3;
    internal const uint ForegroundEvent = 0x0003;
    internal const uint LocationEvent = 0x800B;

    internal static void StayInactive(nint hwnd)
    {
        const int extendedStyleIndex = -20;
        const int noActivate = 0x08000000;
        const int toolWindow = 0x00000080;
        nint extended = GetWindowLongPtr(hwnd, extendedStyleIndex);
        SetWindowLongPtr(hwnd, extendedStyleIndex, extended | noActivate | toolWindow);
    }

    internal static uint ReadDpi(nint hwnd)
    {
        uint dpi = GetDpiForWindow(hwnd);
        return dpi == 0 ? 96 : dpi;
    }

    internal static bool IsControlPressed() => GetAsyncKeyState(0x11) < 0;

    internal static bool IsForegroundFullscreen(ScreenPixelRect display)
    {
        const int styleIndex = -16;
        const int caption = 0x00C00000;
        const int extendedFrameBounds = 9;
        nint window = GetForegroundWindow();
        if (window == 0 || window == GetShellWindow() || !IsWindowVisible(window))
            return false;

        GetWindowThreadProcessId(window, out uint pid);
        if (pid == (uint)Environment.ProcessId)
            return false;

        var name = new StringBuilder(96);
        GetClassName(window, name, name.Capacity);
        if (name.ToString() is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
            return false;

        if (IsZoomed(window) && (GetWindowLongPtr(window, styleIndex) & caption) == caption)
            return false;

        int result = DwmGetWindowAttribute(window, extendedFrameBounds, out NativeRect bounds, Marshal.SizeOf<NativeRect>());
        if (result != 0 && !GetWindowRect(window, out bounds))
            return false;

        return DockGeometry.Covers(new ScreenPixelRect(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom), display);
    }

    internal delegate void WindowEvent(nint hook, uint eventType, nint hwnd, int objectId, int childId,
        uint eventThread, uint eventTime);

    internal static nint Listen(uint eventType, WindowEvent callback)
    {
        const uint skipOwnProcessOutOfContext = 0x0002;
        return SetWinEventHook(eventType, eventType, 0, callback, 0, 0, skipOwnProcessOutOfContext);
    }

    internal sealed class MouseDownWatch : IDisposable
    {
        private const int LowLevelMouse = 14;
        private readonly Action<ScreenPixelPoint> mouseDown;
        private readonly MouseHook callback;
        private nint hook;

        internal MouseDownWatch(Action<ScreenPixelPoint> mouseDown)
        {
            this.mouseDown = mouseDown;
            callback = OnMouseInput;
            hook = SetWindowsHookEx(LowLevelMouse, callback, GetModuleHandle(null), 0);
        }

        private nint OnMouseInput(int code, nint message, nint data)
        {
            if (code == 0 && (int)message is 0x0201 or 0x0204 or 0x0207 or 0x020B)
            {
                var point = Marshal.PtrToStructure<NativePoint>(data);
                mouseDown(new ScreenPixelPoint(point.X, point.Y));
            }
            return CallNextHookEx(0, code, message, data);
        }

        public void Dispose()
        {
            if (hook == 0)
                return;
            UnhookWindowsHookEx(hook);
            hook = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    private delegate nint MouseHook(int code, nint message, nint data);

    internal static nint WindowUnderPoint(ScreenPixelPoint point) => WindowFromPoint(new NativePoint(point.X, point.Y));

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW")]
    private static extern nint GetModuleHandle(string? moduleName);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    private static extern nint SetWindowsHookEx(int id, MouseHook callback, nint module, uint thread);

    [DllImport("user32.dll")]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint data);

    [DllImport("user32.dll")]
    private static extern bool UnhookWindowsHookEx(nint hook);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern nint SetWindowLongPtr(nint window, int index, nint value);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint window);

    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(nint window);

    [DllImport("user32.dll")]
    private static extern nint GetShellWindow();

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(nint window, StringBuilder name, int maxCount);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out NativeRect value, int size);

    [DllImport("user32.dll")]
    internal static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    internal static extern uint RegisterWindowMessage(string name);

    [DllImport("user32.dll")]
    internal static extern bool UnhookWinEvent(nint eventHook);

    [DllImport("user32.dll")]
    private static extern nint SetWinEventHook(uint min, uint max, nint module, WindowEvent callback,
        uint process, uint thread, uint flags);
}
