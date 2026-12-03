using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using QingzhouDock.Configuration;
using QingzhouDock.Services;
using QingzhouDock.Shell;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow
{
    private const string ReorderFormat = "QingzhouDock.Desktop.ItemId";
    private const DragDropKeyStates TransferModifiers = DragDropKeyStates.ControlKey | DragDropKeyStates.ShiftKey | DragDropKeyStates.AltKey;
    private const DragDropEffects TransferEffects = DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link;
    private Guid? draggedItemId;
    private TileDrag? tileDrag;
    private long recycleGeneration;
    private IDataObject? fileDropSource;
    private string[] fileDropPaths = [];
    private string? fileDropRoot;
    private DockTile? dropBadgeTile;

    private void EnableTileDrag(DockTile tile)
    {
        tile.Button.PreviewMouseLeftButtonDown += (_, e) => tileDrag = new(tile.Item.Id, e.GetPosition(Bar));
        tile.Button.PreviewMouseLeftButtonUp += (_, _) => tileDrag = null;
        tile.Button.LostMouseCapture += (_, _) => tileDrag = null;
        tile.Button.PreviewMouseMove += (_, e) => BeginTileDrag(tile, e);
    }

    private void BeginTileDrag(DockTile tile, MouseEventArgs e)
    {
        if (tileDrag is not { } press || press.ItemId != tile.Item.Id ||
            e.LeftButton != MouseButtonState.Pressed || MenuOpen || EditingDock)
            return;

        Vector delta = e.GetPosition(Bar) - press.Pointer;
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        e.Handled = true;
        tileDrag = null;
        tile.Button.ReleaseMouseCapture();
        StopDockHover();
        CloseFolder();
        draggedItemId = tile.Item.Id;
        try
        {
            var data = new DataObject(ReorderFormat, tile.Item.Id.ToString("D"));
            DragDrop.DoDragDrop(tile.Button, data, DragDropEffects.Move);
        }
        finally
        {
            draggedItemId = null;
            ClearDropMarker();
        }
    }

    private void DragOverDock(object sender, DragEventArgs e)
    {
        DropTarget drop = GetDropTarget(e);
        e.Effects = drop.Effect;
        e.Handled = true;
        if (e.Effects == DragDropEffects.None)
        {
            ClearDropMarker();
            return;
        }

        if (!EditingDock)
            StopDockHover(animate: true);
        if (drop.FileTarget is { } tile)
        {
            ShowDropBadge(tile, drop.FolderPath is null ? "\uE74D" : drop.Effect switch
            {
                DragDropEffects.Copy => "\uE710",
                DragDropEffects.Link => "\uE71B",
                _ => "\uE72A"
            });
            return;
        }

        var visibleOrigin = Viewport.TranslatePoint(new Point(), this);
        var next = drop.Before?.Button ?? Slots.Children.OfType<Button>().Last();
        var nextOrigin = next.TranslatePoint(new Point(), this);
        double insert = spacing / 2;
        if (DockGeometry.Horizontal(effective.Layout.Edge))
        {
            double x = drop.Before is null ? nextOrigin.X + next.ActualWidth + insert : nextOrigin.X - insert;
            x = Math.Clamp(x, visibleOrigin.X, visibleOrigin.X + Math.Max(0, Viewport.ActualWidth - 2));
            SetDropMarker(new Point(x, nextOrigin.Y), 2, next.ActualHeight);
        }
        else
        {
            double y = drop.Before is null ? nextOrigin.Y + next.ActualHeight + insert : nextOrigin.Y - insert;
            y = Math.Clamp(y, visibleOrigin.Y, visibleOrigin.Y + Math.Max(0, Viewport.ActualHeight - 2));
            SetDropMarker(new Point(nextOrigin.X, y), next.ActualWidth, 2);
        }
    }

    private async void DropOnDock(object sender, DragEventArgs e)
    {
        DropTarget drop = GetDropTarget(e);
        e.Handled = true;
        ClearDropMarker();
        var pathsForFolder = fileDropPaths;
        ResetFileDrop();
        e.Effects = drop.Effect;
        if (drop.Effect == DragDropEffects.None)
            return;
        if (drop.FolderPath is { } path)
        {
            // The Shell worker owns the whole move. Do not ask the drag source to delete its data as well.
            if (drop.Effect == DragDropEffects.Move)
                e.Effects = e.AllowedEffects & DragDropEffects.Copy;
            var modifiers = e.KeyStates & TransferModifiers;
            // Let Windows resolve the actual volumes, including mounted folders and junctions.
            var allowed = modifiers == DragDropKeyStates.None ? e.AllowedEffects & TransferEffects : drop.Effect;
            await TransferPaths(path, pathsForFolder, allowed, modifiers, PointToScreen(e.GetPosition(this)));
            return;
        }

        Guid? before = drop.Before?.Item.Id;
        if (drop.ItemId is { } item)
        {
            await SaveDockChange(configuration => ReorderItem(configuration, item, before));
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop, autoConvert: false) is not string[] paths)
            return;

        if (drop.FileTarget is not null)
            await RecyclePaths(paths);
        else
            await SaveDockChange(configuration => PinPaths(configuration, paths, before));
    }

    private DropTarget GetDropTarget(DragEventArgs e)
    {
        if (!expanded || MenuOpen || positionDrag is not null)
            return new(DragDropEffects.None);

        if (draggedItemId is { } ownItem && e.Data.GetData(ReorderFormat, autoConvert: false) is string ownId &&
            Guid.TryParse(ownId, out Guid id) && id == ownItem)
            return new(e.AllowedEffects & DragDropEffects.Move, TileAfter(e.GetPosition(Slots)), id);

        if (!e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false))
            return new(DragDropEffects.None);

        DragDropEffects allowed = e.AllowedEffects;
        Button? over = ButtonFrom(e.OriginalSource);
        var tile = over is null ? null : tiles.Values.FirstOrDefault(candidate => ReferenceEquals(candidate.Button, over));
        if (tile?.Item is { Kind: DockItemKind.Folder, Source: { Kind: DockSourceKind.FileSystem, Path: { } path } } &&
            Path.IsPathFullyQualified(path))
            return new(GetFolderDropEffect(e, path), FileTarget: tile, FolderPath: path);
        if (ReferenceEquals(fileDropSource, e.Data))
            return new(DragDropEffects.None); // A slip off a folder must not become pinning or recycling.

        // For pinning and the Recycle Bin the Dock owns the operation and preserves the source's drag data.
        DragDropEffects effect = allowed.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : allowed & DragDropEffects.Copy;
        return tile?.Item.Source.KnownLocation == DockKnownLocation.RecycleBin
            ? new(effect, FileTarget: tile)
            : new(effect, TileAfter(e.GetPosition(Slots)));
    }

    private DragDropEffects GetFolderDropEffect(DragEventArgs e, string path)
    {
        if (!ReferenceEquals(fileDropSource, e.Data))
        {
            fileDropSource = e.Data;
            fileDropPaths = e.Data.GetData(DataFormats.FileDrop, autoConvert: false) is string[] paths
                ? paths.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : [];
            fileDropRoot = fileDropPaths.Length == 0 ? null : Path.GetPathRoot(fileDropPaths[0]);
            if (fileDropPaths.Any(source => !Path.GetPathRoot(source.AsSpan()).Equals(fileDropRoot.AsSpan(), StringComparison.OrdinalIgnoreCase)))
                fileDropRoot = null;
        }
        if (fileDropPaths.Length == 0)
            return DragDropEffects.None;

        var allowed = e.AllowedEffects;
        var modifiers = e.KeyStates & TransferModifiers;
        if (modifiers != DragDropKeyStates.None)
        {
            var requested = modifiers switch
            {
                DragDropKeyStates.ControlKey => DragDropEffects.Copy,
                DragDropKeyStates.ShiftKey => DragDropEffects.Move,
                _ => DragDropEffects.Link
            };
            return allowed & requested;
        }

        bool sameDrive = fileDropRoot is not null &&
            Path.GetPathRoot(path.AsSpan()).Equals(fileDropRoot.AsSpan(), StringComparison.OrdinalIgnoreCase);
        if (sameDrive && (allowed & DragDropEffects.Move) != 0)
            return DragDropEffects.Move;
        if ((allowed & DragDropEffects.Copy) != 0)
            return DragDropEffects.Copy;
        if ((allowed & DragDropEffects.Move) != 0)
            return DragDropEffects.Move;
        return allowed & DragDropEffects.Link;
    }

    private async Task TransferPaths(string folder, string[] paths, DragDropEffects allowed, DragDropKeyStates modifiers, Point position)
    {
        dropFileActions ??= new WindowsShellFileActions();
        try
        {
            var result = await dropFileActions.TransferAsync(folder, paths, allowed, modifiers, position, lifetime.Token);
            if (!disposed)
            {
                context.FolderPanel.NotifyDirectoryChanged(folder);
                if (result.HasFlag(DragDropEffects.Move))
                    foreach (var source in paths.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                        context.FolderPanel.NotifyDirectoryChanged(source);
            }
            if ((result & TransferEffects) != DragDropEffects.None)
                return;
        }
        catch (OperationCanceledException) { return; }
        catch (COMException) { }
        if (!disposed)
            context.Notify($"无法将项目拖入文件夹 · {Path.GetFileName(folder)}");
    }

    private void ResetFileDrop()
    {
        fileDropSource = null;
        fileDropPaths = [];
        fileDropRoot = null;
    }

    private DockTile? TileAfter(Point pointer)
    {
        bool horizontal = DockGeometry.Horizontal(effective.Layout.Edge);
        foreach (DockItem item in effective.Items)
        {
            DockTile tile = tiles[item.Id];
            Button button = tile.Button;
            Point center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), Slots);
            if (horizontal ? pointer.X < center.X : pointer.Y < center.Y)
                return tile;
        }
        return null;
    }

    private void SetDropMarker(Point origin, double width, double height)
    {
        HideDropBadge();
        Canvas.SetLeft(DropMarker, origin.X);
        Canvas.SetTop(DropMarker, origin.Y);
        DropMarker.Width = width;
        DropMarker.Height = height;
        DropMarker.Visibility = Visibility.Visible;
    }

    private void ShowDropBadge(DockTile tile, string glyph)
    {
        if (ReferenceEquals(dropBadgeTile, tile) && DropBadgeGlyph.Text == glyph)
            return;
        DropMarker.Visibility = Visibility.Collapsed;
        var origin = tile.Button.TranslatePoint(new Point(), this);
        Canvas.SetLeft(DropBadge, origin.X + Math.Max(0, tile.Button.ActualWidth - DropBadge.Width));
        Canvas.SetTop(DropBadge, origin.Y + Math.Max(0, tile.Button.ActualHeight - DropBadge.Height));
        DropBadgeGlyph.Text = glyph;
        DropBadge.Visibility = Visibility.Visible;
        if (MotionEnabled && !ReferenceEquals(dropBadgeTile, tile))
            DropBadge.BeginAnimation(OpacityProperty, new DoubleAnimation(.45, 1,
                TimeSpan.FromMilliseconds(effective.Behavior.ScaleAnimationDuration(100))) { FillBehavior = FillBehavior.Stop });
        dropBadgeTile = tile;
    }

    private void HideDropBadge()
    {
        if (dropBadgeTile is null)
            return;
        dropBadgeTile = null;
        DropBadge.BeginAnimation(OpacityProperty, null);
        DropBadge.Visibility = Visibility.Collapsed;
    }

    private void ClearDropMarker()
    {
        if (DropMarker.Visibility != Visibility.Visible && dropBadgeTile is null)
            return;
        DropMarker.Visibility = Visibility.Collapsed;
        HideDropBadge();
        ScheduleLeave();
    }

    internal static DockConfiguration ReorderItem(DockConfiguration configuration, Guid item, Guid? before)
    {
        if (item == before || configuration.Items.FirstOrDefault(candidate => candidate.Id == item) is not { } moved)
            return configuration;

        var remaining = configuration.Items.Remove(moved);
        var reordered = remaining.Insert(InsertionIndex(remaining, before), moved);
        return reordered.SequenceEqual(configuration.Items) ? configuration : configuration with { Items = reordered };
    }

    internal static DockConfiguration PinPaths(DockConfiguration configuration, IEnumerable<string> paths, Guid? before)
    {
        var known = new HashSet<string>(configuration.Items.Where(item => item.Source.Kind == DockSourceKind.FileSystem)
            .Select(item => Path.TrimEndingDirectorySeparator(item.Source.Path!)), StringComparer.OrdinalIgnoreCase);
        var additions = paths.Where(Path.IsPathFullyQualified).Select(DockFileItems.FromPath)
            .OfType<DockItem>().Where(item => known.Add(item.Source.Path!)).ToArray();
        if (additions.Length == 0)
            return configuration;

        return configuration with { Items = configuration.Items.InsertRange(InsertionIndex(configuration.Items, before), additions) };
    }

    private static int InsertionIndex(ImmutableArray<DockItem> items, Guid? before)
    {
        for (int index = 0; before is not null && index < items.Length; index++)
        {
            if (items[index].Id == before)
                return index;
        }
        return items.Length;
    }

    private async Task RecyclePaths(IEnumerable<string> paths)
    {
        dropFileActions ??= new WindowsShellFileActions();
        CancellationToken cancellationToken = lifetime.Token;
        foreach (string path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            ShellFileActionResult result = await dropFileActions.RecycleAsync(new ShellSourceIdentity(path, path),
                nativeWindow, ++recycleGeneration, cancellationToken);
            if (!disposed && result.Status is not (ShellFileActionStatus.Recycled or ShellFileActionStatus.Canceled))
                context.Notify($"无法将 {Path.GetFileName(path)} 移到回收站。");
        }
    }

    private sealed record TileDrag(Guid ItemId, Point Pointer);
    private sealed record DropTarget(DragDropEffects Effect, DockTile? Before = null, Guid? ItemId = null,
        DockTile? FileTarget = null, string? FolderPath = null);
}
