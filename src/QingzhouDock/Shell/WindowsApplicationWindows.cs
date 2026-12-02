using System.Runtime.InteropServices;
using System.Text;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

internal sealed class WindowsApplicationWindows
{
    private const int ExtendedStyleIndex = -20;
    private const int StyleIndex = -16;
    private const int ToolWindow = 0x00000080;
    private const int AppWindow = 0x00040000;
    private const int NoActivate = 0x08000000;
    private const int Caption = 0x00C00000;
    private const int ChildWindow = 0x40000000;
    private const uint RootOwner = 3;
    private const uint Owner = 4;
    private const int Cloaked = 14;
    private const int Show = 5;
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
        foreach (var argument in ReadArguments(arguments))
        {
            if (argument == "--")
                yield break;
            if (argument.StartsWith("--", StringComparison.Ordinal))
            {
                int equals = argument.IndexOf('=');
                yield return (equals < 0 ? argument : argument[..equals]).ToLowerInvariant();
            }
        }
    }

    internal static IEnumerable<string> ReadArguments(string? arguments)
    {
        if (string.IsNullOrWhiteSpace(arguments))
            yield break;

        // The Windows parser treats the first token as the executable name.
        var values = CommandLineToArgvW("application.exe " + arguments, out var count);
        if (values == 0)
            yield break;

        try
        {
            for (int index = 1; index < count; index++)
                yield return Marshal.PtrToStringUni(Marshal.ReadIntPtr(values, index * nint.Size))!;
        }
        finally
        {
            _ = LocalFree(values);
        }
    }

    internal static bool IsCommandLauncher(string executable) => Path.GetFileName(executable).ToLowerInvariant() is
            "cmd.exe" or "powershell.exe" or "pwsh.exe" or "rundll32.exe" or "wscript.exe" or "cscript.exe" or
            "msiexec.exe" or "explorer.exe" or "control.exe" or "wt.exe" or "mshta.exe" or "mmc.exe" or
            "dotnet.exe" or "java.exe" or "javaw.exe" or "python.exe" or "pythonw.exe" or "node.exe" or "electron.exe";

    internal ShellLaunchStatus? Toggle(string sourceId, string? executable, string? applicationId, bool chromiumBrowser,
        Func<string, uint, long, bool>? matchChild = null)
    {
        var processes = new Dictionary<uint, WindowsApplicationProcesses.Details>();
        var buffer = new StringBuilder(32768);
        // To undo a tray hide, these apps need their own activation handler to restore input as well as visibility.
        bool needsTrayActivation = Path.GetFileName(executable)?.ToLowerInvariant() is "qq.exe" or "wechat.exe" or "weixin.exe";
        var foreground = GetForegroundWindow();
        var active = MatchVisible(foreground) ?? MatchVisible(GetAncestor(foreground, RootOwner));
        if (active is { } current && GetForegroundWindow() == foreground && !IsIconic(current.Handle))
        {
            Remember(sourceId, current);
            return QueueShow(current.Handle, Minimize);
        }

        Window? remembered = lastWindows.TryGetValue(sourceId, out var last) &&
            Match(last.Handle, IsWindowVisible(last.Handle), remembered: true) == last ? last : null;
        Window? selected = remembered is { } previous && IsWindowVisible(previous.Handle) ? previous : null;
        bool multipleHidden = false;
        if (selected is null)
        {
            Window? minimized = null;
            Window? hidden = null;
            _ = EnumWindows((handle, _) =>
            {
                bool visible = IsWindowVisible(handle);
                if (Match(handle, visible) is not { } candidate)
                    return true;
                if (!visible)
                {
                    multipleHidden |= hidden is not null;
                    hidden ??= candidate;
                    return true;
                }
                if (IsIconic(handle))
                {
                    minimized ??= candidate;
                    return true;
                }

                selected = candidate;
                return false;
            }, 0);
            selected ??= minimized ?? remembered ?? (multipleHidden ? null : hidden);
        }

        if (selected is not { } window)
        {
            bool runningWithoutWindow = needsTrayActivation && WindowsApplicationProcesses.IsRunning(executable!);
            return multipleHidden || runningWithoutWindow ? ShellLaunchStatus.RestoreUnavailable : null;
        }
        var destination = window.Handle;
        bool destinationVisible = IsWindowVisible(destination);
        if (Match(destination, destinationVisible, remembered: window == remembered) != window)
            return ShellLaunchStatus.RestoreUnavailable;

        Remember(sourceId, window);
        if (IsIconic(destination))
            return QueueShow(destination, Restore);
        if (!destinationVisible)
            return QueueShow(destination, Show);
        if (IsHungAppWindow(destination))
            return ShellLaunchStatus.RestoreUnavailable;
        if (GetLastActivePopup(destination) is var popup && popup != destination &&
            ProcessId(popup) == window.ProcessId && IsWindowVisible(popup) && IsOnCurrentDesktop(popup) &&
            (GetWindowLongPtr(popup, ExtendedStyleIndex) & NoActivate) == 0 && !IsHungAppWindow(popup))
            destination = popup;

        if (!SetForegroundWindow(destination))
        {
            var flash = new FlashWindow { Size = (uint)Marshal.SizeOf<FlashWindow>(), Window = window.Handle, Flags = 2, Count = 3 };
            _ = FlashWindowEx(in flash);
        }

        return ShellLaunchStatus.Dispatched;

        Window? MatchVisible(nint handle) => IsWindowVisible(handle) ? Match(handle, visible: true) : null;

        Window? Match(nint handle, bool visible, bool remembered = false)
        {
            if (!IsOnCurrentDesktop(handle))
                return null;

            nint styles = GetWindowLongPtr(handle, ExtendedStyleIndex);
            nint style = GetWindowLongPtr(handle, StyleIndex);
            if ((styles & (ToolWindow | NoActivate)) != 0 || (style & ChildWindow) != 0)
                return null;

            bool appWindow = (styles & AppWindow) != 0;
            bool caption = (style & Caption) == Caption;
            if (visible && !appWindow && (GetWindow(handle, Owner) != 0 ||
                (GetWindowTextLengthW(handle) == 0 && !caption)))
                return null;

            if (!visible && needsTrayActivation)
                return null;
            // Unfamiliar hidden windows need stronger evidence that they represent the application's UI.
            if (!visible && !remembered && ((!appWindow && !caption) || GetWindow(handle, Owner) != 0 ||
                GetWindowTextLengthW(handle) == 0))
                return null;

            uint process = ProcessId(handle);
            if (process == 0 || process == (uint)Environment.ProcessId)
                return null;
            var details = ReadProcess(process);
            var matchesImage = executable is not null && details.Image is { } image &&
                (string.Equals(image, executable, StringComparison.OrdinalIgnoreCase) ||
                    (string.Equals(Path.GetFileName(image), Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(WindowsApplicationProcesses.CanonicalExecutable(image), executable, StringComparison.OrdinalIgnoreCase)));

            if (chromiumBrowser && GetWindowClass(handle) != "Chrome_WidgetWin_1")
                return null;
            if (matchesImage && (applicationId is null || chromiumBrowser))
                return new(handle, process);

            if (applicationId is not null)
            {
                var windowId = WindowsApplicationProperties.ReadWindowId(handle) ?? details.ApplicationId;
                if (!string.IsNullOrEmpty(windowId))
                    return string.Equals(windowId, applicationId, StringComparison.OrdinalIgnoreCase) ? new(handle, process) : null;

                if (GetWindowClass(handle) == "ApplicationFrameWindow" && HasAppFrameChild(handle, process, applicationId))
                    return new(handle, process);
            }

            return matchesImage || (details.Image is { } child && matchChild?.Invoke(child, process, details.Started) == true)
                ? new(handle, process) : null;
        }

        string? GetWindowClass(nint handle) => GetClassNameW(handle, buffer, 256) > 0 ? buffer.ToString() : null;

        WindowsApplicationProcesses.Details ReadProcess(uint process)
        {
            if (!processes.TryGetValue(process, out var details))
            {
                details = WindowsApplicationProcesses.Read(process, buffer, withAppId: applicationId is not null);
                processes.Add(process, details);
            }
            return details;
        }

        bool HasAppFrameChild(nint handle, uint process, string id)
        {
            var found = false;
            _ = EnumChildWindows(handle, (child, _) =>
            {
                var childProcess = ProcessId(child);
                if (childProcess == 0 || childProcess == process ||
                    !string.Equals(ReadProcess(childProcess).ApplicationId, id, StringComparison.OrdinalIgnoreCase))
                    return true;

                found = true;
                return false;
            }, 0);
            return found;
        }
    }

    private static ShellLaunchStatus QueueShow(nint window, int command) =>
        !IsHungAppWindow(window) && ShowWindowAsync(window, command)
            ? ShellLaunchStatus.Dispatched : ShellLaunchStatus.RestoreUnavailable;

    private void Remember(string sourceId, Window window)
    {
        if (lastWindows.Count >= 128 && !lastWindows.ContainsKey(sourceId))
            lastWindows.Clear();
        lastWindows[sourceId] = window;
    }

    private static bool IsOnCurrentDesktop(nint window) => window != 0 &&
        (DwmGetWindowAttribute(window, Cloaked, out uint cloaked, sizeof(uint)) != 0 || cloaked == 0);

    private static uint ProcessId(nint window)
    {
        _ = GetWindowThreadProcessId(window, out uint process);
        return process;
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
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(nint window, EnumWindowCallback callback, nint data);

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
    private static extern bool IsHungAppWindow(nint window);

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

}
