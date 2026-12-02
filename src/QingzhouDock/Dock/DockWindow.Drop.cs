using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QingzhouDock.Configuration;
using QingzhouDock.Services;
using QingzhouDock.Shell;
using NativeDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow
{
    private const string ReorderFormat = "QingzhouDock.Desktop.ItemId";
    private Guid? draggedItemId;
    private TileDrag? tileDrag;
    private long recycleGeneration;
    private WindowsFolderDropTarget? folderDrop;
    private string? folderDropPath;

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
        if (drop.FolderPath is { } path)
            e.Effects = UpdateFolderDrop(e, path, complete: false);
        else
        {
            EndFolderDrop();
            e.Effects = drop.Effect;
        }
        e.Handled = true;
        if (e.Effects == DragDropEffects.None)
        {
            ClearDropMarker();
            return;
        }

        StopDockHover();
        if (drop.FileTarget is { } tile)
        {
            var origin = tile.Button.TranslatePoint(new Point(), this);
            SetDropMarker(origin, tile.Button.ActualWidth, tile.Button.ActualHeight, highlightTile: true);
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
        if (drop.FolderPath is { } path)
        {
            try { e.Effects = UpdateFolderDrop(e, path, complete: true); }
            finally { EndFolderDrop(); }
            return;
        }

        EndFolderDrop();
        e.Effects = drop.Effect;
        if (drop.Effect == DragDropEffects.None)
            return;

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
            return new(allowed, FileTarget: tile, FolderPath: path);

        // For pinning and the Recycle Bin the Dock owns the operation and preserves the source's drag data.
        DragDropEffects effect = allowed.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : allowed & DragDropEffects.Copy;
        return tile?.Item.Source.KnownLocation == DockKnownLocation.RecycleBin
            ? new(effect, FileTarget: tile)
            : new(effect, TileAfter(e.GetPosition(Slots)));
    }

    private DragDropEffects UpdateFolderDrop(DragEventArgs e, string path, bool complete)
    {
        if (e.Data is not NativeDataObject data)
            return DragDropEffects.None;

        try
        {
            var point = PointToScreen(e.GetPosition(this));
            if (!StringComparer.OrdinalIgnoreCase.Equals(folderDropPath, path))
            {
                EndFolderDrop();
                folderDropPath = path;
                folderDrop = WindowsFolderDropTarget.TryOpen(path);
                var effect = folderDrop?.Enter(data, e.KeyStates, point, e.AllowedEffects) ?? DragDropEffects.None;
                if (!complete || effect == DragDropEffects.None)
                    return effect;
            }

            if (folderDrop is not { } target)
                return DragDropEffects.None;
            if (!complete)
                return target.Over(e.KeyStates, point, e.AllowedEffects);

            // The native drop can pump messages while showing its copy or conflict UI.
            folderDrop = null;
            using (target)
                return target.Drop(data, e.KeyStates, point, e.AllowedEffects);
        }
        catch (COMException)
        {
            if (complete && !disposed)
                context.Notify($"无法将项目拖入文件夹 · {Path.GetFileName(path)}");
            return DragDropEffects.None;
        }
    }

    private void EndFolderDrop()
    {
        var target = folderDrop;
        folderDropPath = null;
        folderDrop = null;
        target?.Dispose();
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

    private void SetDropMarker(Point origin, double width, double height, bool highlightTile = false)
    {
        Canvas.SetLeft(DropMarker, origin.X);
        Canvas.SetTop(DropMarker, origin.Y);
        DropMarker.Width = width;
        DropMarker.Height = height;
        DropMarker.CornerRadius = new CornerRadius(highlightTile ? 6 : 2);
        DropMarker.BorderThickness = new Thickness(highlightTile ? 2 : 0);
        DropMarker.SetResourceReference(Border.BorderBrushProperty, "DockFocus");
        if (highlightTile)
            DropMarker.Background = System.Windows.Media.Brushes.Transparent;
        else
            DropMarker.SetResourceReference(Border.BackgroundProperty, "DockFocus");
        DropMarker.Visibility = Visibility.Visible;
    }

    private void ClearDropMarker()
    {
        if (DropMarker.Visibility != Visibility.Visible)
            return;
        DropMarker.Visibility = Visibility.Collapsed;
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
