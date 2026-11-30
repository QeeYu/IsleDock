using System.Collections.Immutable;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QingzhouDock.Configuration;

public enum ConfigurationLoadStatus
{
    Empty, Loaded, Migrated, RecoveredBackup, RecoveredDefaults, UnsupportedVersion, Unavailable
}

public sealed record ConfigurationLoadResult(
    DockConfiguration Configuration,
    ConfigurationLoadStatus Status,
    bool CanWrite = true);

public enum ConfigurationSaveStatus { Saved, Invalid, Canceled, UnsupportedVersion, Unavailable, BackupUnavailable }

public sealed record ConfigurationWriteResult(ConfigurationSaveStatus Status, DockConfiguration? Configuration);

public sealed class ConfigurationStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly string directory;

    public ConfigurationStore(string directory)
    {
        this.directory = Path.GetFullPath(directory);
        ConfigurationPath = Path.Combine(this.directory, "config.json");
        BackupPath = ConfigurationPath + ".bak";
    }

    public string ConfigurationPath { get; }
    public string BackupPath { get; }

    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "QingzhouDock");

    public async Task<ConfigurationLoadResult> LoadAsync(CancellationToken cancellationToken = default)
    {
        var primary = await ReadAsync(ConfigurationPath, cancellationToken).ConfigureAwait(false);
        if (primary.Configuration is { } configuration)
        {
            return new(configuration, primary.State == DocumentState.Migrated
                ? ConfigurationLoadStatus.Migrated
                : ConfigurationLoadStatus.Loaded);
        }

        if (primary.State == DocumentState.Future)
            return new(DockConfiguration.Empty, ConfigurationLoadStatus.UnsupportedVersion, CanWrite: false);

        var backup = await ReadAsync(BackupPath, cancellationToken).ConfigureAwait(false);
        if (backup.Configuration is { } recovered)
        {
            return new(recovered, ConfigurationLoadStatus.RecoveredBackup,
                CanWrite: primary.State != DocumentState.Inaccessible);
        }

        if (backup.State == DocumentState.Future)
            return new(DockConfiguration.Empty, ConfigurationLoadStatus.UnsupportedVersion, CanWrite: false);

        if (primary.State == DocumentState.Inaccessible || backup.State == DocumentState.Inaccessible)
            return new(DockConfiguration.Empty, ConfigurationLoadStatus.Unavailable, CanWrite: false);

        return new(DockConfiguration.Empty,
            primary.State == DocumentState.Missing && backup.State == DocumentState.Missing
                ? ConfigurationLoadStatus.Empty
                : ConfigurationLoadStatus.RecoveredDefaults);
    }

    public async Task<ConfigurationSaveStatus> SaveAsync(
        DockConfiguration configuration, CancellationToken cancellationToken = default)
    {
        if (!ConfigurationValidation.IsValid(configuration))
            return ConfigurationSaveStatus.Invalid;

        return (await WriteAsync(configuration, cancellationToken).ConfigureAwait(false)).Status;
    }

    public async Task<ConfigurationWriteResult> RestoreBackupAsync(CancellationToken cancellationToken = default)
    {
        var result = await WriteAsync(null, cancellationToken).ConfigureAwait(false);
        return new(result.Status, result.Configuration);
    }

    private async Task<(ConfigurationSaveStatus Status, DockConfiguration? Configuration)> WriteAsync(
        DockConfiguration? configuration, CancellationToken cancellationToken)
    {
        string? tempPath = null;
        var entered = false;
        try
        {
            await writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            entered = true;

            var primary = await ReadAsync(ConfigurationPath, cancellationToken).ConfigureAwait(false);
            if (primary.State == DocumentState.Future)
                return (ConfigurationSaveStatus.UnsupportedVersion, null);

            if (primary.State == DocumentState.Inaccessible)
                return (ConfigurationSaveStatus.Unavailable, null);

            if (configuration is null || primary.Configuration is null)
            {
                var backup = await ReadAsync(BackupPath, cancellationToken).ConfigureAwait(false);
                if (backup.State == DocumentState.Future)
                    return (ConfigurationSaveStatus.UnsupportedVersion, null);
                if (backup.State == DocumentState.Inaccessible)
                    return (ConfigurationSaveStatus.Unavailable, null);

                configuration ??= backup.Configuration;
                if (configuration is null)
                    return (ConfigurationSaveStatus.BackupUnavailable, null);
            }
            Directory.CreateDirectory(directory);
            tempPath = TemporaryPath(ConfigurationPath);
            await WriteStagedAsync(tempPath, configuration, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (primary.State == DocumentState.Missing)
                File.Move(tempPath, ConfigurationPath);
            else
                File.Replace(tempPath, ConfigurationPath, primary.Configuration is null ? null : BackupPath);

            return (ConfigurationSaveStatus.Saved, configuration);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return (ConfigurationSaveStatus.Canceled, null);
        }
        catch (Exception exception) when (IsStorageError(exception))
        {
            return (ConfigurationSaveStatus.Unavailable, null);
        }
        finally
        {
            DeleteStaged(tempPath);
            if (entered)
                writeLock.Release();
        }
    }

    private static string TemporaryPath(string destination) => destination + "." + Guid.NewGuid().ToString("N") + ".tmp";

    private static async Task WriteStagedAsync(string path, DockConfiguration configuration, CancellationToken cancellationToken)
    {
        await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write,
            FileShare.None, bufferSize: 4096, FileOptions.Asynchronous);
        await JsonSerializer.SerializeAsync(stream, configuration, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        stream.Flush(flushToDisk: true);
    }

    private static void DeleteStaged(string? path)
    {
        if (path is null)
            return;

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (IsStorageError(exception))
        {
            // A staged file left behind by an interrupted write is never read on startup.
        }
    }

    private static async Task<Document> ReadAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, bufferSize: 4096, FileOptions.Asynchronous);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("schemaVersion", out var versionElement) ||
                versionElement.ValueKind != JsonValueKind.Number ||
                !versionElement.TryGetInt32(out var version))
            {
                return new(DocumentState.Corrupt);
            }

            if (version > DockConfiguration.CurrentSchemaVersion)
                return new(DocumentState.Future);

            var configuration = version switch
            {
                DockConfiguration.CurrentSchemaVersion => document.RootElement.Deserialize<DockConfiguration>(JsonOptions),
                1 => Migrate(document.RootElement.Deserialize<VersionOne>(JsonOptions)),
                _ => null
            };
            return configuration is not null && ConfigurationValidation.IsValid(configuration)
                ? new(version == 1 ? DocumentState.Migrated : DocumentState.Valid, configuration)
                : new(DocumentState.Corrupt);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return new(DocumentState.Missing);
        }
        catch (JsonException)
        {
            return new(DocumentState.Corrupt);
        }
        catch (Exception exception) when (IsStorageError(exception))
        {
            return new(DocumentState.Inaccessible);
        }
    }

    private static DockConfiguration? Migrate(VersionOne? previous)
    {
        if (previous is null || previous.Items.IsDefault || previous.Items.Contains(null))
            return null;

        return new()
        {
            Items = previous.Items.Select(item => Migrate(item!)).ToImmutableArray(),
            Layout = previous.Layout ?? new(),
            Behavior = previous.Behavior ?? new()
        };
    }

    private static DockItem Migrate(VersionOneItem item)
    {
        var source = item.Kind == DockItemKind.SystemLocation
            ? new DockItemSource(DockSourceKind.KnownLocation, KnownLocation: item.KnownLocation)
            : new DockItemSource(DockSourceKind.FileSystem, item.SourcePath ?? item.Target);
        var launch = item.Kind switch
        {
            DockItemKind.SystemLocation => new DockLaunchTarget(
                DockLaunchKind.KnownLocation, KnownLocation: item.KnownLocation),
            DockItemKind.Application => new DockLaunchTarget(
                DockLaunchKind.Program, item.Target ?? item.SourcePath, item.Arguments, item.WorkingDirectory),
            _ => new DockLaunchTarget(
                DockLaunchKind.ShellItem, item.Target, item.Arguments, item.WorkingDirectory)
        };
        return new(item.Id, item.DisplayName, item.Kind, source, launch, item.Icon, item.FolderOpenMode, item.Hotkey);
    }

    private static bool IsStorageError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException;

    private enum DocumentState { Missing, Valid, Migrated, Corrupt, Future, Inaccessible }
    private sealed record Document(DocumentState State, DockConfiguration? Configuration = null);
    private sealed record VersionOne(ImmutableArray<VersionOneItem?> Items, DockLayout? Layout, DockBehavior? Behavior);
    private sealed record VersionOneItem(
        Guid Id, string DisplayName, DockItemKind Kind, string? SourcePath, string? Target, string? Arguments,
        string? WorkingDirectory, DockKnownLocation? KnownLocation, DockIcon? Icon, FolderOpenMode FolderOpenMode,
        DockHotkey? Hotkey);
}
