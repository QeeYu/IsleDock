using System.Runtime.InteropServices;
using QingzhouDock.Services;

namespace QingzhouDock.FolderPanel;

// Needed only while a Ctrl-launch leaves the held panel visible behind the active window.
internal sealed class PanelOutsideClickObserver : IDisposable
{
    private readonly HookCallback callback;
    private readonly Action<ScreenPixelPoint> onClick;
    private nint hook;

    internal PanelOutsideClickObserver(Action<ScreenPixelPoint> onClick)
    {
        this.onClick = onClick;
        callback = Observe;
        hook = SetWindowsHookEx(14, callback, GetModuleHandle(null), 0);
    }

    public void Dispose()
    {
        if (hook == 0)
            return;
        UnhookWindowsHookEx(hook);
        hook = 0;
    }

    private nint Observe(int code, nint message, nint details)
    {
        if (code >= 0 && message.ToInt32() is 0x0201 or 0x0204 or 0x0207 or 0x020B)
        {
            var point = new ScreenPixelPoint(Marshal.ReadInt32(details, 0), Marshal.ReadInt32(details, 4));
            onClick(point);
        }
        return CallNextHookEx(hook, code, message, details);
    }

    private delegate nint HookCallback(int code, nint wParam, nint lParam);

    [DllImport("user32.dll", EntryPoint = "SetWindowsHookExW")]
    private static extern nint SetWindowsHookEx(int type, HookCallback callback, nint module, uint threadId);

    [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? name);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CallNextHookEx(nint hook, int code, nint message, nint details);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(nint hook);
}
