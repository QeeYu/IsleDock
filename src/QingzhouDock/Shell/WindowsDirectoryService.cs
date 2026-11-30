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

public sealed class WindowsDirectoryService : IDirectoryService
{
    public async IAsyncEnumerable<DirectoryBatch> ReadAsync(
        DirectoryRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pipe = Channel.CreateBounded<DirectoryBatch>(new BoundedChannelOptions(2)
        {
            SingleReader = true,
            SingleWriter = true
        });
        var producer = Task.Run(() => ReadDirectoryAsync(request, pipe.Writer, stop.Token));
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

    private static async Task ReadDirectoryAsync(
        DirectoryRequest request, ChannelWriter<DirectoryBatch> output, CancellationToken cancellationToken)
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
            identity = ResolveDirectoryIdentity(directory);
            cancellationToken.ThrowIfCancellationRequested();
            var batchSize = Math.Clamp(request.BatchSize, 1, 512);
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
                batch.Add(entry);
                if (batch.Count < batchSize)
                    continue;

                await output.WriteAsync(new(request.Generation, DirectoryBatchStatus.Items, batch.MoveToImmutable())
                    { DirectoryIdentity = identity }, cancellationToken).ConfigureAwait(false);
                batch.Capacity = batchSize;
            }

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
        return new(new("file:" + path, path), name, kind, new(DockLaunchKind.ShellItem, path));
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
