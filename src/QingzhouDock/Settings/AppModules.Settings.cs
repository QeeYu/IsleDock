using QingzhouDock.Settings;

namespace QingzhouDock;

public sealed partial class AppModules
{
    static partial void RegisterSettingsSurface(AppModules modules) =>
        modules.CreateSettings = context => new DockSettingsSurface(context);
}
