using System.Collections.Immutable;
using System.IO.Enumeration;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Win32.SafeHandles;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

public sealed class WindowsDirectoryService : IDirectoryService, IDisposable
{
    internal const int IconsPerPinnedFolder = 12;
    private readonly PinnedDirectorySnapshots snapshots = new();
    private readonly CancellationTokenSource shutdown = new();
    private ImmutableArray<DockItem> configuredItems;
    private int configuredIconPixels;
    private Task warmup = Task.CompletedTask;

    internal Task WarmPinnedFolders(ImmutableArray<DockItem> items, IShellIconService? icons = null, int iconPixels = 0)
    {
        if (configuredItems == items && configuredIconPixels == iconPixels)
            return warmup;
        var iconSizeChanged = configuredIconPixels != iconPixels;
        configuredItems = items;
        configuredIconPixels = iconPixels;
        var paths = items.Where(item => item.Kind == DockItemKind.Folder &&
                item.Source.Kind == DockSourceKind.FileSystem && item.FolderOpenMode != FolderOpenMode.Explorer)
            .Select(item => ShellIdentity.FromDockItem(item).FileSystemPath)
            .OfType<string>()
            .Where(path => path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\')
            .Distinct(StringComparer.Ordinal)
            .Take(PinnedDirectorySnapshots.MaximumFolders).ToArray();
        var added = snapshots.SetPaths(paths);
        var pending = iconSizeChanged ? paths : added;
        if (pending.Length != 0)
            warmup = WarmAfterStartupAsync(warmup, pending, icons, iconPixels, shutdown.Token);
        return warmup;
    }

    private async Task WarmAfterStartupAsync(Task prior, string[] paths, IShellIconService? icons, int iconPixels,
        CancellationToken token)
    {
        try
        {
            await Task.Delay(1500, token).ConfigureAwait(false);
            await prior.ConfigureAwait(false);
            foreach (var path in paths)
            {
                token.ThrowIfCancellationRequested();
                if (snapshots.Find(path) is null)
                    continue;
                await foreach (var _ in ReadAsync(new(ShellIdentity.FromPath(path), 0), warmOnly: true, token)
                    .ConfigureAwait(false)) { }
            }
            if (icons is not null && iconPixels > 0)
                await WarmIconsAsync(paths, icons, iconPixels, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    private async Task WarmIconsAsync(string[] paths, IShellIconService icons, int iconPixels, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        foreach (var path in paths)
        {
            if (budget.IsCancellationRequested)
                break;
            if (snapshots.Find(path)?.BeginRead()?.Cached is not { } cached)
                continue;

            var first = cached.Items.OrderBy(item => item.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(item => item.Source.StableId, StringComparer.Ordinal).Take(IconsPerPinnedFolder);
            foreach (var item in first)
            {
                if (budget.IsCancellationRequested)
                    return;
                try
                {
                    await icons.GetIconAsync(new(item.Source, iconPixels, 0) { IsPrefetch = true }, budget.Token)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (budget.IsCancellationRequested) { return; }
            }
        }
    }

    public void Dispose()
    {
        shutdown.Cancel();
        snapshots.Dispose();
        shutdown.Dispose();
    }

    public IAsyncEnumerable<DirectoryBatch> ReadAsync(DirectoryRequest request, CancellationToken cancellationToken = default) =>
        ReadAsync(request, warmOnly: false, cancellationToken);

    private async IAsyncEnumerable<DirectoryBatch> ReadAsync(
        DirectoryRequest request, bool warmOnly, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pipe = Channel.CreateBounded<DirectoryBatch>(new BoundedChannelOptions(2)
        {
            SingleReader = true,
            SingleWriter = true
        });
        var producer = Task.Run(() => ReadDirectoryAsync(request, pipe.Writer, warmOnly, stop.Token));
        try
        {
            await foreach (var batch in pipe.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return batch;
            }
        }
        finally
        {
            stop.Cancel();
            _ = DisposeAfterAsync(stop, producer);
        }
    }

    private async Task ReadDirectoryAsync(
        DirectoryRequest request, ChannelWriter<DirectoryBatch> output, bool warmOnly, CancellationToken cancellationToken)
    {
        string? identity = null;
        try
        {
            if (string.IsNullOrWhiteSpace(request.Directory.FileSystemPath))
            {
                await output.WriteAsync(new(request.Generation, DirectoryBatchStatus.Unavailable, []), cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var directory = request.Directory.FileSystemPath;
            var cache = snapshots.Find(directory);
            var read = cache?.BeginRead();
            if (warmOnly && (read is null || read.Value.Cached is not null))
                return;

            var batchSize = Math.Clamp(request.BatchSize, 1, 512);
            if (!request.BypassCache && read?.Cached is { } cached)
            {
                for (var offset = 0; offset < cached.Items.Length; offset += batchSize)
                {
                    var count = Math.Min(batchSize, cached.Items.Length - offset);
                    var entriesAtOffset = offset == 0 && count == cached.Items.Length
                        ? cached.Items : cached.Items.Slice(offset, count);
                    await output.WriteAsync(new(request.Generation, DirectoryBatchStatus.Items, entriesAtOffset)
                        { DirectoryIdentity = cached.Identity }, cancellationToken).ConfigureAwait(false);
                }
                await output.WriteAsync(new(request.Generation, DirectoryBatchStatus.Completed, [])
                    { DirectoryIdentity = cached.Identity }, cancellationToken).ConfigureAwait(false);
                return;
            }

            identity = ResolveDirectoryIdentity(directory);
            cancellationToken.ThrowIfCancellationRequested();
            var cacheable = read is not null && string.Equals(directory, identity, StringComparison.OrdinalIgnoreCase);
            if (read is not null && identity is not null && !cacheable)
                cache!.Dispose();
            if (warmOnly && !cacheable)
                return;
            var collected = cacheable ? ImmutableArray.CreateBuilder<DirectoryEntry>() : null;
            var collectedCharacters = 0;
            var entries = new FileSystemEnumerable<DirectoryEntry>(directory, CreateEntry, new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System,
                IgnoreInaccessible = false,
                RecurseSubdirectories = false
            });
            var batch = ImmutableArray.CreateBuilder<DirectoryEntry>(batchSize);
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (collected is not null)
                {
                    collectedCharacters += entry.DisplayName.Length + entry.Source.StableId.Length +
                        (entry.Source.FileSystemPath?.Length ?? 0);
                    if (collected.Count < PinnedDirectorySnapshots.MaximumEntries &&
                        collectedCharacters <= PinnedDirectorySnapshots.MaximumEntryCharacters)
                    {
                        collected.Add(entry);
                    }
                    else
                    {
                        // Keep large folders on demand and release their notification handle for this session.
                        cache!.Dispose();
                        if (warmOnly)
                            return;
                        collected = null;
                    }
                }
                if (warmOnly)
                    continue;
                batch.Add(entry);
                if (batch.Count < batchSize)
                    continue;

                await output.WriteAsync(new(request.Generation, DirectoryBatchStatus.Items, batch.MoveToImmutable())
                    { DirectoryIdentity = identity }, cancellationToken).ConfigureAwait(false);
                batch.Capacity = batchSize;
            }

            if (collected is not null)
                cache!.Remember(read!.Value, identity!, collected.ToImmutable());
            if (warmOnly)
                return;

            if (batch.Count > 0)
                await output.WriteAsync(new(request.Generation, DirectoryBatchStatus.Items, batch.ToImmutable())
                    { DirectoryIdentity = identity }, cancellationToken).ConfigureAwait(false);

            await output.WriteAsync(new(request.Generation, DirectoryBatchStatus.Completed, [])
                { DirectoryIdentity = identity }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            var error = ShellErrors.Win32Code(exception.HResult);
            var status = exception switch
            {
                FileNotFoundException or DirectoryNotFoundException => DirectoryBatchStatus.Missing,
                UnauthorizedAccessException => DirectoryBatchStatus.AccessDenied,
                _ when ShellErrors.IsMissing(error) => DirectoryBatchStatus.Missing,
                _ when ShellErrors.IsUnavailable(error) => DirectoryBatchStatus.Unavailable,
                _ => DirectoryBatchStatus.Failed
            };
            try
            {
                await output.WriteAsync(new(request.Generation, status, [], error) { DirectoryIdentity = identity },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        }
        catch (Exception exception)
        {
            output.TryComplete(exception);
        }
        finally
        {
            output.TryComplete();
        }
    }

    private static DirectoryEntry CreateEntry(ref FileSystemEntry entry)
    {
        var path = entry.ToFullPath();
        var name = entry.FileName.ToString();
        var kind = entry.IsDirectory ? DockItemKind.Folder : Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".lnk" => DockItemKind.Shortcut,
            ".url" => DockItemKind.InternetShortcut,
            ".exe" or ".com" => DockItemKind.Application,
            _ => DockItemKind.Document
        };
        return new(new("file:" + path, path), name, kind, new(DockLaunchKind.ShellItem, path))
        {
            LayoutCreationStamp = entry.CreationTimeUtc.UtcTicks
        };
    }

    private static async Task DisposeAfterAsync(CancellationTokenSource stop, Task producer)
    {
        try
        {
            await producer.ConfigureAwait(false);
        }
        finally
        {
            stop.Dispose();
        }
    }

    private static string? ResolveDirectoryIdentity(string directory)
    {
        const uint openExisting = 3;
        const uint openDirectory = 0x02000000;
        using var handle = CreateFileW(directory, 0, FileShare.ReadWrite | FileShare.Delete, 0,
            openExisting, openDirectory, 0);
        if (handle.IsInvalid)
            return null;

        var buffer = new StringBuilder(512);
        uint result = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (result >= buffer.Capacity)
        {
            buffer.Capacity = checked((int)result + 1);
            result = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }

        if (result == 0 || result >= buffer.Capacity)
            return null;

        var path = buffer.ToString();
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            path = @"\\" + path[8..];
        else if (path.StartsWith(@"\\?\", StringComparison.OrdinalIgnoreCase))
            path = path[4..];

        return Path.TrimEndingDirectorySeparator(path);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);
}

public sealed class DelayedDirectoryService(IDirectoryService inner, TimeSpan delay) : IDirectoryService
{
    public async IAsyncEnumerable<DirectoryBatch> ReadAsync(
        DirectoryRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        await foreach (var batch in inner.ReadAsync(request, cancellationToken).ConfigureAwait(false))
        {
            yield return batch;
            if (batch.Status == DirectoryBatchStatus.Items)
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }
}
