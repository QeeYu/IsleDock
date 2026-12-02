using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using QingzhouDock.Configuration;

var tempRoot = Path.GetFullPath(Path.GetTempPath());
var root = Path.GetFullPath(Path.Combine(tempRoot, "QingzhouDock-Checks-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
try
{
    await CheckConfigurationAsync(root);
    if (args is ["--smoke-app", var appPath])
        await CheckApplicationAsync(Path.GetFullPath(appPath), root);
}
finally
{
    if (string.Equals(Path.GetDirectoryName(root), Path.TrimEndingDirectorySeparator(tempRoot),
        StringComparison.OrdinalIgnoreCase))
    {
        Directory.Delete(root, recursive: true);
    }
}

static async Task CheckConfigurationAsync(string root)
{
    var store = new ConfigurationStore(Path.Combine(root, "persistence"));
    var blank = await store.LoadAsync();
    Check(blank.Status == ConfigurationLoadStatus.Empty && blank.Configuration.Items.IsEmpty &&
        !File.Exists(store.ConfigurationPath), "Empty profile starts without writing a file");
    Check(await store.SaveAsync(blank.Configuration) == ConfigurationSaveStatus.Saved &&
        File.Exists(store.ConfigurationPath) && !File.Exists(store.BackupPath), "First save");
    Check((await store.RestoreBackupAsync()).Status == ConfigurationSaveStatus.BackupUnavailable,
        "Restore reports a missing backup");

    var fixtures = Path.Combine(AppContext.BaseDirectory, "Fixtures");
    File.Copy(Path.Combine(fixtures, "config.v1.json"), store.ConfigurationPath, overwrite: true);
    var versionOne = await store.LoadAsync();
    var shortcut = versionOne.Configuration.Items[1];
    Check(versionOne.Status == ConfigurationLoadStatus.Migrated &&
        versionOne.Configuration.SchemaVersion == DockConfiguration.CurrentSchemaVersion &&
        shortcut.Id == Guid.Parse("13530000-2026-4029-8029-000000000004") &&
        shortcut.Source.Path!.EndsWith(".lnk") && shortcut.Launch.Target!.EndsWith(".exe") &&
        shortcut.Launch.Arguments == "--demo" && shortcut.Launch.WorkingDirectory is not null,
        "Migration preserves stable IDs and both shortcut identities");
    Check(await store.SaveAsync(versionOne.Configuration) == ConfigurationSaveStatus.Saved &&
        File.ReadAllText(store.BackupPath).Contains("\"schemaVersion\": 1"), "Migration save leaves the old backup");

    File.Copy(Path.Combine(fixtures, "config.v2.json"), store.ConfigurationPath, overwrite: true);
    var sample = await store.LoadAsync();
    Check(sample.Status == ConfigurationLoadStatus.Loaded && sample.Configuration.Items.Length == 10 &&
        sample.Configuration.Items[^1].Source.KnownLocation == DockKnownLocation.RecycleBin,
        "Public fixture includes all ten items");
    using (var names = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(fixtures, "directory-samples.json"))))
    {
        Check(names.RootElement.GetProperty("directories").EnumerateObject()
            .Select(directory => directory.Value.GetArrayLength()).SequenceEqual([20, 27, 7, 2, 15]),
            "Directory fixture counts match the trial matrix");
    }

    var session = new ConfigurationSession(store, sample);
    var edit = session.BeginEdit();
    var rearranged = edit.Configuration with { Items = [.. edit.Configuration.Items.Reverse()] };
    var original = await File.ReadAllBytesAsync(store.ConfigurationPath);
    Check(session.Preview(edit, rearranged) == SettingsChangeStatus.Applied &&
        session.Effective.Items[0] == rearranged.Items[0] && session.Committed == sample.Configuration &&
        original.SequenceEqual(File.ReadAllBytes(store.ConfigurationPath)), "Preview applies in memory");
    Check(session.CancelPreview(edit) == SettingsChangeStatus.Canceled && session.Effective == sample.Configuration,
        "Cancel restores the committed layout");
    Check(await session.CommitAsync(edit, rearranged) == SettingsChangeStatus.Applied &&
        session.Preview(edit, rearranged) == SettingsChangeStatus.Stale, "Commit rejects old edit revisions");

    var restart = new ConfigurationStore(Path.GetDirectoryName(store.ConfigurationPath)!);
    Check((await restart.LoadAsync()).Configuration.Items.Select(item => item.Id)
        .SequenceEqual(rearranged.Items.Select(item => item.Id)), "New store preserves saved order and IDs");

    var primary = await File.ReadAllBytesAsync(store.ConfigurationPath);
    var backup = await File.ReadAllBytesAsync(store.BackupPath);
    await File.WriteAllTextAsync(store.ConfigurationPath + ".interrupted.tmp", "{");
    Check((await restart.LoadAsync()).Status == ConfigurationLoadStatus.Loaded,
        "Startup ignores staged output from an interrupted write");
    using (new FileStream(store.ConfigurationPath, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        Check(await store.SaveAsync(sample.Configuration) == ConfigurationSaveStatus.Unavailable,
            "Locked destination prevents the replacement");
    }
    Check(primary.SequenceEqual(File.ReadAllBytes(store.ConfigurationPath)) &&
        backup.SequenceEqual(File.ReadAllBytes(store.BackupPath)), "Failed replacement preserves both files");

    Check(await store.SaveAsync(sample.Configuration, new CancellationToken(canceled: true))
        == ConfigurationSaveStatus.Canceled, "Canceled write returns a cancellation result");

    var restoreEdit = session.BeginEdit();
    Check(await session.RestoreBackupAsync(restoreEdit) == SettingsChangeStatus.Applied &&
        session.Committed.Items[0].Id == sample.Configuration.Items[0].Id &&
        session.Effective == session.Committed &&
        await session.RestoreBackupAsync(restoreEdit) == SettingsChangeStatus.Stale,
        "Confirmed restore updates the window and rejects stale edits");
    Check(await session.RestoreBackupAsync(session.BeginEdit()) == SettingsChangeStatus.Applied &&
        session.Effective.Items[0].Id == rearranged.Items[0].Id &&
        (await restart.LoadAsync()).Configuration.Items[0].Id == rearranged.Items[0].Id,
        "Replacing a valid main file retains it as the next restore point");
    backup = await File.ReadAllBytesAsync(store.BackupPath);

    await File.WriteAllTextAsync(store.ConfigurationPath, "{");
    var recovered = await restart.LoadAsync();
    Check(recovered.Status == ConfigurationLoadStatus.RecoveredBackup &&
        recovered.Configuration.Items.Select(item => item.Id).SequenceEqual(sample.Configuration.Items.Select(item => item.Id)),
        "Malformed primary loads the previous successful configuration");
    Check(await restart.SaveAsync(recovered.Configuration) == ConfigurationSaveStatus.Saved &&
        (await restart.LoadAsync()).Status == ConfigurationLoadStatus.Loaded &&
        backup.SequenceEqual(File.ReadAllBytes(restart.BackupPath)), "Recovery save preserves the valid backup");
    await File.WriteAllTextAsync(store.ConfigurationPath, "{");
    await File.WriteAllTextAsync(store.BackupPath, "{");
    Check((await restart.LoadAsync()).Status == ConfigurationLoadStatus.RecoveredDefaults,
        "Malformed primary and backup produce a reported blank recovery");
    await File.WriteAllTextAsync(store.ConfigurationPath, "{\"schemaVersion\":99}");
    Check((await restart.LoadAsync()) is { Status: ConfigurationLoadStatus.UnsupportedVersion, CanWrite: false } &&
        await restart.SaveAsync(rearranged) == ConfigurationSaveStatus.UnsupportedVersion &&
        await File.ReadAllTextAsync(store.ConfigurationPath) == "{\"schemaVersion\":99}",
        "Future schema protects the existing file");
}

static async Task CheckApplicationAsync(string appPath, string root)
{
    var profile = Path.Combine(root, "application");
    var start = new ProcessStartInfo(appPath) { UseShellExecute = false };
    start.ArgumentList.Add("--isolated-profile");
    start.ArgumentList.Add("--settings");
    start.Environment["QINGZHOU_DOCK_PROFILE_DIRECTORY"] = profile;
    using var first = Process.Start(start)!;
    try
    {
        var settings = await WaitForSettingsAsync(first);
        Check(!File.Exists(Path.Combine(profile, "config.json")), "WPF starts with an unsaved starter profile");
        InvokeButton(settings, "保存设置");
        await WaitUntilAsync(() => File.Exists(Path.Combine(profile, "config.json")), "First application save");
        await WaitUntilAsync(() => settings.FindFirst(TreeScope.Descendants, new PropertyCondition(
            AutomationElement.NameProperty, "设置已保存。")) is not null, "First application save completes in the settings window");
        var saved = await new ConfigurationStore(profile).LoadAsync();
        Check(saved.Configuration.Layout.BackgroundOpacity == 0 &&
            saved.Configuration.Items.Any(item => item.Source.KnownLocation == DockKnownLocation.RecycleBin),
            "First run persists a transparent starter Dock with the Recycle Bin");
        var window = (WindowPattern)settings.GetCurrentPattern(WindowPattern.Pattern);
        window.Close();
        await WaitUntilAsync(() => FindSettings(first) is null, "Settings window hides when closed");
        Check(!first.HasExited, "Closing settings keeps the Dock process running");

        using var second = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await second.WaitForExitAsync(timeout.Token);
        Check(second.ExitCode == 0 && !first.HasExited && FindSettings(first) is null,
            "Duplicate process exits without opening another settings window");
    }
    finally
    {
        await StopAsync(first);
    }

    var store = new ConfigurationStore(profile);
    File.Copy(store.ConfigurationPath, store.BackupPath);
    await File.WriteAllTextAsync(store.ConfigurationPath, "{");
    using var recovered = Process.Start(start)!;
    try
    {
        var settings = await WaitForSettingsAsync(recovered);
        Check(settings.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty,
            "当前配置无法读取，已载入备份。")) is not null, "WPF shows the backup recovery notice");
        InvokeButton(settings, "保存设置");
        await WaitUntilAsync(() => store.LoadAsync().GetAwaiter().GetResult().Status == ConfigurationLoadStatus.Loaded,
            "The recovery save repairs the main configuration");
    }
    finally
    {
        await StopAsync(recovered);
    }
}

static async Task<AutomationElement> WaitForSettingsAsync(Process process)
{
    AutomationElement? settings = null;
    await WaitUntilAsync(() => (settings = FindSettings(process)) is not null, "Settings window");
    return settings!;
}

static AutomationElement? FindSettings(Process process) => process.HasExited ? null :
    AutomationElement.RootElement.FindFirst(TreeScope.Children,
        new AndCondition(
            new PropertyCondition(AutomationElement.ProcessIdProperty, process.Id),
            new PropertyCondition(AutomationElement.NameProperty, "轻舟 Dock 设置"),
            new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));

static async Task StopAsync(Process process)
{
    if (!process.HasExited)
        process.Kill();
    await process.WaitForExitAsync();
}

static void InvokeButton(AutomationElement window, string name)
{
    var button = window.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, name));
    if (button?.GetCurrentPattern(InvokePattern.Pattern) is not InvokePattern invoke)
        throw new InvalidOperationException("Button was unavailable: " + name);
    invoke.Invoke();
}

static async Task WaitUntilAsync(Func<bool> condition, string operation)
{
    var elapsed = Stopwatch.StartNew();
    while (!condition())
    {
        if (elapsed.Elapsed > TimeSpan.FromSeconds(10))
            throw new TimeoutException(operation);
        await Task.Delay(75);
    }
}

static void Check(bool condition, string name)
{
    if (!condition)
        throw new InvalidOperationException("FAIL: " + name);
    Console.WriteLine("PASS: " + name);
}
