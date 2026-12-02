using System.Runtime.InteropServices;
using System.Security;
using System.Windows.Automation;
using Microsoft.Win32;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

internal static class WindowsTrayActivation
{
    private const string NotificationButton = "NotifyItemIcon";
    private const string SystemButton = "SystemTrayIcon";
    private const string OverflowButtonClass = "SystemTray.NormalButton";
    private static readonly string[] taskbarClasses = ["Shell_TrayWnd", "Shell_SecondaryTrayWnd"];
    private static readonly string[] overflowClasses = ["TopLevelWindowForOverflowXamlIsland", "NotifyIconOverflowWindow"];

    internal static ShellLaunchStatus? TryActivate(string executable, bool requiresTray, CancellationToken cancellationToken)
    {
        var iconIds = ReadIconIds(executable);
        if (iconIds.Count == 0 && !requiresTray)
            return null;

        var processes = WindowsApplicationProcesses.FindRunning(executable);
        if (processes.Count == 0)
            return null;
        var unavailable = requiresTray ? ShellLaunchStatus.RestoreUnavailable : (ShellLaunchStatus?)null;
        if (iconIds.Count == 0)
            return unavailable;

        // UI Automation talks to Explorer synchronously. Keep it off the Shell apartment and bound the launch wait.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(1500));
        CancellationToken token = deadline.Token;
        try
        {
            return Task.Run(() => Activate(processes, iconIds, unavailable, token), token)
                .WaitAsync(token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ShellLaunchStatus.RestoreUnavailable;
        }
    }

    private static ShellLaunchStatus? Activate(HashSet<uint> processes, HashSet<uint> iconIds,
        ShellLaunchStatus? unavailable, CancellationToken token)
    {
        try
        {
            var icons = FindIcons(processes, iconIds, token);
            if (icons.Count == 0)
                return unavailable;
            if (icons.Count != 1 || !TryInvoke(icons[0], token))
                return ShellLaunchStatus.RestoreUnavailable;
            return ShellLaunchStatus.Dispatched;
        }
        catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException or COMException)
        {
            return ShellLaunchStatus.RestoreUnavailable;
        }
    }

    private static HashSet<uint> ReadIconIds(string executable)
    {
        var ids = new HashSet<uint>();
        try
        {
            // Explorer stores the notification icon's executable and uID here on Windows 11.
            using var settings = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (settings is null)
                return ids;
            foreach (string name in settings.GetSubKeyNames())
            {
                using var entry = settings.OpenSubKey(name);
                if (entry?.GetValue("ExecutablePath") is not string path ||
                    !WindowsApplicationProcesses.MatchesExecutable(path, executable))
                    continue;

                switch (entry.GetValue("UID"))
                {
                    case int id:
                        ids.Add(unchecked((uint)id));
                        break;
                    case long id when id is >= 0 and <= uint.MaxValue:
                        ids.Add((uint)id);
                        break;
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            // A profile without readable notification settings can still use the normal window path.
        }
        return ids;
    }

    private static List<Icon> FindIcons(HashSet<uint> processes, HashSet<uint> iconIds, CancellationToken token)
    {
        var icons = new List<Icon>();
        _ = EnumWindows((window, _) => Inspect(window), 0);
        nint messageWindow = 0;
        while (icons.Count < 2 && !token.IsCancellationRequested &&
            (messageWindow = FindWindowExW(-3, messageWindow, null, null)) != 0)
            _ = Inspect(messageWindow);

        token.ThrowIfCancellationRequested();
        return icons;

        bool Inspect(nint window)
        {
            if (token.IsCancellationRequested)
                return false;
            _ = GetWindowThreadProcessId(window, out uint process);
            if (!processes.Contains(process))
                return true;

            foreach (uint id in iconIds)
            {
                var icon = new Icon(window, process, id);
                if (TryGetBounds(icon, out _) && !icons.Contains(icon))
                    icons.Add(icon);
                if (icons.Count > 1)
                    return false;
            }
            return true;
        }
    }

    private static bool TryInvoke(Icon icon, CancellationToken token)
    {
        if (!TryGetBounds(icon, out var bounds))
            return false;

        var visibleButton = FindButton(taskbarClasses, NotificationButton, bounds) ??
            FindButton(overflowClasses, NotificationButton, bounds);
        if (visibleButton is not null)
            return InvokeAt(icon, bounds, visibleButton, token);

        // When an icon is collapsed, Shell_NotifyIconGetRect returns the overflow chevron's rectangle.
        var chevron = FindButton(taskbarClasses, SystemButton, bounds, OverflowButtonClass);
        if (chevron is null || !InvokeAt(icon, bounds, chevron, token))
            return false;

        bool invoked = false;
        try
        {
            for (int attempt = 0; attempt < 12; attempt++)
            {
                token.ThrowIfCancellationRequested();
                if (TryGetBounds(icon, out var openedBounds) && openedBounds != bounds &&
                    FindButton(overflowClasses, NotificationButton, openedBounds) is { } button)
                {
                    invoked = InvokeAt(icon, openedBounds, button, token);
                    return invoked;
                }
                if (token.WaitHandle.WaitOne(30))
                    token.ThrowIfCancellationRequested();
            }
            return false;
        }
        finally
        {
            if (!invoked && !token.IsCancellationRequested && FindVisibleRoots(overflowClasses).Any())
                Invoke(chevron, token);
        }
    }

    private static InvokePattern? FindButton(string[] rootClasses, string automationId, Bounds bounds, string? className = null)
    {
        var findId = new PropertyCondition(AutomationElement.AutomationIdProperty, automationId);
        InvokePattern? found = null;
        foreach (nint root in FindVisibleRoots(rootClasses))
        {
            var controls = AutomationElement.FromHandle(root).FindAll(TreeScope.Descendants, findId);
            foreach (AutomationElement control in controls)
            {
                var properties = control.Current;
                if (!properties.IsEnabled || properties.IsOffscreen || !bounds.Matches(properties.BoundingRectangle) ||
                    (className is not null && properties.ClassName != className) ||
                    !control.TryGetCurrentPattern(InvokePattern.Pattern, out object pattern))
                    continue;
                if (found is not null)
                    return null;
                found = (InvokePattern)pattern;
            }
        }
        return found;
    }

    private static IEnumerable<nint> FindVisibleRoots(string[] classes)
    {
        foreach (string className in classes)
        {
            nint window = 0;
            while ((window = FindWindowExW(0, window, className, null)) != 0)
                if (IsWindowVisible(window) && !IsHungAppWindow(window))
                    yield return window;
        }
    }

    private static bool InvokeAt(Icon icon, Bounds expected, InvokePattern button, CancellationToken token)
    {
        if (!TryGetBounds(icon, out var current) || current != expected)
            return false;
        Invoke(button, token);
        return true;
    }

    private static void Invoke(InvokePattern button, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        button.Invoke();
    }

    private static bool TryGetBounds(Icon icon, out Bounds bounds)
    {
        _ = GetWindowThreadProcessId(icon.Owner, out uint process);
        if (process == icon.Process)
        {
            var identifier = new IconIdentifier { Size = (uint)Marshal.SizeOf<IconIdentifier>(), Window = icon.Owner, Id = icon.Id };
            return Shell_NotifyIconGetRect(in identifier, out bounds) == 0 && bounds.Right > bounds.Left && bounds.Bottom > bounds.Top;
        }
        bounds = default;
        return false;
    }

    private readonly record struct Icon(nint Owner, uint Process, uint Id);

    [StructLayout(LayoutKind.Sequential)]
    private struct IconIdentifier
    {
        public uint Size;
        public nint Window;
        public uint Id;
        public Guid Guid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Bounds(int Left, int Top, int Right, int Bottom)
    {
        public bool Matches(System.Windows.Rect rectangle) => !rectangle.IsEmpty &&
            Math.Abs(rectangle.Left - Left) <= 1 && Math.Abs(rectangle.Top - Top) <= 1 &&
            Math.Abs(rectangle.Right - Right) <= 1 && Math.Abs(rectangle.Bottom - Bottom) <= 1;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindow(nint window, nint data);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumWindows(EnumWindow callback, nint data);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint FindWindowExW(nint parent, nint after, string? className, string? title);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint process);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsHungAppWindow(nint window);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int Shell_NotifyIconGetRect(in IconIdentifier identifier, out Bounds bounds);
}
