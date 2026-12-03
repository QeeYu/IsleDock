using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.FolderPanel;

internal sealed partial class DockFolderPanel
{
    private bool orderSavePending;
    private long orderRevision;
    private ArrangementEdit? arrangementEdit;
    private FileSystemWatcher? directoryWatcher;
    private Level? watchedLevel;
    private Level? pendingDirectoryRefresh;
    private DispatcherTimer? directoryRefreshTimer;
    private long watchGeneration;

    private bool IsArranging => window?.Viewport.Arranging == true;
    private bool IsPresentingLevel => deferredOpeningLayout || standbyWindow?.IsVisible == true || window?.IsOpeningAnimated == true;

    private static string ArrangementKey(Level level) => level.CanonicalIdentity ?? level.Directory.StableId;

    private FolderArrangement? ArrangementFor(Level level) =>
        context.Configuration.Committed.FolderArrangements.GetValueOrDefault(ArrangementKey(level));

    private FolderArrangement? ArrangementForRead(Level level, bool preserving)
    {
        var settings = ArrangementFor(level);
        return preserving && settings?.Mode == FolderSortMode.Manual
            ? settings with { Entries = level.Entries.Select(FolderOrdering.EntryKey).ToImmutableArray() } : settings;
    }

    internal async Task SaveOrderAsync(FolderSortMode mode, string? source = null, string? before = null)
    {
        if (orderSavePending || deferredOpeningLayout || CurrentLevel is not { Status: DirectoryBatchStatus.Completed } level)
            return;

        if (source is not null)
        {
            if (arrangementEdit is { } draft && draft.Level == level && level.Filter.Length == 0)
            {
                var order = FolderOrdering.Move(level.Entries, source, before);
                if (!order.IsDefault)
                {
                    draft.Order = draft.Order with { Entries = order };
                    ApplyVisibleOrder(level, draft.Order, keepOffset: true);
                }
            }
            return;
        }

        var currentOrder = ArrangementFor(level);
        if ((currentOrder?.Mode ?? FolderSortMode.FoldersFirst) == mode)
            return;
        var saved = currentOrder?.Entries ?? [];
        if (mode == FolderSortMode.Manual && saved.IsEmpty)
            saved = level.Entries.Select(FolderOrdering.EntryKey).ToImmutableArray();
        await CommitOrderAsync(level, new(mode, saved), finishArrangement: false);
    }

    private void BeginArrangement()
    {
        if (orderSavePending || deferredOpeningLayout || IsArranging || CurrentLevel is not { Status: DirectoryBatchStatus.Completed } level)
            return;
        var currentOrder = ArrangementFor(level);
        var panel = window!;
        var original = level.Entries.ToArray();
        var entries = currentOrder is { Mode: not FolderSortMode.Manual, Entries.IsEmpty: false } ? currentOrder.Entries :
            original.Select(FolderOrdering.EntryKey).ToImmutableArray();
        var selected = new ArrangementEdit(level, original, level.Filter, panel.Viewport.ReadAnchor(), new(FolderSortMode.Manual, entries));
        if (level.Filter.Length != 0)
            panel.Search.Clear();
        arrangementEdit = selected;
        ApplyVisibleOrder(level, selected.Order, keepOffset: false);
        if (current is null || CurrentLevel != level)
            return;
        panel.SetArranging(true);
        panel.FocusPanel();
        ReportState();
    }

    private Task FinishArrangementAsync() => arrangementEdit is { } draft && CurrentLevel == draft.Level
        ? CommitOrderAsync(draft.Level, draft.Order, finishArrangement: true) : Task.CompletedTask;

    private async Task CommitOrderAsync(Level level, FolderArrangement order, bool finishArrangement)
    {
        if (orderSavePending)
            return;
        orderSavePending = true;
        var panel = window!;
        panel.SetOrderSaving(true);
        panel.FocusPanel();
        try
        {
            var key = ArrangementKey(level);
            var edit = context.Configuration.BeginEdit();
            var arrangements = edit.Configuration.FolderArrangements;
            var old = arrangements.GetValueOrDefault(key);
            if (old is null || old.Mode != order.Mode || !old.Entries.SequenceEqual(order.Entries))
            {
                arrangements = order.Entries.IsEmpty && order.Mode == FolderSortMode.FoldersFirst ? arrangements.Remove(key) : arrangements.SetItem(key, order);
                if (arrangements != edit.Configuration.FolderArrangements &&
                    await context.Configuration.CommitAsync(edit, edit.Configuration with { FolderArrangements = arrangements }) != SettingsChangeStatus.Applied)
                {
                    context.Notify("未保存排列。请先保存或退出正在编辑的设置，再试一次。");
                    return;
                }
            }
            orderRevision++;
            if (current is null || CurrentLevel != level || window != panel)
                return;

            if (finishArrangement)
            {
                arrangementEdit = null;
                panel.SetArranging(false);
                panel.FocusPanel();
            }
            else
                ApplyVisibleOrder(level, order, keepOffset: false);
            panel.SortMode = order.Mode;
            panel.ShowOrderSaved();
            ReportState();
        }
        finally
        {
            orderSavePending = false;
            if (window == panel)
                panel.SetOrderSaving(false);
            if (!IsArranging && pendingDirectoryRefresh is not null)
                directoryRefreshTimer?.Start();
            SettlePendingSort();
        }
    }

    private void ApplyVisibleOrder(Level level, FolderArrangement order, bool keepOffset)
    {
        var anchor = window!.Viewport.ReadAnchor();
        var sorted = FolderOrdering.Sort(level.Entries.ToArray(), order);
        level.Entries.Clear();
        level.Entries.AddRange(sorted);
        RebuildFilter(level);
        if (Reposition(keepFrame: true))
            RestoreScroll(level, keepOffset ? anchor with { StableId = null } : anchor);
    }

    private void EndArrangement()
    {
        if (arrangementEdit is not { } edit || orderSavePending && current is not null)
            return;
        arrangementEdit = null;
        window!.SetArranging(false);
        if (current is not null && CurrentLevel == edit.Level)
        {
            edit.Level.Entries.Clear();
            edit.Level.Entries.AddRange(edit.Original);
            settingSearch = true;
            window.Search.Text = edit.Filter;
            settingSearch = false;
            edit.Level.Filter = edit.Filter;
            RebuildFilter(edit.Level);
            if (Reposition(keepFrame: true))
            {
                RestoreScroll(edit.Level, edit.Anchor);
                RestoreKeyboardFocus();
            }
        }
        ReportState();
        if (pendingDirectoryRefresh is not null)
            directoryRefreshTimer?.Start();
        if (current is not null && !deferredOpeningLayout)
            SettlePendingSort();
    }

    private sealed record ArrangementEdit(Level Level, DirectoryEntry[] Original, string Filter, FolderScrollAnchor Anchor,
        FolderArrangement InitialOrder)
    {
        internal FolderArrangement Order { get; set; } = InitialOrder;
    }

    public void NotifyDirectoryChanged(string directory)
    {
        if (CurrentLevel is { } level && (SameDirectory(directory, level.Directory.FileSystemPath) || SameDirectory(directory, level.CanonicalIdentity)))
            QueueDirectoryRefresh(level);
        VisibleSidePane?.NotifyDirectoryChanged(directory);
    }

    private static bool SameDirectory(string first, string? second) => second is not null &&
        string.Equals(Path.TrimEndingDirectorySeparator(first), Path.TrimEndingDirectorySeparator(second), StringComparison.OrdinalIgnoreCase);

    private async void WatchDirectory(Level level)
    {
        if (watchedLevel == level || level.Directory.FileSystemPath is not { Length: >= 3 } directory ||
            directory[1] != ':' || directory[2] != '\\')
            return;

        StopWatchingDirectory();
        watchedLevel = level;
        long generation = watchGeneration;
        var dispatcher = window!.Dispatcher;
        int queued = 0;
        void Changed()
        {
            if (Interlocked.Exchange(ref queued, 1) != 0 || dispatcher.HasShutdownStarted)
                return;
            _ = dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                Interlocked.Exchange(ref queued, 0);
                if (watchGeneration == generation)
                    QueueDirectoryRefresh(level);
            }));
        }

        var watcher = await Task.Run(() => TryWatchDirectory(directory, Changed));
        if (watchGeneration == generation && CurrentLevel == level && !disposed)
            directoryWatcher = watcher;
        else
            watcher?.Dispose();
    }

    private static FileSystemWatcher? TryWatchDirectory(string directory, Action changed)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            if (new DriveInfo(directory[..3]).DriveType != DriveType.Fixed ||
                (File.GetAttributes(directory) & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                return null;
            watcher = new(directory) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName };
            watcher.Created += (_, _) => changed();
            watcher.Deleted += (_, _) => changed();
            watcher.Renamed += (_, _) => changed();
            watcher.Error += (_, _) => changed();
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception or NotSupportedException)
        {
            watcher?.Dispose();
            Debug.WriteLine(error);
            return null;
        }
    }

    private void QueueDirectoryRefresh(Level level)
    {
        if (current is null || CurrentLevel != level)
            return;
        pendingDirectoryRefresh = level;
        if (directoryRefreshTimer is null)
        {
            directoryRefreshTimer = new(DispatcherPriority.Background, window!.Dispatcher) { Interval = TimeSpan.FromMilliseconds(180) };
            directoryRefreshTimer.Tick += (_, _) => RefreshChangedDirectory();
        }
        directoryRefreshTimer.Stop();
        directoryRefreshTimer.Start();
    }

    private void RefreshChangedDirectory()
    {
        if (IsArranging)
        {
            directoryRefreshTimer!.Stop();
            return;
        }
        if (IsPresentingLevel || orderSavePending || HasOwnMenu || pendingDirectoryRefresh?.Status == DirectoryBatchStatus.Items ||
            window?.Viewport.HasPointerGesture == true)
            return;
        directoryRefreshTimer!.Stop();
        var level = pendingDirectoryRefresh;
        pendingDirectoryRefresh = null;
        if (level is not null && level == CurrentLevel && current is not null)
        {
            if (level.Status == DirectoryBatchStatus.Completed)
                ReloadAfterCommand(level, restoreFocus: false);
            else if (level.Status != DirectoryBatchStatus.Items)
                StartRead(level);
        }
    }

    private void StopWatchingDirectory()
    {
        watchGeneration++;
        watchedLevel = pendingDirectoryRefresh = null;
        directoryRefreshTimer?.Stop();
        directoryWatcher?.Dispose();
        directoryWatcher = null;
    }
}
