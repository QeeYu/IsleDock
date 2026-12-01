using System.Collections.Immutable;
using System.ComponentModel;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

internal sealed class PinnedDirectorySnapshots : IDisposable
{
    internal const int MaximumFolders = 4;
    internal const int MaximumEntries = 256;
    internal const int MaximumEntryCharacters = 160_000;
    private readonly object gate = new();
    private Dictionary<string, Folder> folders = new(StringComparer.Ordinal);

    internal string[] SetPaths(IEnumerable<string> paths)
    {
        List<Folder> retired;
        string[] added;
        lock (gate)
        {
            var next = new Dictionary<string, Folder>(StringComparer.Ordinal);
            foreach (var path in paths)
                next.Add(path, folders.GetValueOrDefault(path) ?? new Folder(path));

            added = next.Keys.Where(path => !folders.ContainsKey(path)).ToArray();
            retired = folders.Values.Where(folder => !next.ContainsKey(folder.Path)).ToList();
            folders = next;
        }

        foreach (var folder in retired)
            folder.Dispose();
        return added;
    }

    internal Folder? Find(string path)
    {
        lock (gate)
            return folders.GetValueOrDefault(path);
    }

    public void Dispose() => SetPaths([]);

    internal sealed record Snapshot(string Identity, ImmutableArray<DirectoryEntry> Items);

    internal readonly record struct Stamp(DateTime Created, DateTime LastWrite);

    internal readonly record struct Read(long Version, Stamp Stamp, Snapshot? Cached);

    internal sealed class Folder(string path) : IDisposable
    {
        private readonly object gate = new();
        private FileSystemWatcher? watcher;
        private DateTime watchedCreation;
        private long version;
        private bool watcherFailed;
        private bool disposed;
        private (Stamp Stamp, Snapshot Contents)? snapshot;

        internal string Path { get; } = path;

        internal Read? BeginRead()
        {
            if (Volatile.Read(ref disposed))
                return null;

            // Watch only a directly accessible fixed-drive directory. Slow links still use the normal reader.
            if (ReadStamp() is not { } initialStamp)
            {
                Invalidate(failed: true);
                return null;
            }

            long observedVersion;
            lock (gate)
            {
                if (disposed || !EnsureWatcher(initialStamp.Created))
                    return null;
                observedVersion = version;
            }

            // Check the directory again after arming notifications, also covering writes whose callback is queued.
            if (ReadStamp() is not { } stamp || stamp.Created != initialStamp.Created)
            {
                Invalidate(failed: true);
                return null;
            }
            lock (gate)
            {
                if (disposed || watcherFailed || observedVersion != version)
                    return null;
                if (snapshot is { } current && current.Stamp == stamp)
                    return new(version, stamp, current.Contents);
                snapshot = null;
                return new(version, stamp, null);
            }
        }

        internal void Remember(Read read, string identity, ImmutableArray<DirectoryEntry> items)
        {
            if (!string.Equals(Path, identity, StringComparison.OrdinalIgnoreCase) || ReadStamp() != read.Stamp)
                return;
            lock (gate)
            {
                if (!disposed && !watcherFailed && version == read.Version)
                    snapshot = (read.Stamp, new(identity, items));
            }
        }

        private Stamp? ReadStamp()
        {
            try
            {
                const FileAttributes excluded = FileAttributes.ReparsePoint | FileAttributes.Offline;
                if (new DriveInfo(Path[..3]).DriveType != DriveType.Fixed)
                    return null;
                var info = new DirectoryInfo(Path);
                if (info.Exists && (info.Attributes & excluded) == 0)
                    return new(info.CreationTimeUtc, info.LastWriteTimeUtc);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
            return null;
        }

        private bool EnsureWatcher(DateTime creation)
        {
            if (watcher is not null && !watcherFailed && watchedCreation == creation)
                return true;

            watcher?.Dispose();
            watcher = null;
            watcherFailed = false;
            snapshot = null;
            version++;
            try
            {
                watcher = new(Path)
                {
                    IncludeSubdirectories = false,
                    InternalBufferSize = 4096,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName |
                        NotifyFilters.Attributes | NotifyFilters.Security
                };
                watcher.Created += DirectoryChanged;
                watcher.Deleted += DirectoryChanged;
                watcher.Changed += DirectoryChanged;
                watcher.Renamed += DirectoryChanged;
                watcher.Error += (sender, _) => Invalidate(failed: true, sender);
                watcher.EnableRaisingEvents = true;
                watchedCreation = creation;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or Win32Exception)
            {
                watcher?.Dispose();
                watcher = null;
                return false;
            }
        }

        private void DirectoryChanged(object sender, FileSystemEventArgs args) => Invalidate(failed: false, sender);

        private void Invalidate(bool failed, object? sender = null)
        {
            lock (gate)
            {
                if (disposed || sender is not null && !ReferenceEquals(watcher, sender))
                    return;
                version++;
                snapshot = null;
                watcherFailed |= failed;
            }
        }

        public void Dispose()
        {
            FileSystemWatcher? toDispose;
            lock (gate)
            {
                Volatile.Write(ref disposed, true);
                snapshot = null;
                toDispose = watcher;
                watcher = null;
            }
            toDispose?.Dispose();
        }
    }
}
