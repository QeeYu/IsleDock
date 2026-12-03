using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using QingzhouDock.Services;
using WpfDock = System.Windows.Controls.Dock;

namespace QingzhouDock.FolderPanel;

internal sealed record FolderScrollAnchor(string? StableId, double Offset, double InRowOffset);

internal sealed class FolderViewport : ScrollViewer
{
    private readonly Canvas canvas = new() { ClipToBounds = true };
    private readonly Border insertion = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false, CornerRadius = new(1) };
    private readonly Dictionary<int, FolderTile> active = new();
    private readonly Stack<FolderTile> pool = new();
    private readonly IShellIconService icons;
    private readonly object iconGate = new();
    private readonly Dictionary<FolderTile, Action> pendingIcons = new();
    private IReadOnlyList<DirectoryEntry> entries = [];
    private IReadOnlyDictionary<string, FolderEntryLabel> labels = FolderEntryLabels.Empty;
    private FolderPanelPlacement placement;
    private long generation;
    private bool isList;
    private bool renderingPaused;
    private bool iconPresentationPaused;
    private bool iconFlushQueued;
    private string? selection;
    private (FolderTile Tile, DirectoryEntry Entry, long Generation)? pressed;
    private (int First, int PastLast, double Width)? renderedRows;
    private ArrangementDrag? drag;
    private bool arranging;

    internal FolderViewport(IShellIconService icons)
    {
        this.icons = icons;
        insertion.SetResourceReference(Border.BackgroundProperty, "FolderPanelAccent");
        Panel.SetZIndex(insertion, 1);
        canvas.Children.Add(insertion);
        Content = canvas;
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Focusable = false;
        CanContentScroll = false;
        PanningMode = PanningMode.VerticalOnly;
        ScrollChanged += (_, _) => { RenderRows(); if (drag?.Active == true) ShowInsertion(Mouse.GetPosition(canvas)); };
        SizeChanged += (_, _) => RenderRows();
    }

    internal event Action<DirectoryEntry, bool>? Invoked;
    internal event Action<DirectoryEntry>? ItemFocused;
    internal event Action? SlotsReady;
    internal event Action<DirectoryEntry, ScreenPixelPoint>? MenuRequested;
    internal event Action? GestureEnded;
    internal event Action<string, string?>? ReorderRequested;
    internal bool HasPointerGesture => pressed is not null || drag is not null;
    internal bool Arranging
    {
        get => arranging;
        set
        {
            if (arranging == value)
                return;
            arranging = value;
            if (!value)
                CancelArrangementDrag();
        }
    }
    internal bool HasTileFocus => IsKeyboardFocusWithin;
    internal int IconsRequested { get; private set; }
    internal int PeakContainerCount { get; private set; }
    internal int ContainerCount => active.Count;
    internal int VisibleCount => Math.Max(1, (int)Math.Floor(ViewportHeight / Math.Max(1, placement.RowHeight))) * Math.Max(1, placement.Columns);

    internal static int IconPixels(double logicalSize, double scale) => Math.Max(16, (int)Math.Round(logicalSize * scale));

    internal void WarmUp()
    {
        // Measure a representative tile against the panel's resources before a real directory is opened.
        var tile = CreateTile();
        canvas.Children.Add(tile);
        tile.WarmUp();
        canvas.Children.Remove(tile);
        pool.Push(tile);
    }

    internal void PauseRendering() => renderingPaused = true;

    internal void ResumeRendering()
    {
        renderingPaused = false;
        RenderRows();
    }

    internal void PauseIconPresentation(bool pause)
    {
        if (pause)
            FlushIcons();
        lock (iconGate)
        {
            iconPresentationPaused = pause;
            ScheduleIconFlush();
        }
    }

    private void QueueIconUpdate(FolderTile tile, CancellationToken cancellation, Action apply)
    {
        lock (iconGate)
        {
            if (cancellation.IsCancellationRequested)
                return;
            pendingIcons[tile] = apply;
            ScheduleIconFlush();
        }
    }

    private void ScheduleIconFlush()
    {
        if (iconPresentationPaused || iconFlushQueued || pendingIcons.Count == 0)
            return;
        iconFlushQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushIcons));
    }

    private void FlushIcons()
    {
        Action[] updates;
        lock (iconGate)
        {
            iconFlushQueued = false;
            if (iconPresentationPaused || pendingIcons.Count == 0)
                return;
            updates = pendingIcons.Values.ToArray();
            pendingIcons.Clear();
        }
        foreach (var apply in updates)
            apply();
    }

    internal void SetModel(IReadOnlyList<DirectoryEntry> items, IReadOnlyDictionary<string, FolderEntryLabel> displayLabels,
        FolderPanelPlacement layout, bool list, long version, string? selectedId, (double Width, double Height)? initialViewport = null)
    {
        entries = items;
        labels = displayLabels;
        placement = layout;
        generation = version;
        isList = list;
        selection = selectedId;
        renderedRows = null;
        if (layout.Columns > 0)
            canvas.Height = Math.Ceiling(items.Count / (double)layout.Columns) * layout.RowHeight;
        if (initialViewport is { } size)
            RenderRows(size.Width, size.Height, 0);
        else
            RenderRows();
    }

    internal void Reset()
    {
        CancelArrangementDrag();
        pressed = null;
        entries = [];
        labels = FolderEntryLabels.Empty;
        foreach (var position in active.Keys.ToArray())
            Recycle(position);
        renderedRows = null;
        lock (iconGate)
            pendingIcons.Clear();
        IconsRequested = 0;
        PeakContainerCount = 0;
        canvas.Height = 0;
        ScrollToTop();
    }

    internal void Select(string? stableId)
    {
        selection = stableId;
        foreach (var tile in active.Values)
            tile.SetSelected(tile.Entry?.Source.StableId == stableId);
    }

    internal FolderScrollAnchor ReadAnchor()
    {
        if (placement.RowHeight <= 0)
            return new(null, VerticalOffset, 0);
        var row = Math.Max(0, (int)Math.Floor(VerticalOffset / placement.RowHeight));
        var first = row * placement.Columns;
        return new(first < entries.Count ? entries[first].Source.StableId : null, VerticalOffset, VerticalOffset - row * placement.RowHeight);
    }

    internal void RestoreAnchor(FolderScrollAnchor anchor, int itemIndex)
    {
        var offset = itemIndex >= 0 && placement.Columns > 0
            ? (itemIndex / placement.Columns) * placement.RowHeight + anchor.InRowOffset
            : anchor.Offset;
        ScrollToVerticalOffset(offset);
    }

    internal bool FocusItem(int index, bool ensureVisible)
    {
        if (index < 0 || index >= entries.Count || placement.Columns < 1)
            return false;
        if (ensureVisible)
        {
            var top = (index / placement.Columns) * placement.RowHeight;
            var currentOffset = VerticalOffset;
            var offset = currentOffset;
            if (top < currentOffset)
                offset = top;
            else if (top + placement.RowHeight > currentOffset + ViewportHeight)
                offset = top + placement.RowHeight - ViewportHeight;
            if (offset != currentOffset)
                ScrollToVerticalOffset(offset);
            if (offset != currentOffset || !active.ContainsKey(index))
            {
                UpdateLayout();
                RenderRows();
            }
        }
        return active.TryGetValue(index, out var tile) && tile.Focus();
    }

    internal ScreenPixelPoint? MenuPointFor(int index)
    {
        if (!active.TryGetValue(index, out var tile) || !tile.IsVisible)
            return null;
        return FromPoint(tile.PointToScreen(new Point(tile.ActualWidth / 2, tile.ActualHeight / 2)));
    }

    internal DirectoryEntry? EntryAt(int index) => active.TryGetValue(index, out var tile) ? tile.Entry : null;

    internal FolderEntryLabel? LabelAt(int index) => active.TryGetValue(index, out var tile) ? tile.Label : null;

    internal static bool IsFolderTileInput(object? source) => TileFrom(source)?.Entry?.Kind == DockItemKind.Folder;

    private static FolderTile? TileFrom(object? source)
    {
        for (var visual = source as Visual; visual is not null; visual = VisualTreeHelper.GetParent(visual) as Visual)
        {
            if (visual is FolderTile tile)
                return tile;
        }
        return null;
    }

    private void RenderRows() => RenderRows(ViewportWidth, ViewportHeight, VerticalOffset);

    private void RenderRows(double viewportWidth, double viewportHeight, double viewportOffset)
    {
        if (renderingPaused || pressed is not null || placement.Columns < 1 || placement.RowHeight <= 0 || viewportHeight <= 0)
            return;
        var needsReadySignal = active.Count == 0;
        var visibleTopRow = Math.Max(0, (int)Math.Floor(viewportOffset / placement.RowHeight));
        var visibleEndRow = (int)Math.Ceiling((viewportOffset + viewportHeight) / placement.RowHeight);
        var first = Math.Max(0, visibleTopRow - 1) * placement.Columns;
        var pastLast = Math.Min(entries.Count, (visibleEndRow + 1) * placement.Columns);
        var rows = (first, pastLast, viewportWidth);
        if (renderedRows == rows)
            return;
        renderedRows = rows;
        ReconcileRows(first, pastLast);

        var width = isList ? Math.Max(1, viewportWidth) : Math.Min(placement.TileWidth,
            Math.Max(1, viewportWidth / placement.Columns));
        var padding = isList ? 0 : Math.Max(0, (viewportWidth - width * placement.Columns) / 2);
        var horizontalGap = isList ? 0 : Math.Min(placement.ItemSpacing, Math.Max(0, width - 1));
        var verticalGap = Math.Min(placement.ItemSpacing, Math.Max(0, placement.RowHeight - 1));
        for (var index = first; index < pastLast; index++)
        {
            if (!active.TryGetValue(index, out var tile))
            {
                tile = pool.Count > 0 ? pool.Pop() : CreateTile();
                active.Add(index, tile);
                canvas.Children.Add(tile);
            }
            var item = entries[index];
            tile.Width = width - horizontalGap;
            tile.Height = placement.RowHeight - verticalGap;
            Canvas.SetLeft(tile, padding + (index % placement.Columns) * width + horizontalGap / 2);
            Canvas.SetTop(tile, (index / placement.Columns) * placement.RowHeight + verticalGap / 2);
            tile.Bind(item, labels[item.Source.StableId], isList, generation, placement.Scale, placement.IconSize,
                item.Source.StableId == selection);
        }
        PeakContainerCount = Math.Max(PeakContainerCount, active.Count);
        if (needsReadySignal && active.Count > 0)
            SlotsReady?.Invoke();
    }

    private void ReconcileRows(int start, int end)
    {
        // Preserve controls by source identity when the first completed sort moves their slots.
        var visibleIndexes = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var index = start; index < end; index++)
            visibleIndexes.Add(entries[index].Source.StableId, index);
        foreach (var index in active.Keys.ToArray())
        {
            if (active[index].Entry is not { } entry || !visibleIndexes.ContainsKey(entry.Source.StableId))
                Recycle(index);
        }
        var retained = active.Values.ToArray();
        active.Clear();
        foreach (var tile in retained)
            active.Add(visibleIndexes[tile.Entry!.Source.StableId], tile);
    }

    private void Recycle(int index)
    {
        var tile = active[index];
        active.Remove(index);
        tile.Unbind();
        canvas.Children.Remove(tile);
        pool.Push(tile);
    }

    private FolderTile CreateTile()
    {
        var tile = new FolderTile(icons, () => IconsRequested++, QueueIconUpdate);
        tile.GotKeyboardFocus += (_, _) =>
        {
            if (tile.Entry is { } item)
                ItemFocused?.Invoke(item);
        };
        tile.PreviewMouseLeftButtonDown += (_, _) => StartGesture(tile);
        tile.PreviewMouseRightButtonDown += (_, _) =>
        {
            StartGesture(tile);
            tile.CaptureMouse();
        };
        tile.PreviewMouseLeftButtonUp += (_, _) => QueueEndGesture();
        tile.LostMouseCapture += (_, _) => QueueEndGesture();
        tile.Click += (_, _) =>
        {
            var item = GestureEntry(tile) ?? (pressed is null ? tile.Entry : null);
            if (item is not null)
                Invoked?.Invoke(item, (Keyboard.Modifiers & ModifierKeys.Control) != 0);
        };
        tile.PreviewMouseRightButtonUp += (_, e) =>
        {
            var item = GestureEntry(tile);
            var position = e.GetPosition(tile);
            if (item is not null && new Rect(tile.RenderSize).Contains(position))
            {
                e.Handled = true;
                MenuRequested?.Invoke(item, FromPoint(tile.PointToScreen(position)));
            }
            if (tile.IsMouseCaptured)
                tile.ReleaseMouseCapture();
            QueueEndGesture();
        };
        return tile;
    }

    protected override void OnPreviewMouseUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseUp(e);
        if (drag is { } current && e.ChangedButton == MouseButton.Left)
        {
            e.Handled = true;
            int? index = current.Active ? ShowInsertion(e.GetPosition(canvas)) : null;
            CancelArrangementDrag();
            if (index is { } target)
                ReorderRequested?.Invoke(current.Source, target == entries.Count ? null : entries[target].Source.StableId);
            return;
        }
        QueueEndGesture();
    }

    protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseDown(e);
        if (!Arranging || TileFrom(e.OriginalSource)?.Entry is not { } entry)
            return;
        e.Handled = true;
        if (e.ChangedButton == MouseButton.Left && CaptureMouse())
            drag = new(entry.Source.StableId, e.GetPosition(this));
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (drag is not { } current)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelArrangementDrag();
            return;
        }
        var delta = e.GetPosition(this) - current.Origin;
        current.Active |= Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance ||
            Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance;
        if (current.Active)
            ShowInsertion(e.GetPosition(canvas));
        e.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (e.OriginalSource == this)
            CancelArrangementDrag();
    }

    private int? ShowInsertion(Point point)
    {
        double withinViewY = point.Y - VerticalOffset;
        if (point.X < 0 || point.X >= ViewportWidth || withinViewY < 0 || withinViewY >= ViewportHeight ||
            entries.Count == 0 || placement.Columns == 0)
        {
            insertion.Visibility = Visibility.Collapsed;
            return null;
        }

        int row = Math.Max(0, (int)(point.Y / placement.RowHeight));
        double width = isList ? ViewportWidth : Math.Min(placement.TileWidth, Math.Max(1, ViewportWidth / placement.Columns));
        double padding = isList ? 0 : Math.Max(0, (ViewportWidth - width * placement.Columns) / 2);
        int index = isList ? (int)Math.Floor(point.Y / placement.RowHeight + .5) :
            row * placement.Columns + Math.Clamp((int)Math.Floor((point.X - padding) / width + .5), 0, placement.Columns);
        index = Math.Clamp(index, 0, entries.Count);
        int markRow = isList ? index : Math.Min(row, (entries.Count - 1) / placement.Columns);
        int column = isList ? 0 : index - markRow * placement.Columns;
        insertion.Width = isList ? Math.Max(1, width - 4) : 2;
        insertion.Height = isList ? 2 : Math.Max(2, placement.RowHeight - 8);
        Canvas.SetLeft(insertion, isList ? 2 : Math.Clamp(padding + column * width, 0, Math.Max(0, ViewportWidth - 2)));
        Canvas.SetTop(insertion, isList ? Math.Clamp(markRow * placement.RowHeight - 1, 0, Math.Max(0, canvas.Height - 2)) : markRow * placement.RowHeight + 4);
        insertion.Visibility = Visibility.Visible;
        return index;
    }

    private void CancelArrangementDrag()
    {
        drag = null;
        insertion.Visibility = Visibility.Collapsed;
        if (IsMouseCaptured)
            ReleaseMouseCapture();
    }

    private sealed record ArrangementDrag(string Source, Point Origin)
    {
        internal bool Active { get; set; }
    }

    private static ScreenPixelPoint FromPoint(Point point) => new((int)Math.Round(point.X), (int)Math.Round(point.Y));

    private void StartGesture(FolderTile tile)
    {
        if (tile.Entry is { } item)
            pressed = (tile, item, generation);
    }

    private DirectoryEntry? GestureEntry(FolderTile tile) => pressed is { } gesture &&
        gesture.Tile == tile && generation == gesture.Generation ? gesture.Entry : null;

    private void QueueEndGesture()
    {
        if (pressed is not { } gesture)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
        {
            if (pressed != gesture)
                return;
            pressed = null;
            GestureEnded?.Invoke();
            RenderRows();
        }));
    }
}

internal sealed class FolderTile : Button
{
    private readonly IShellIconService icons;
    private readonly Action reportRequest;
    private readonly Action<FolderTile, CancellationToken, Action> queueIconUpdate;
    private readonly Image icon = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock placeholder = new() { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock label = new() { TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 17, LineStackingStrategy = LineStackingStrategy.BlockLineHeight };
    private readonly TextBlock extension = new() { FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly TextBlock enter = new() { Text = "›", FontSize = 17, Margin = new Thickness(5, 0, 0, 0),
        VerticalAlignment = VerticalAlignment.Center };
    private readonly Grid content = new();
    private readonly Grid imageHost = new();
    private readonly DockPanel caption = new();
    private CancellationTokenSource? iconCancellation;
    private long generation;
    private int pixelSize;
    private double iconSize;
    private bool? list;
    private bool selected;

    internal FolderTile(IShellIconService icons, Action reportRequest, Action<FolderTile, CancellationToken, Action> queueIconUpdate)
    {
        this.icons = icons;
        this.reportRequest = reportRequest;
        this.queueIconUpdate = queueIconUpdate;
        Content = content;
        ClickMode = ClickMode.Release;
        Background = Brushes.Transparent;
        FontSize = 13;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Padding = new Thickness(5);
        imageHost.Children.Add(placeholder);
        imageHost.Children.Add(icon);
        extension.SetResourceReference(TextBlock.ForegroundProperty, FolderPanelWindow.MutedColor);
        caption.Children.Add(extension);
        caption.Children.Add(label);
        content.Children.Add(imageHost);
        content.Children.Add(caption);
        content.Children.Add(enter);
        SetResourceReference(StyleProperty, FolderPanelWindow.TileStyle);
        SetResourceReference(ForegroundProperty, FolderPanelWindow.ForegroundColor);
    }

    internal DirectoryEntry? Entry { get; private set; }
    internal FolderEntryLabel Label => new(label.Text, extension.Visibility == Visibility.Visible ? extension.Text : null);

    internal void WarmUp()
    {
        LayoutTile(false, 32);
        placeholder.Text = "\uE8B7";
        label.Text = "文件夹";
        var size = new Size(72, 80);
        Measure(size);
        Arrange(new Rect(size));
    }


    internal void Bind(DirectoryEntry entry, FolderEntryLabel displayLabel, bool listMode, long version, double scale,
        double logicalSize, bool selected)
    {
        SetSelected(selected);
        var size = FolderViewport.IconPixels(logicalSize, scale);
        if (Entry == entry && Label == displayLabel && generation == version && pixelSize == size && list == listMode && iconSize == logicalSize)
            return;
        Unbind();
        Entry = entry;
        generation = version;
        pixelSize = size;
        if (list != listMode || iconSize != logicalSize)
            LayoutTile(listMode, logicalSize);
        label.Text = displayLabel.Title;
        extension.Text = displayLabel.Extension ?? "";
        extension.Visibility = displayLabel.Extension is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, displayLabel.Extension is null ? displayLabel.Title : $"{displayLabel.Title} ({displayLabel.Extension})");
        placeholder.Text = entry.Kind == DockItemKind.Folder ? "\uE8B7" : "\uE8A5";
        enter.Visibility = entry.Kind == DockItemKind.Folder ? Visibility.Visible : Visibility.Collapsed;
        iconCancellation = new();
        reportRequest();
        _ = LoadIconAsync(entry, version, size, iconCancellation.Token);
    }

    internal void SetSelected(bool selected)
    {
        if (this.selected == selected)
            return;
        this.selected = selected;
        if (selected)
            SetResourceReference(BorderBrushProperty, FolderPanelWindow.SelectionColor);
        else
            ClearValue(BorderBrushProperty);
    }

    internal void Unbind()
    {
        iconCancellation?.Cancel();
        iconCancellation?.Dispose();
        iconCancellation = null;
        Entry = null;
        icon.Source = null;
        placeholder.Opacity = 1;
    }

    private void LayoutTile(bool listMode, double logicalSize)
    {
        list = listMode;
        iconSize = logicalSize;
        Padding = new Thickness(5, listMode ? 4 : 2, 5, listMode ? 4 : 2);
        content.ColumnDefinitions.Clear();
        content.RowDefinitions.Clear();
        imageHost.Width = logicalSize;
        imageHost.Height = logicalSize;
        placeholder.FontSize = Math.Max(10, logicalSize - 4);
        label.TextWrapping = listMode ? TextWrapping.NoWrap : TextWrapping.Wrap;
        label.TextAlignment = listMode ? TextAlignment.Left : TextAlignment.Center;
        label.VerticalAlignment = listMode ? VerticalAlignment.Center : VerticalAlignment.Top;
        caption.MaxHeight = listMode ? 20 : 34;
        caption.VerticalAlignment = listMode ? VerticalAlignment.Center : VerticalAlignment.Top;
        DockPanel.SetDock(extension, listMode ? WpfDock.Right : WpfDock.Bottom);
        extension.Margin = listMode ? new Thickness(8, 0, 2, 0) : new Thickness(0);
        extension.MaxWidth = listMode ? 64 : double.PositiveInfinity;
        extension.TextAlignment = listMode ? TextAlignment.Right : TextAlignment.Center;
        Grid.SetRow(imageHost, 0);
        Grid.SetRow(caption, listMode ? 0 : 1);
        Grid.SetRow(enter, 0);
        Grid.SetColumn(imageHost, 0);
        Grid.SetColumn(caption, listMode ? 1 : 0);
        Grid.SetColumn(enter, listMode ? 2 : 0);
        if (listMode)
        {
            content.ColumnDefinitions.Add(new() { Width = new GridLength(logicalSize + 11) });
            content.ColumnDefinitions.Add(new());
            content.ColumnDefinitions.Add(new() { Width = new GridLength(20) });
            enter.HorizontalAlignment = HorizontalAlignment.Center;
        }
        else
        {
            content.RowDefinitions.Add(new() { Height = new GridLength(logicalSize + 8) });
            content.RowDefinitions.Add(new());
            enter.HorizontalAlignment = HorizontalAlignment.Right;
            enter.VerticalAlignment = VerticalAlignment.Bottom;
        }
    }

    private async Task LoadIconAsync(DirectoryEntry entry, long version, int size, CancellationToken token)
    {
        try
        {
            var pending = icons.GetIconAsync(new(entry.Source, size, version), token);
            if (pending.IsCompletedSuccessfully)
            {
                PresentIcon(entry, pending.Result, token);
                return;
            }

            var result = await pending.ConfigureAwait(false);
            if (result is not { Status: ShellIconStatus.Loaded, Image: not null })
                return;
            queueIconUpdate(this, token, () => PresentIcon(entry, result, token));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception exception) { System.Diagnostics.Debug.WriteLine(exception); }
    }

    private void PresentIcon(DirectoryEntry entry, ShellIconResult result, CancellationToken token)
    {
        if (!token.IsCancellationRequested && Entry == entry && generation == result.Generation &&
            result.StableId == entry.Source.StableId && result is { Status: ShellIconStatus.Loaded, Image: { } image })
        {
            icon.Source = image;
            placeholder.Opacity = 0;
        }
    }
}
