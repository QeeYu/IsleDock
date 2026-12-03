using System.Diagnostics;
using System.Windows;
using QingzhouDock.Configuration;
using QingzhouDock.Dock;
using QingzhouDock.FolderPanel;
using QingzhouDock.Infrastructure;
using QingzhouDock.Services;
using QingzhouDock.Settings;
using QingzhouDock.Shell;
using Forms = System.Windows.Forms;

namespace QingzhouDock;

public partial class App : Application
{
    private SingleInstance? instance;
    private Forms.NotifyIcon? tray;
    private System.Drawing.Icon? trayIcon;
    private DockMenuWindow? trayMenu;
    private IDockSurface? dock;
    private IFolderPanel? folderPanel;
    private ISettingsSurface? settings;
    private AppModules? modules;
    private ConfigurationSession? configuration;
    private WindowsSettingsRuntime? settingsRuntime;
    private bool taskbarReadOnly;
    private TranslucentTaskbar? taskbarSettings;
    private TaskbarController? taskbarController;
    private bool exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var profile = Environment.GetEnvironmentVariable("QINGZHOU_DOCK_PROFILE_DIRECTORY");
            var defaultProfile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(ConfigurationStore.DefaultDirectory));
            var hasProfileOverride = !string.IsNullOrWhiteSpace(profile);
            taskbarReadOnly = hasProfileOverride;
            var profileDirectory = hasProfileOverride ? Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile!)) : defaultProfile;
            var isolated = hasProfileOverride && e.Args.Contains("--isolated-profile", StringComparer.OrdinalIgnoreCase) &&
                !StringComparer.OrdinalIgnoreCase.Equals(profileDirectory, defaultProfile);
            instance = new SingleInstance(profileDirectory, defaultProfile, isolated);
            if (!instance.TryAcquire())
            {
                instance.NotifyPrimary();
                Shutdown();
                return;
            }

            instance.Listen(() => Dispatcher.BeginInvoke(ShowDock));
            var store = new ConfigurationStore(profileDirectory);
            var loaded = await store.LoadAsync();
            if (loaded.Status == ConfigurationLoadStatus.Empty)
                loaded = loaded with { Configuration = StarterDock.Create() };
            configuration = new ConfigurationSession(store, loaded);
            taskbarSettings = TranslucentTaskbar.ForProfile(profileDirectory);
            ApplyTheme();
            configuration.EffectiveChanged += (_, _) => ApplyTheme();
            modules = new AppModules();
            folderPanel = modules.CreateFolderPanel?.Invoke(new FolderPanelContext(
                configuration, modules.Directories, modules.Launcher, modules.Icons, modules.Menus, Notify, modules.Commands))
                ?? new UnavailableFolderPanel();
            dock = modules.CreateDock?.Invoke(new DockSurfaceContext(
                configuration, folderPanel, modules.Launcher, modules.Icons, ShowSettings, Notify,
                itemId => OpenSettings(itemId), modules.Commands))
                ?? new BootstrapDockSurface(ShowSettings);
            BuildTray();
            ShowDock();
            if (modules.Directories is WindowsDirectoryService directories)
            {
                DockConfiguration? lastWarmConfig = null;
                void WarmFolders()
                {
                    var config = configuration.Committed;
                    if (ReferenceEquals(config, lastWarmConfig))
                        return;
                    lastWarmConfig = config;
                    var bounds = dock.CurrentBounds;
                    if (bounds is null)
                    {
                        var display = Forms.Screen.AllScreens.FirstOrDefault(screen =>
                            string.Equals(screen.DeviceName, config.Layout.MonitorId, StringComparison.OrdinalIgnoreCase))
                            ?? Forms.Screen.PrimaryScreen;
                        if (display?.Bounds is { } screenBounds)
                            bounds = new(screenBounds.Left, screenBounds.Top, screenBounds.Right, screenBounds.Bottom);
                    }
                    int pixels = 0;
                    if (bounds is { } anchor)
                    {
                        var (_, scale) = PanelNative.GetMonitor(new(Guid.Empty, anchor, config.Layout.Edge), 0);
                        pixels = FolderViewport.IconPixels(config.Layout.FolderPanelIconSize, scale);
                    }
                    _ = directories.WarmPinnedFolders(config.Items, modules.Icons, pixels);
                }
                WarmFolders();
                configuration.EffectiveChanged += (_, _) => WarmFolders();
            }
            settingsRuntime = new WindowsSettingsRuntime(configuration, !string.IsNullOrWhiteSpace(profile),
                itemId =>
                {
                    if (itemId is null)
                        ShowDock();
                    else if (dock?.TryActivate(itemId.Value) != true)
                        Notify("暂时无法唤出该固定项目。");
                }, Notify);

            if (!taskbarReadOnly)
            {
                try { taskbarSettings.ImportLegacyIfMissing(); }
                catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception))
                {
                    Debug.WriteLine(exception);
                }
                taskbarController = new(taskbarSettings, Dispatcher);
                bool auto = configuration.Committed.Behavior.StartTaskbarEngineWithDock;
                if (auto && TaskbarRenderer.IsAvailable)
                    _ = taskbarController.SetEnabledAsync(true);
                configuration.EffectiveChanged += (_, _) =>
                {
                    bool committed = configuration.Committed.Behavior.StartTaskbarEngineWithDock;
                    if (auto == committed)
                        return;
                    auto = committed;
                    _ = taskbarController.SetEnabledAsync(auto);
                };
            }

            if (e.Args.Contains("--settings", StringComparer.OrdinalIgnoreCase) ||
                configuration.InitialLoad.Status is ConfigurationLoadStatus.RecoveredBackup or ConfigurationLoadStatus.RecoveredDefaults)
                ShowSettings();

            if (GetLoadNotice(configuration.InitialLoad.Status) is { } notice)
                Notify(notice);
        }
        catch (Exception exception)
        {
            Debug.WriteLine(exception);
            MessageBox.Show(String("StartupFailed"), String("AppName"), MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    internal static string String(string key) => (string)Current.FindResource(key);

    internal static string? GetLoadNotice(ConfigurationLoadStatus status) => status switch
    {
        ConfigurationLoadStatus.Migrated => String("ConfigurationMigrated"),
        ConfigurationLoadStatus.RecoveredBackup => String("ConfigurationRecoveredBackup"),
        ConfigurationLoadStatus.RecoveredDefaults => String("ConfigurationRecoveredDefaults"),
        ConfigurationLoadStatus.UnsupportedVersion => String("ConfigurationUnsupported"),
        ConfigurationLoadStatus.Unavailable => String("ConfigurationUnavailable"),
        _ => null
    };

    private void BuildTray()
    {
        using (var stream = GetResourceStream(new Uri("Resources/IsleDock.ico", UriKind.Relative)).Stream)
        using (var source = new System.Drawing.Icon(stream, 32, 32))
            trayIcon = (System.Drawing.Icon)source.Clone();
        tray = new Forms.NotifyIcon
        {
            Icon = trayIcon,
            Text = String("AppName"),
            Visible = true
        };
        tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Right && PanelNative.CursorPosition() is { } cursor)
                Dispatcher.BeginInvoke(() => ShowTrayMenu(cursor));
        };
        tray.MouseDoubleClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                LocateDock();
        };
    }

    private void ShowTrayMenu(ScreenPixelPoint cursor) => ShowTrayMenu(cursor,
    [
        new(String("TraySettings"), ShowSettings, Icon: "\uE713"),
        new("任务栏外观…", () => ShowTaskbarMenu(cursor), Icon: "\uE7F4"),
        new(String("TrayShow"), LocateDock, Icon: "\uE80F"),
        null,
        new(String("TrayExit"), () => Dispatcher.BeginInvoke(RequestExit), Icon: "\uE8BB")
    ]);

    private void ShowTaskbarMenu(ScreenPixelPoint cursor)
    {
        if (taskbarReadOnly || taskbarSettings is not { } taskbar || taskbarController is not { } controller)
        {
            OpenSettings(null, taskbar: true);
            return;
        }

        IReadOnlyList<DockMenuItem?> items;
        try
        {
            var scenes = TaskbarTrayMenu.Build(taskbar.Read(), (snapshot, edit) =>
            {
                try { taskbar.Save(snapshot, edit); }
                catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception)) { Notify(exception.Message); }
            }, scene => OpenSettings(null, taskbar: true, scene: scene));
            bool enabled = controller.Enabled;
            items = [new(enabled ? "暂停并恢复 Windows 外观" : "启用任务栏外观",
                () => _ = controller.SetEnabledAsync(!enabled), Enabled: TaskbarRenderer.IsAvailable), null, .. scenes];
        }
        catch (Exception exception) when (TranslucentTaskbar.IsSettingsError(exception))
        {
            items = [new("无法读取任务栏设置", Enabled: false),
                new("完整任务栏设置…", () => OpenSettings(null, taskbar: true), Icon: "\uE713")];
        }
        ShowTrayMenu(cursor, items);
    }

    private void ShowTrayMenu(ScreenPixelPoint cursor, IReadOnlyList<DockMenuItem?> items)
    {
        if (configuration is null)
            return;
        trayMenu?.Close();
        var effective = configuration.Effective;
        var dark = effective.Layout.Theme == DockTheme.Dark || effective.Layout.Theme == DockTheme.System && DockWindow.SystemPrefersDark();
        var menu = new DockMenuWindow(items,
            new System.Windows.Media.FontFamily("Segoe UI Variable, Microsoft YaHei UI, Segoe UI"), 13,
            dark, effective.Behavior.InterfaceAnimationReduced);
        trayMenu = menu;
        menu.Closed += (_, _) => { if (ReferenceEquals(trayMenu, menu)) trayMenu = null; };
        var (area, scale) = PanelNative.GetMonitor(new(Guid.Empty,
            new(cursor.X, cursor.Y, cursor.X + 1, cursor.Y + 1), DockEdge.Bottom), 0);
        menu.ShowAt(cursor, area, (uint)Math.Round(scale * 96));
    }

    private void ShowDock() => dock?.Show();

    private async void RequestExit()
    {
        if (exiting || settings?.TryCloseForExit() == false)
            return;
        exiting = true;
        if (taskbarController is { Enabled: true } controller)
            await Task.WhenAny(controller.SetEnabledAsync(false), Task.Delay(TimeSpan.FromSeconds(1)));
        Shutdown();
    }

    private void LocateDock()
    {
        ShowDock();
        if (dock?.CurrentBounds is not { } placement || configuration is null)
        {
            Notify("桌面栏暂时无法显示。回到桌面后可重试。");
            return;
        }

        var center = new System.Drawing.Point((placement.Left + placement.Right) / 2,
            (placement.Top + placement.Bottom) / 2);
        var screen = Forms.Screen.FromPoint(center);
        var index = Array.FindIndex(Forms.Screen.AllScreens, item => item.DeviceName == screen.DeviceName);
        string display = screen.Primary ? "主显示器" : index >= 0 ? $"显示器 {index + 1}" : "当前显示器";
        string edge = configuration.Effective.Layout.Edge switch
        {
            DockEdge.Top => "顶部",
            DockEdge.Left => "左侧",
            DockEdge.Right => "右侧",
            _ => "底部"
        };
        Notify($"桌面栏位于{display}{edge}。按 Win+D 回到桌面即可查看。");
    }

    private void ApplyTheme()
    {
        var theme = configuration?.Effective.Layout.Theme switch
        {
            DockTheme.Light => ThemeMode.Light,
            DockTheme.Dark => ThemeMode.Dark,
            _ => ThemeMode.System
        };
#pragma warning disable WPF0001 // The .NET 10 WPF Fluent theme API is marked experimental.
        if (ThemeMode != theme)
            ThemeMode = theme;
#pragma warning restore WPF0001
    }

    private void ShowSettings() => OpenSettings(null);

    private void OpenSettings(Guid? itemId, bool taskbar = false, string? scene = null)
    {
        if (configuration is null || modules is null)
            return;

        settings ??= modules.CreateSettings?.Invoke(new SettingsSurfaceContext(
            configuration, modules.Icons, Notify, settingsRuntime, taskbarReadOnly)
        {
            TaskbarSettings = taskbarSettings,
            TaskbarController = taskbarController
        }) ?? new BootstrapSettingsSurface(configuration);
        if (taskbar) settings.ShowTaskbar(scene);
        else if (itemId is { } item) settings.ShowItem(item);
        else settings.Show();
    }

    private void Notify(string message) =>
        tray?.ShowBalloonTip(4000, String("AppName"), message, Forms.ToolTipIcon.Info);

    protected override void OnExit(ExitEventArgs e)
    {
        taskbarController?.Dispose();
        tray?.Dispose();
        trayIcon?.Dispose();
        trayMenu?.Close();
        settings?.Dispose();
        settingsRuntime?.Dispose();
        dock?.Dispose();
        folderPanel?.Dispose();
        modules?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
