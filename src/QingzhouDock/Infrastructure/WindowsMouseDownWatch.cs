using System.Runtime.InteropServices;
using QingzhouDock.Services;

namespace QingzhouDock.Infrastructure;

internal sealed class WindowsMouseDownWatch : IDisposable
{
    private readonly Action<ScreenPixelPoint> mouseDown;
    private readonly MouseHook callback;
    private nint hook;

    internal WindowsMouseDownWatch(Action<ScreenPixelPoint> mouseDown)
    {
        const int lowLevelMouse = 14;
        this.mouseDown = mouseDown;
        callback = OnMouseInput;
        hook = SetWindowsHookEx(lowLevelMouse, callback, GetModuleHandle(null), 0);
    }

    internal bool IsActive => hook != 0;

    internal static nint WindowAt(ScreenPixelPoint point) => WindowFromPoint(new NativePoint(point.X, point.Y));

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

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    private delegate nint MouseHook(int code, nint message, nint data);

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
}
