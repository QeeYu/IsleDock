using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace QingzhouDock.Shell;

internal sealed class WindowsApplicationWindows
{
    private const int ExtendedStyleIndex = -20;
    private const int ToolWindow = 0x00000080;
    private const int AppWindow = 0x00040000;
    private const int NoActivate = 0x08000000;
    private const uint RootOwner = 3;
    private const int Minimize = 6;
    private const int Restore = 9;
    private readonly Dictionary<string, Window> lastWindows = new(StringComparer.OrdinalIgnoreCase);

    internal static bool IsChromiumBrowser(string executable) => Path.GetFileName(executable).ToLowerInvariant() is
        "msedge.exe" or "chrome.exe" or "chromium.exe";

    internal static bool HasBrowserTarget(string? arguments) => ReadBrowserSwitches(arguments).Any(name => name is
        "--app" or "--app-id" or "--profile-directory" or "--user-data-dir" or "--guest" or "--incognito" or "--inprivate");

    internal static string? BrowserNewWindowArguments(string? existingArguments, string? extraArguments)
    {
        if (ReadBrowserSwitches(existingArguments).Concat(ReadBrowserSwitches(extraArguments)).Any(name => name is
            "--app" or "--app-id" or "--new-window"))
            return extraArguments;

        return string.IsNullOrWhiteSpace(extraArguments) ? "--new-window" : "--new-window " + extraArguments;
    }

    private static IEnumerable<string> ReadBrowserSwitches(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            yield break;

        // The Windows parser treats the first token as the executable name.
        var values = CommandLineToArgvW("browser.exe " + arguments, out var count);
        if (values == 0)
            yield break;

        try
        {
            for (int index = 1; index < count; index++)
            {
                var argument = Marshal.PtrToStringUni(Marshal.ReadIntPtr(values, index * nint.Size))!;
                if (argument == "--")
                    yield break;
                if (argument.StartsWith("--", StringComparison.Ordinal))
                {
                    int equals = argument.IndexOf('=');
                    yield return (equals < 0 ? argument : argument[..equals]).ToLowerInvariant();
                }
            }
        }
        finally
        {
            _ = LocalFree(values);
        }
    }

    internal static bool IsCommandLauncher(string executable, string? arguments) =>
        !string.IsNullOrWhiteSpace(arguments) && Path.GetFileName(executable).ToLowerInvariant() is
            "cmd.exe" or "powershell.exe" or "pwsh.exe" or "rundll32.exe" or "wscript.exe" or "cscript.exe" or
            "msiexec.exe" or "explorer.exe" or "control.exe" or "wt.exe";

    internal bool TryToggle(string sourceId, string executable, bool chromiumBrowser)
    {
        var fullPath = Path.GetFullPath(executable);
        var images = new Dictionary<uint, string?>();
        var buffer = new StringBuilder(32768);
        var foreground = GetForegroundWindow();
        var active = Match(foreground) ?? Match(GetAncestor(foreground, RootOwner));
        if (active is { } current && GetForegroundWindow() == foreground && !IsIconic(current.Handle))
        {
            Remember(sourceId, current);
            _ = ShowWindowAsync(current.Handle, Minimize);
            return true;
        }

        // A cached HWND is only preferred after checking its process again.
        Window? selected = null;
        if (lastWindows.TryGetValue(sourceId, out var last) && Match(last.Handle) == last)
            selected = last;
        if (selected is null)
        {
            Window? minimized = null;
            _ = EnumWindows((handle, _) =>
            {
                if (Match(handle) is not { } candidate)
                    return true;
                if (IsIconic(handle))
                {
                    minimized ??= candidate;
                    return true;
                }

                selected = candidate;
                return false;
            }, 0);
            selected ??= minimized;
        }

        if (selected is not { } window || Match(window.Handle) != window)
            return false;

        Remember(sourceId, window);
        var destination = window.Handle;
        if (IsIconic(destination))
            _ = ShowWindowAsync(destination, Restore);
        else if (GetLastActivePopup(destination) is var popup && popup != destination &&
            ProcessId(popup) == window.ProcessId && IsVisibleOnCurrentDesktop(popup) &&
            (GetWindowLongPtr(popup, ExtendedStyleIndex) & NoActivate) == 0)
            destination = popup;

        if (!SetForegroundWindow(destination))
        {
            var flash = new FlashWindow { Size = (uint)Marshal.SizeOf<FlashWindow>(), Window = window.Handle, Flags = 2, Count = 3 };
            _ = FlashWindowEx(in flash);
        }

        return true;

        Window? Match(nint handle)
        {
            if (!IsVisibleOnCurrentDesktop(handle))
                return null;

            nint styles = GetWindowLongPtr(handle, ExtendedStyleIndex);
            if ((styles & (ToolWindow | NoActivate)) != 0 ||
                ((styles & AppWindow) == 0 && (GetWindow(handle, 4) != 0 || GetWindowTextLengthW(handle) == 0)))
                return null;

            uint process = ProcessId(handle);
            if (process == 0 || process == (uint)Environment.ProcessId)
                return null;
            if (!images.TryGetValue(process, out var image))
            {
                image = ReadProcessImage(process, buffer);
                images.Add(process, image);
            }

            if (!string.Equals(image, fullPath, StringComparison.OrdinalIgnoreCase))
                return null;
            if (chromiumBrowser && (GetClassNameW(handle, buffer, 64) == 0 || buffer.ToString() != "Chrome_WidgetWin_1"))
                return null;
            return new(handle, process);
        }
    }

    private void Remember(string sourceId, Window window)
    {
        if (lastWindows.Count >= 128 && !lastWindows.ContainsKey(sourceId))
            lastWindows.Clear();
        lastWindows[sourceId] = window;
    }

    private static bool IsVisibleOnCurrentDesktop(nint window) => window != 0 && IsWindowVisible(window) &&
        (DwmGetWindowAttribute(window, 14, out uint cloaked, sizeof(uint)) != 0 || cloaked == 0);

    private static uint ProcessId(nint window)
    {
        _ = GetWindowThreadProcessId(window, out uint process);
        return process;
    }

    private static string? ReadProcessImage(uint process, StringBuilder buffer)
    {
        using var handle = OpenProcess(0x1000, false, process);
        if (handle.IsInvalid)
            return null;
        uint length = (uint)buffer.Capacity;
        return QueryFullProcessImageNameW(handle, 0, buffer, ref length) ? buffer.ToString() : null;
    }

    private readonly record struct Window(nint Handle, uint ProcessId);

    [StructLayout(LayoutKind.Sequential)]
    private struct FlashWindow
    {
        public uint Size;
        public nint Window;
        public uint Flags;
        public uint Count;
        public uint Timeout;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowCallback(nint window, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindowCallback callback, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextLengthW(nint window);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int maxCount);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetLastActivePopup(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsIconic(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowWindowAsync(nint window, int command);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlashWindowEx(in FlashWindow info);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out uint value, int size);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint CommandLineToArgvW(string commandLine, out int arguments);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint LocalFree(nint memory);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder image, ref uint size);
}
