namespace QingzhouDock.Configuration;

public enum SettingsChangeStatus
{
    Applied, Canceled, Stale, Busy, Invalid, ReadOnly, Failed, BackupUnavailable
}

public sealed record SettingsEdit(Guid Id, long Revision, DockConfiguration Configuration);

// Use on the WPF dispatcher. UI subscribers receive changes on that same dispatcher.
public sealed class ConfigurationSession(ConfigurationStore store, ConfigurationLoadResult initial)
{
    private long revision;
    private Guid? previewOwner;
    private bool committing;

    public DockConfiguration Committed { get; private set; } = initial.Configuration;
    public DockConfiguration Effective { get; private set; } = initial.Configuration;
    public ConfigurationLoadResult InitialLoad { get; } = initial;

    public event EventHandler? EffectiveChanged;

    public SettingsEdit BeginEdit() => new(Guid.NewGuid(), revision, Committed);

    public SettingsChangeStatus Preview(SettingsEdit edit, DockConfiguration configuration)
    {
        var state = CanChange(edit);
        if (state != SettingsChangeStatus.Applied)
            return state;
        if (!ConfigurationValidation.IsValid(configuration))
            return SettingsChangeStatus.Invalid;

        previewOwner = edit.Id;
        SetEffective(configuration);
        return SettingsChangeStatus.Applied;
    }

    public SettingsChangeStatus CancelPreview(SettingsEdit edit)
    {
        if (edit.Revision != revision || previewOwner != edit.Id)
            return SettingsChangeStatus.Stale;

        if (committing)
            return SettingsChangeStatus.Busy;

        previewOwner = null;
        SetEffective(Committed);
        return SettingsChangeStatus.Canceled;
    }

    public Task<SettingsChangeStatus> CommitAsync(
        SettingsEdit edit, DockConfiguration configuration, CancellationToken cancellationToken = default) =>
        ApplyAsync(edit, async () => new(await store.SaveAsync(configuration, cancellationToken), configuration));

    // After the user confirms, promote the valid backup and retain the replaced configuration as the backup.
    public Task<SettingsChangeStatus> RestoreBackupAsync(SettingsEdit edit, CancellationToken cancellationToken = default) =>
        ApplyAsync(edit, () => store.RestoreBackupAsync(cancellationToken));

    private async Task<SettingsChangeStatus> ApplyAsync(
        SettingsEdit edit, Func<Task<ConfigurationWriteResult>> write)
    {
        var state = CanChange(edit);
        if (state != SettingsChangeStatus.Applied)
            return state;

        if (!InitialLoad.CanWrite)
            return SettingsChangeStatus.ReadOnly;

        committing = true;
        ConfigurationWriteResult result;
        try
        {
            result = await write();
            if (result is { Status: ConfigurationSaveStatus.Saved, Configuration: { } configuration })
            {
                Committed = configuration;
                revision++;
                previewOwner = null;
            }
        }
        finally
        {
            committing = false;
        }

        if (result.Status == ConfigurationSaveStatus.Saved)
            SetEffective(Committed);

        return result.Status switch
        {
            ConfigurationSaveStatus.Saved => SettingsChangeStatus.Applied,
            ConfigurationSaveStatus.Canceled => SettingsChangeStatus.Canceled,
            ConfigurationSaveStatus.Invalid => SettingsChangeStatus.Invalid,
            ConfigurationSaveStatus.UnsupportedVersion => SettingsChangeStatus.ReadOnly,
            ConfigurationSaveStatus.BackupUnavailable => SettingsChangeStatus.BackupUnavailable,
            _ => SettingsChangeStatus.Failed
        };
    }

    private SettingsChangeStatus CanChange(SettingsEdit edit)
    {
        if (edit.Revision != revision || (previewOwner is { } owner && owner != edit.Id))
            return SettingsChangeStatus.Stale;

        if (committing)
            return SettingsChangeStatus.Busy;

        return SettingsChangeStatus.Applied;
    }

    private void SetEffective(DockConfiguration configuration)
    {
        Effective = configuration;
        EffectiveChanged?.Invoke(this, EventArgs.Empty);
    }
}
