using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using QingzhouDock.Configuration;
using QingzhouDock.Services;
using QingzhouDock.Shell;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow
{
    private const string ReorderFormat = "QingzhouDock.Desktop.ItemId";
    private Guid? draggedItemId;
    private TileDrag? tileDrag;
    private long recycleGeneration;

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
        if (drop.Effect == DragDropEffects.None)
        {
            ClearDropMarker();
            return;
        }

        StopDockHover();
        if (drop.Recycle is { } bin)
        {
            var origin = bin.Button.TranslatePoint(new Point(), this);
            SetDropMarker(origin, bin.Button.ActualWidth, bin.Button.ActualHeight, isRecycle: true);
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
        e.Effects = drop.Effect;
        e.Handled = true;
        ClearDropMarker();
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

        if (drop.Recycle is not null)
            await RecyclePaths(paths);
        else
            await SaveDockChange(configuration => PinPaths(configuration, paths, before));
    }

    private DropTarget GetDropTarget(DragEventArgs e)
    {
        if (!expanded || MenuOpen || positionDrag is not null)
            return new(DragDropEffects.None);

        DockTile? before = TileAfter(e.GetPosition(Slots));
        if (draggedItemId is { } ownItem && e.Data.GetData(ReorderFormat, autoConvert: false) is string ownId &&
            Guid.TryParse(ownId, out Guid id) && id == ownItem)
            return new(e.AllowedEffects & DragDropEffects.Move, before, id);

        if (!e.Data.GetDataPresent(DataFormats.FileDrop, autoConvert: false))
            return new(DragDropEffects.None);

        // The Dock performs the file action. The drag source keeps ownership of its data.
        DragDropEffects allowed = e.AllowedEffects;
        DragDropEffects effect = allowed.HasFlag(DragDropEffects.Link) ? DragDropEffects.Link : allowed & DragDropEffects.Copy;
        Button? over = ButtonFrom(e.OriginalSource);
        DockTile? bin = tiles.Values.FirstOrDefault(tile => ReferenceEquals(tile.Button, over) &&
            tile.Item.Source.KnownLocation == DockKnownLocation.RecycleBin);
        return new(effect, before, Recycle: bin);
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

    private void SetDropMarker(Point origin, double width, double height, bool isRecycle = false)
    {
        Canvas.SetLeft(DropMarker, origin.X);
        Canvas.SetTop(DropMarker, origin.Y);
        DropMarker.Width = width;
        DropMarker.Height = height;
        DropMarker.CornerRadius = new CornerRadius(isRecycle ? 6 : 2);
        DropMarker.BorderThickness = new Thickness(isRecycle ? 2 : 0);
        DropMarker.SetResourceReference(Border.BorderBrushProperty, "DockFocus");
        if (isRecycle)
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
    private sealed record DropTarget(DragDropEffects Effect, DockTile? Before = null, Guid? ItemId = null, DockTile? Recycle = null);
}
