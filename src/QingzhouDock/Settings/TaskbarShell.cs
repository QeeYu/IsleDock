using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static QingzhouDock.Settings.TaskbarAppearancePolicy;

namespace QingzhouDock.Settings;

internal static class TaskbarShell
{
    internal readonly record struct Taskbar(nint Handle, nint Monitor, uint ProcessId);
    internal readonly record struct MonitorState(WindowIdentity? Maximized, bool Visible, WindowIdentity? Foreground);
    internal sealed record Snapshot(IReadOnlyList<Taskbar> Bars, Dictionary<nint, MonitorState> Windows,
        HashSet<nint> TrackedWindows, nint Start, nint Search, bool TaskView);

    internal static bool AnotherEngineRunning()
    {
        using var current = Process.GetCurrentProcess();
        int session = current.SessionId;
        var processes = Process.GetProcessesByName("TranslucentTB");
        try { return processes.Any(process => InSession(process, session)); }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private static bool InSession(Process process, int session)
    {
        try { return process.SessionId == session; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    internal static Taskbar Primary()
    {
        var bar = FindWindowW("Shell_TrayWnd", null);
        uint shell = ProcessId(GetShellWindow());
        return bar != 0 && shell != 0 && ProcessId(bar) == shell
            ? new(bar, Monitor(bar), shell) : default;
    }

    internal static bool IsCurrentSystemTaskbar(Taskbar expected) => expected.Handle != 0 && expected == Primary() &&
        string.Equals(ProcessPath(expected.ProcessId), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"),
            StringComparison.OrdinalIgnoreCase) && HasSingleXamlIsland(expected.Handle);

    private static bool HasSingleXamlIsland(nint taskbar)
    {
        int islands = 0;
        _ = EnumChildWindows(taskbar, (window, _) =>
        {
            if (ClassName(window) == "Windows.UI.Composition.DesktopWindowContentBridge" && WindowTitle(window) == "DesktopWindowXamlSource")
                islands++;
            return islands < 2;
        }, 0);
        return islands == 1;
    }

    internal static Snapshot Capture(Taskbar primary, TaskbarAppearancePolicy policy, bool? launcherVisible, bool? searchVisible, bool? taskViewVisible)
    {
        var state = new Dictionary<nint, MonitorState>();
        var bars = new List<Taskbar> { primary };
        var tracked = new HashSet<nint>();
        var paths = new Dictionary<uint, string>();
        nint start = 0, search = 0;
        bool tasks = false;
        nint foreground = GetForegroundWindow();
        var taskbarMonitors = new HashSet<nint>();
        taskbarMonitors.Add(primary.Monitor);
        nint bar = 0;
        while ((bar = FindWindowExW(0, bar, "Shell_SecondaryTrayWnd", null)) != 0)
        {
            if (ProcessId(bar) == primary.ProcessId && Monitor(bar) is var monitor && monitor != 0)
            {
                bars.Add(new(bar, monitor, primary.ProcessId));
                taskbarMonitors.Add(monitor);
            }
        }

        bool taskViewFallback = policy.WatchTaskView && taskViewVisible is null;
        if (!policy.WatchWindows && !policy.WatchLauncher && !taskViewFallback)
            return new(bars, state, tracked, 0, 0, taskViewVisible == true);
        bool matchProcesses = policy.WatchWindowProcesses, matchTitles = policy.WatchWindowTitles;

        _ = EnumWindows((window, _) =>
        {
            if (!IsVisible(window))
                return true;
            nint monitor = Monitor(window);
            if (!taskbarMonitors.Contains(monitor))
                return true;
            string windowClass = ClassName(window);
            uint process = ProcessId(window);
            bool shellView = policy.WatchLauncher && (window == foreground || windowClass is "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow") ||
                taskViewFallback && windowClass == "MultitaskingViewFrame";
            bool userWindow = policy.WatchWindows && IsUserWindow(window, windowClass);
            if (shellView || userWindow)
            {
                tracked.Add(window);
                string executable = "";
                if (shellView || matchProcesses)
                {
                    if (!paths.TryGetValue(process, out var known))
                        paths[process] = known = Path.GetFileName(ProcessPath(process)) ?? "";
                    executable = known;
                }
                if (IsSystemView(executable, windowClass, process, primary.ProcessId))
                {
                    if (shellView && executable.Equals("StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase) && launcherVisible != false && start == 0)
                        start = monitor;
                    if (shellView && executable.Equals("SearchHost.exe", StringComparison.OrdinalIgnoreCase) && searchVisible != false && search == 0)
                        search = monitor;
                    if (shellView && process == primary.ProcessId && windowClass == "MultitaskingViewFrame")
                        tasks = true;
                    return true;
                }

                if (!userWindow)
                    return true;
                var identity = new WindowIdentity(windowClass, executable, matchTitles ? WindowTitle(window) : "", window == foreground);
                if (!policy.Ignore(identity))
                {
                    var existing = state.GetValueOrDefault(monitor);
                    state[monitor] = new(existing.Maximized ?? (IsZoomed(window) ? identity : null), true,
                        identity.IsForeground ? identity : existing.Foreground);
                }
            }
            return true;
        }, 0);

        if (policy.WatchLauncher)
        {
            if (searchVisible == true && search == 0)
                search = Monitor(foreground);
            if (launcherVisible == true)
                start = search != 0 ? search : start != 0 ? start : Monitor(foreground);
        }
        return new(bars, state, tracked, start, search, taskViewVisible ?? tasks);
    }

    internal static bool IsTopLevel(nint window) => window != 0 && GetAncestor(window, 2) == window;

    internal static string ClassName(nint window)
    {
        var buffer = new StringBuilder(256);
        return GetClassNameW(window, buffer, buffer.Capacity) == 0 ? "" : buffer.ToString();
    }

    private static bool IsVisible(nint window) => IsWindowVisible(window) && !IsIconic(window) &&
        (DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) != 0 || cloaked == 0);

    private static bool IsUserWindow(nint window, string windowClass)
    {
        const long toolWindow = 0x80, noActivate = 0x08000000, appWindow = 0x40000;
        long style = GetWindowLongPtrW(window, -20).ToInt64();
        return (style & (toolWindow | noActivate)) == 0 && ((style & appWindow) != 0 || GetWindow(window, 4) == 0) &&
            windowClass is not ("Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "Windows.UI.Core.CoreWindow");
    }

    private static bool IsSystemView(string executable, string windowClass, uint process, uint explorer) =>
        executable.Equals("StartMenuExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
        executable.Equals("SearchHost.exe", StringComparison.OrdinalIgnoreCase) ||
        executable.Equals("ShellExperienceHost.exe", StringComparison.OrdinalIgnoreCase) ||
        process == explorer && windowClass is "XamlExplorerHostIslandWindow" or "MultitaskingViewFrame";

    private static nint Monitor(nint window) => MonitorFromWindow(window, 0);

    private static uint ProcessId(nint window)
    {
        _ = GetWindowThreadProcessId(window, out uint pid);
        return pid;
    }

    private static string? ProcessPath(uint id)
    {
        if (id == 0)
            return null;
        using var process = OpenProcess(0x1000, false, id);
        if (process.IsInvalid)
            return null;
        var path = new StringBuilder(1024);
        int length = path.Capacity;
        return QueryFullProcessImageNameW(process, 0, path, ref length) ? path.ToString() : null;
    }

    private static string WindowTitle(nint window)
    {
        // EnumWindows can include our own WPF windows, whose dispatcher is on another thread.
        if (ProcessId(window) == Environment.ProcessId)
            return "";
        var title = new StringBuilder(512);
        return GetWindowTextW(window, title, title.Capacity) == 0 ? "" : title.ToString();
    }

    private delegate bool EnumWindow(nint window, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindow callback, nint data);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, EnumWindow callback, nint data);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(nint window);
    [DllImport("user32.dll", ExactSpelling = true)] private static extern nint GetWindowLongPtrW(nint window, int index);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern nint FindWindowW(string windowClass, string? title);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern nint FindWindowExW(nint parent, nint after, string windowClass, string? title);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int GetClassNameW(nint window, StringBuilder value, int capacity);
    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(nint window, StringBuilder value, int capacity);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint process);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, int flags, StringBuilder value, ref int size);
}
