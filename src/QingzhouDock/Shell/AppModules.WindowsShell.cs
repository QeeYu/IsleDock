using QingzhouDock.Shell;

namespace QingzhouDock;

public sealed partial class AppModules
{
    static partial void RegisterWindowsShell(AppModules modules)
    {
        modules.Launcher = new WindowsShellLaunchService();
        modules.Directories = new WindowsDirectoryService();
        modules.Icons = new WindowsShellIconService();
        modules.Commands = new WindowsDockShellCommands();
        // The current Windows 11 menu contract returns Unavailable until a modern host is verified.
    }
}
