using QingzhouDock.Dock;

namespace QingzhouDock;

public sealed partial class AppModules
{
    static partial void RegisterDockSurface(AppModules modules)
    {
        modules.CreateDock = context => new DesktopDockSurface(context);
    }
}
