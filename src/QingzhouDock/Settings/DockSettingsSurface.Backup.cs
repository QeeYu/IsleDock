using System.Windows.Controls;
using QingzhouDock.Configuration;

namespace QingzhouDock.Settings;

internal sealed partial class DockSettingsSurface
{
    private void AddBackupCard(StackPanel page)
    {
        var backup = Column();
        backup.Children.Add(Text("恢复备份", 17, heading: true));
        backup.Children.Add(Text("恢复上一份有效配置，当前保存的配置将成为下一份备份。", muted: true));
        var backupActions = Actions();
        var restore = ActionButton("恢复上一份备份", () => _ = RestoreAsync());
        restore.IsEnabled = context.Configuration.InitialLoad.CanWrite;
        backupActions.Children.Add(restore);
        backup.Children.Add(backupActions);
        page.Children.Add(Card(backup));
    }

    private async Task RestoreAsync()
    {
        if (busy) return;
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
