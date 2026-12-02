using System.Windows;
using System.Windows.Controls;
using QingzhouDock.Configuration;

namespace QingzhouDock.Settings;

internal sealed partial class DockSettingsSurface
{
    private void AddBackupCard(StackPanel page)
    {
        var backup = new DockPanel { Margin = new Thickness(0, 8, 0, 8) };
        var restore = ActionButton("恢复上一份备份", () => _ = RestoreAsync());
        restore.IsEnabled = context.Configuration.InitialLoad.CanWrite;
        restore.Margin = new Thickness(12, 0, 0, 0);
        restore.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(restore, System.Windows.Controls.Dock.Right);
        backup.Children.Add(restore);
        var description = Text("恢复上一份有效配置，当前保存的配置将成为下一份备份。", 13, muted: true);
        description.VerticalAlignment = VerticalAlignment.Center;
        backup.Children.Add(description);
        AddSection(page, "配置备份", backup);
    }

    private async Task RestoreAsync()
    {
        if (busy || confirmationOpen || !Confirm(HasUnsavedChanges
            ? "恢复上一份备份会放弃未保存的更改。仍要恢复吗？"
            : "要恢复上一份备份吗？当前保存的设置将成为下一份备份。"))
            return;
        SetBusy(true, "正在恢复备份…");
        SettingsChangeStatus result = await context.Configuration.RestoreBackupAsync(edit);
        SetBusy(false, null);
        if (result == SettingsChangeStatus.Applied)
        {
            needsInitialSave = false;
            Reset("上一份配置已恢复。");
        }
        else ShowStatus(ResultText(result));
    }

}
