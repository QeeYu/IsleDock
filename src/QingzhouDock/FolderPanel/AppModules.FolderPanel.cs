using QingzhouDock.FolderPanel;

namespace QingzhouDock;

public sealed partial class AppModules
{
    static partial void RegisterFolderPanel(AppModules modules) => modules.CreateFolderPanel = context =>
    {
        var panel = new DockFolderPanel(context);
        panel.ScheduleWarmUp();
        return panel;
    };
}
