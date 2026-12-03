using QingzhouDock.Configuration;
using QingzhouDock.Services;
using QingzhouDock.Settings;

namespace QingzhouDock;

public sealed partial class AppModules : IDisposable
{
    public AppModules()
    {
        RegisterWindowsShell(this);
        RegisterDockSurface(this);
        RegisterFolderPanel(this);
        RegisterSettingsSurface(this);
    }

    public IShellLaunchService Launcher { get; set; } = UnavailableServices.Instance;
    public IDirectoryService Directories { get; set; } = UnavailableServices.Instance;
    public IShellIconService Icons { get; set; } = UnavailableServices.Instance;
    public IShellMenuService Menus { get; set; } = UnavailableServices.Instance;
    public IDockShellCommands? Commands { get; set; }
    public Func<DockSurfaceContext, IDockSurface>? CreateDock { get; set; }
    public Func<FolderPanelContext, IFolderPanel>? CreateFolderPanel { get; set; }
    public Func<SettingsSurfaceContext, ISettingsSurface>? CreateSettings { get; set; }

    public void Dispose()
    {
        object?[] services = [Launcher, Directories, Icons, Menus, Commands];
        foreach (var service in services.OfType<IDisposable>().Distinct<IDisposable>(ReferenceEqualityComparer.Instance))
            service.Dispose();
    }

    static partial void RegisterWindowsShell(AppModules modules);
    static partial void RegisterDockSurface(AppModules modules);
    static partial void RegisterFolderPanel(AppModules modules);
    static partial void RegisterSettingsSurface(AppModules modules);
}

public sealed record DockSurfaceContext(
    ConfigurationSession Configuration,
    IFolderPanel FolderPanel,
    IShellLaunchService Launcher,
    IShellIconService Icons,
    Action ShowSettings,
    Action<string> Notify,
    Action<Guid>? EditItem = null,
    IDockShellCommands? Commands = null);

public sealed record FolderPanelContext(
    ConfigurationSession Configuration,
    IDirectoryService Directories,
    IShellLaunchService Launcher,
    IShellIconService Icons,
    IShellMenuService Menus,
    Action<string> Notify,
    IDockShellCommands? Commands = null);

public sealed record SettingsSurfaceContext(
    ConfigurationSession Configuration, IShellIconService Icons, Action<string> Notify,
    WindowsSettingsRuntime? Runtime = null, bool TaskbarReadOnly = false)
{
    internal TranslucentTaskbar? TaskbarSettings { get; init; }
    internal TaskbarController? TaskbarController { get; init; }
}
