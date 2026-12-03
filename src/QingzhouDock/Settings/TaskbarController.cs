using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using QingzhouDock.Shell;

namespace QingzhouDock.Settings;

internal sealed class TaskbarController : IDisposable
{
    private const string Stopped = "任务栏外观已关闭。";
    private readonly ShellApartment apartment;
    private readonly TranslucentTaskbar settings;
    private readonly Dispatcher ui;
    private TaskbarWorker? worker;
    private string status = Stopped;
    private bool enabled;
    private bool disposed;

    internal TaskbarController(TranslucentTaskbar settings, Dispatcher ui)
    {
        this.settings = settings;
        this.ui = ui;
        apartment = new("IsleDock taskbar", () => worker?.Dispose());
        settings.Changed += OnSettingsChanged;
    }

    internal bool Enabled => enabled;
    internal string Status => status;
    internal event EventHandler? StatusChanged;

    internal async Task SetEnabledAsync(bool value)
    {
        if (disposed || !value && !enabled)
            return;
        if (value && !TaskbarRenderer.IsAvailable)
        {
            SetStatus("此版本没有适用于当前 Windows 的内置任务栏组件。");
            return;
        }
        enabled = value;
        SetStatus(value ? "正在连接系统任务栏…" : "正在恢复 Windows 外观…");
        try
        {
            var policy = value ? new TaskbarAppearancePolicy(settings.Read().Document) : null;
            await apartment.RunAsync(() =>
            {
                if (policy is null)
                    worker?.Stop();
                else
                {
                    worker ??= new TaskbarWorker(message => ui.BeginInvoke(() => SetStatus(message)));
                    worker.Start(policy, manual: true);
                }
                return true;
            }, CancellationToken.None);
            if (!value && !enabled)
                SetStatus(Stopped);
        }
        catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception) || exception is COMException or BadImageFormatException or EntryPointNotFoundException)
        {
            Debug.WriteLine(exception);
            if (enabled == value)
                SetStatus("任务栏外观无法应用。" + exception.Message);
        }
    }

    private async void OnSettingsChanged(object? sender, EventArgs args)
    {
        if (!enabled || disposed)
            return;
        try
        {
            var policy = new TaskbarAppearancePolicy(settings.Read().Document);
            await apartment.RunAsync(() =>
            {
                worker ??= new TaskbarWorker(message => ui.BeginInvoke(() => SetStatus(message)));
                worker.Start(policy, manual: false);
                return true;
            }, CancellationToken.None);
        }
        catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception) || exception is COMException or OperationCanceledException)
        {
            Debug.WriteLine(exception);
            if (enabled && !disposed)
                SetStatus("无法应用新的任务栏设置。" + exception.Message);
        }
    }

    private void SetStatus(string message)
    {
        if (disposed || status == message || !enabled && message.StartsWith("已接管", StringComparison.Ordinal))
            return;
        status = message;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        disposed = true;
        settings.Changed -= OnSettingsChanged;
        apartment.Dispose();
    }

    private sealed class TaskbarWorker : IDisposable
    {
        private static readonly Guid batteryId = new("e00958c0-c213-4ace-ac77-fecced2eeea5");
        private static readonly Guid energyId = new("550e8400-e29b-41d4-a716-446655440000");
        private const uint Foreground = 0x0003, MoveSizeEnd = 0x000B, MinimizeStart = 0x0016, MinimizeEnd = 0x0017;
        private const uint Destroy = 0x8001, Show = 0x8002, Hide = 0x8003, NameChange = 0x800C, Cloaked = 0x8017, Uncloaked = 0x8018;
        private readonly Action<string> report;
        private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
        private readonly DispatcherTimer refresh;
        private readonly DispatcherTimer health;
        private readonly WinEvent callback;
        private readonly List<nint> hooks = [];
        private readonly List<nint> power = [];
        private HashSet<nint> trackedWindows = [];
        private TaskbarAppearancePolicy? policy;
        private HwndSource? messages;
        private TaskbarLauncherVisibility? launcher;
        private TaskbarShellViews? shellViews;
        private TaskbarRenderer? renderer;
        private TaskbarShell.Taskbar connected;
        private uint observedShell;
        private uint failedShell;
        private readonly uint taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
        private TimeSpan? lastRestart;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private bool crashLoop, force, busy, external, battery, energy;
        private string? currentStatus;
        private Action? deferred;

        internal TaskbarWorker(Action<string> report)
        {
            this.report = report;
            callback = OnWinEvent;
            refresh = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(90) };
            refresh.Tick += (_, _) => { refresh.Stop(); Refresh(); };
            health = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(5) };
            health.Tick += (_, _) => Pulse();
        }

        internal void Start(TaskbarAppearancePolicy value, bool manual)
        {
            if (busy)
            {
                deferred = () => Start(value, manual);
                return;
            }
            bool changedHooks = policy is null || policy.WatchWindows != value.WatchWindows || policy.WatchLauncher != value.WatchLauncher ||
                policy.WatchTaskView != value.WatchTaskView || policy.WatchEnergy != value.WatchEnergy || policy.WatchWindowTitles != value.WatchWindowTitles;
            policy = value;
            if (manual)
            {
                crashLoop = false;
                lastRestart = null;
                failedShell = 0;
            }
            if (changedHooks)
                Subscribe();
            if (manual || !health.IsEnabled)
            {
                health.Start();
                Pulse();
            }
            QueueRefresh();
        }

        private void Subscribe()
        {
            Unsubscribe();
            messages = new HwndSource(new HwndSourceParameters("IsleDock.TaskbarMonitor")
            {
                WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080,
                Width = 0, Height = 0
            });
            messages.AddHook(OnMessage);
            if (policy!.WatchEnergy)
            {
                power.Add(RegisterPowerSettingNotification(messages.Handle, in batteryId, 0));
                power.Add(RegisterPowerSettingNotification(messages.Handle, in energyId, 0));
                if (GetSystemPowerStatus(out var current))
                    battery = current.SystemStatus != 0;
            }
            if (policy.WatchLauncher)
                launcher = TaskbarLauncherVisibility.TryCreate(QueueRefresh);
            if (policy.WatchLauncher || policy.WatchTaskView)
            {
                shellViews = TaskbarShellViews.TryCreate(QueueRefresh, policy.WatchLauncher, policy.WatchTaskView);
            }
            if (policy.WatchWindows || policy.WatchLauncher || policy.WatchTaskView && shellViews?.TaskViewVisible is null)
            {
                Hook(Foreground, Foreground);
                Hook(Destroy, Hide);
                Hook(Cloaked, Uncloaked);
            }
            if (policy.WatchWindows)
            {
                Hook(MinimizeStart, MinimizeEnd);
                Hook(MoveSizeEnd, MoveSizeEnd);
                if (policy.WatchWindowTitles)
                    Hook(NameChange, NameChange);
                Hook(0x800B, 0x800B);
            }
        }

        private void Unsubscribe()
        {
            shellViews?.Dispose();
            shellViews = null;
            launcher?.Dispose();
            launcher = null;
            foreach (var hook in hooks)
                _ = UnhookWinEvent(hook);
            hooks.Clear();
            foreach (var handle in power)
                if (handle != 0)
                    _ = UnregisterPowerSettingNotification(handle);
            power.Clear();
            if (messages is not null)
            {
                messages.RemoveHook(OnMessage);
                messages.Dispose();
                messages = null;
            }
            battery = energy = false;
        }

        private void Hook(uint first, uint last)
        {
            var hook = SetWinEventHook(first, last, 0, callback, 0, 0, 0x0002);
            if (hook != 0)
                hooks.Add(hook);
        }

        private void OnWinEvent(nint _, uint kind, nint window, int objectId, int child, uint thread, uint time)
        {
            if (objectId == 0 && child == 0 && (kind == Destroy ? trackedWindows.Contains(window) : TaskbarShell.IsTopLevel(window)))
                QueueRefresh();
        }

        private nint OnMessage(nint _, int msg, nint wParam, nint lParam, ref bool handled)
        {
            if (msg == (int)taskbarCreated || msg is 0x007E or 0x001A or 0x031A or 0x0320)
            {
                force = true;
                QueueRefresh();
            }
            else if (msg == 0x0218 && wParam == 0x8013 && lParam != 0 && Marshal.ReadInt32(lParam, 16) == 4)
            {
                var id = Marshal.PtrToStructure<Guid>(lParam);
                bool active = Marshal.ReadInt32(lParam, 20) != 0;
                if (id == batteryId)
                    battery = active;
                else if (id == energyId)
                    energy = active;
                QueueRefresh();
            }
            return 0;
        }

        private void Pulse()
        {
            bool conflict = TaskbarShell.AnotherEngineRunning();
            if (external != conflict || renderer is null || TaskbarShell.Primary() != connected)
            {
                external = conflict;
                QueueRefresh();
            }
        }

        private void QueueRefresh()
        {
            if (!dispatcher.CheckAccess())
            {
                _ = dispatcher.BeginInvoke(DispatcherPriority.Background, QueueRefresh);
                return;
            }
            if (policy is not null && !refresh.IsEnabled)
                refresh.Start();
        }

        private void Refresh()
        {
            if (policy is not { } active || busy)
                return;
            busy = true;
            try
            {
                if (external)
                {
                    Drop(restore: true);
                    SetStatus("检测到 TranslucentTB 正在运行。退出它后，泊屿会尝试接管。");
                    return;
                }
                if (!TaskbarRenderer.IsAvailable)
                {
                    SetStatus("此版本没有适用于当前 Windows 的内置任务栏组件。");
                    return;
                }
                var primary = TaskbarShell.Primary();
                if (primary.Handle == 0 || primary.Monitor == 0)
                {
                    SetStatus("正在等待 Windows 任务栏就绪…");
                    return;
                }
                if (primary.ProcessId != observedShell)
                {
                    if (observedShell != 0)
                    {
                        var now = clock.Elapsed;
                        crashLoop |= lastRestart is { } previous && now - previous < TimeSpan.FromSeconds(30);
                        lastRestart = now;
                        Drop(restore: false);
                    }
                    observedShell = primary.ProcessId;
                }
                if (crashLoop)
                {
                    SetStatus("资源管理器连续重启，泊屿已暂停任务栏效果。可在任务栏设置中手动重试。");
                    return;
                }
                if (failedShell == primary.ProcessId)
                    return;
                if (renderer is null)
                {
                    if (!TaskbarShell.IsCurrentSystemTaskbar(primary))
                    {
                        SetStatus("正在等待 Windows 11 的 XAML 任务栏就绪。");
                        return;
                    }
                    SetStatus("正在连接系统任务栏…");
                    renderer = TaskbarRenderer.Attach(primary);
                }
                if (deferred is not null)
                    return;
                connected = primary;
                var snapshot = TaskbarShell.Capture(primary, active, launcher?.Visible, shellViews?.SearchVisible, shellViews?.TaskViewVisible);
                trackedWindows = snapshot.TrackedWindows;
                renderer.ForgetMissing(snapshot.Bars.Select(bar => bar.Handle));
                bool reapply = force;
                force = false;
                foreach (var bar in snapshot.Bars)
                {
                    var windows = snapshot.Windows.GetValueOrDefault(bar.Monitor);
                    var appearance = active.Resolve(battery || energy, snapshot.TaskView, snapshot.Start == bar.Monitor,
                        snapshot.Search == bar.Monitor, windows.Maximized, windows.Visible, windows.Foreground);
                    renderer.Apply(bar.Handle, appearance, reapply);
                }
                SetStatus("已接管系统任务栏。");
            }
            catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception) || exception is COMException or BadImageFormatException or EntryPointNotFoundException)
            {
                Debug.WriteLine(exception);
                failedShell = observedShell;
                Drop(restore: true);
                string detail = (uint)exception.HResult switch
                {
                    0x80070666 => "当前资源管理器里已有不同版本的任务栏组件。下一次登录 Windows 后可重试。",
                    0x8000000E => "当前资源管理器里的任务栏组件仍由另一实例管理。请退出它后重试。",
                    _ => $"任务栏组件连接或应用失败（0x{exception.HResult:X8}）。可手动重试。"
                };
                SetStatus(detail);
            }
            finally
            {
                busy = false;
                Action? next = deferred;
                deferred = null;
                next?.Invoke();
            }
        }

        internal void Stop()
        {
            if (busy)
            {
                deferred = Stop;
                return;
            }
            policy = null;
            refresh.Stop();
            health.Stop();
            Unsubscribe();
            trackedWindows.Clear();
            Drop(restore: true);
            currentStatus = null;
        }

        private void Drop(bool restore)
        {
            if (renderer is not { } old)
                return;
            renderer = null;
            connected = default;
            try { if (restore) old.Restore(); }
            catch (COMException exception) { Debug.WriteLine(exception); }
            finally { old.Dispose(); }
        }

        private void SetStatus(string value)
        {
            if (currentStatus == value)
                return;
            currentStatus = value;
            report(value);
        }

        public void Dispose() => Stop();

        [StructLayout(LayoutKind.Sequential)]
        private struct PowerStatus
        {
            internal byte AcLine, BatteryFlag, BatteryPercent, SystemStatus;
            internal uint Life, FullLife;
        }
        private delegate void WinEvent(nint hook, uint kind, nint window, int objectId, int child, uint thread, uint time);
        [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint first, uint last, nint module, WinEvent callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
        [DllImport("user32.dll")] private static extern nint RegisterPowerSettingNotification(nint window, in Guid setting, uint flags);
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(nint handle);
        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string name);
        [DllImport("kernel32.dll")] private static extern bool GetSystemPowerStatus(out PowerStatus status);
    }
}
