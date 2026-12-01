using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using QingzhouDock.Configuration;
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
    private ContextMenu? trayMenu;
    private IDockSurface? dock;
    private IFolderPanel? folderPanel;
    private ISettingsSurface? settings;
    private AppModules? modules;
    private ConfigurationSession? configuration;
    private WindowsSettingsRuntime? settingsRuntime;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        try
        {
            var profile = Environment.GetEnvironmentVariable("QINGZHOU_DOCK_PROFILE_DIRECTORY");
            var profileDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(
                string.IsNullOrWhiteSpace(profile) ? ConfigurationStore.DefaultDirectory : profile));

            instance = new SingleInstance(profileDirectory);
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
        trayMenu = new ContextMenu
        {
            Placement = PlacementMode.MousePoint,
            StaysOpen = false,
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI Variable, Microsoft YaHei UI, Segoe UI"),
            MinWidth = 172
        };
        AddTrayItem("TrayShow", "\uE80F", LocateDock);
        AddTrayItem("TraySettings", "\uE713", ShowSettings);
        trayMenu.Items.Add(new Separator());
        AddTrayItem("TrayExit", "\uE8BB", () => Dispatcher.BeginInvoke(() => Shutdown()));
        using (var stream = GetResourceStream(new Uri("Resources/QingzhouDock.ico", UriKind.Relative)).Stream)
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
            if (args.Button == Forms.MouseButtons.Right)
                Dispatcher.BeginInvoke(() => { if (trayMenu is not null) trayMenu.IsOpen = true; });
        };
        tray.DoubleClick += (_, _) => LocateDock();
    }

    private void AddTrayItem(string label, string icon, Action invoke)
    {
        var item = new MenuItem
        {
            Header = String(label),
            MinHeight = 32,
            Icon = new TextBlock
            {
                FontFamily = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Text = icon
            }
        };
        item.Click += (_, _) => invoke();
        trayMenu?.Items.Add(item);
    }

    private void ShowDock() => dock?.Show();

    private void LocateDock()
    {
        ShowDock();
        if (dock?.CurrentBounds is not { } placement || configuration is null)
        {
            Notify("桌面栏当前无法显示。请退出全屏，再试一次。");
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

    private void OpenSettings(Guid? itemId)
    {
        if (configuration is null || modules is null)
            return;

        settings ??= modules.CreateSettings?.Invoke(new SettingsSurfaceContext(
            configuration, modules.Icons, Notify, settingsRuntime)) ?? new BootstrapSettingsSurface(configuration);
        if (itemId is { } item) settings.ShowItem(item);
        else settings.Show();
    }

    private void Notify(string message) =>
        tray?.ShowBalloonTip(4000, String("AppName"), message, Forms.ToolTipIcon.Info);

    protected override void OnExit(ExitEventArgs e)
    {
        tray?.Dispose();
        trayIcon?.Dispose();
        if (trayMenu is not null) trayMenu.IsOpen = false;
        settings?.Dispose();
        settingsRuntime?.Dispose();
        dock?.Dispose();
        folderPanel?.Dispose();
        modules?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
