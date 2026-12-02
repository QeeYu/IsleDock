using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow
{
    private bool MenuOpen => dockMenu is { IsOpen: true } || folderRequest is { } request &&
        context.FolderPanel.State is { IsOpen: true, IsMenuOpen: true } state && state.Generation == request.Generation;

    private bool PointerInPanel => folderRequest is { } request &&
        context.FolderPanel.State is { IsOpen: true, IsPointerInside: true } state && state.Generation == request.Generation;

    private static DispatcherTimer NewTimer(Action action)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Input);
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            action();
        };
        return timer;
    }

    private static void Restart(DispatcherTimer timer, int delay)
    {
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(delay);
        timer.Start();
    }

    private void RebuildTiles()
    {
        ClearPointerMotion(animate: false);
        ResetFileDrop();
        ClearDropMarker();
        hover.Stop();
        hoverTile = null;
        iconRequests?.Cancel();
        iconRequests?.Dispose();
        iconRequests = null;
        HideNotice();
        Slots.Children.Clear();
        tiles.Clear();

        foreach (DockItem item in effective.Items)
        {
            var tile = CreateTile(item.DisplayName, Glyph(item.Kind));
            tiles.Add(item.Id, new DockTile(item, tile.Button, tile.Image));
            DockTile current = tiles[item.Id];
            tile.Button.MouseEnter += (_, _) => OnTileEnter(current);
            tile.Button.MouseLeave += (_, _) => OnTileLeave(current);
            tile.Button.Click += async (_, _) => await OnTileClick(current, TileClickMode(current.Item),
                explicitClick: tile.Button.IsMouseClick);
            EnableTileDrag(current);
            tile.Button.PreviewMouseDown += async (_, e) => await OnTileMiddleClick(current, e);
            Slots.Children.Add(tile.Button);
        }

        if (tiles.Count == 0)
        {
            var button = CreateTile(App.String("TraySettings"), "\uE713").Button;
            button.Click += (_, _) => context.ShowSettings();
            Slots.Children.Add(button);
        }
    }

    private (DockTileButton Button, Image Image) CreateTile(string label, string glyph)
    {
        // Keep the button's base hit area in place while its artwork moves.
        var icon = new Grid
        {
            RenderTransform = CreateMotionTransform(),
            RenderTransformOrigin = new Point(0.5, 0.5)
        };
        var placeholder = new TextBlock
        {
            Text = glyph,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, "DockForeground");
        var image = new Image { Stretch = Stretch.Uniform, Visibility = Visibility.Hidden };
        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality);
        icon.Children.Add(placeholder);
        icon.Children.Add(image);

        var button = new DockTileButton
        {
            Content = icon,
            Style = (Style)FindResource("DockTile")
        };
        button.Click += (_, _) => PlayClickMotion(button);
        AutomationProperties.SetName(button, label);
        return (button, image);
    }

    private static string Glyph(DockItemKind kind) => kind switch
    {
        DockItemKind.Folder => "\uE8B7",
        DockItemKind.Document => "\uE8A5",
        DockItemKind.InternetShortcut => "\uE774",
        DockItemKind.SystemLocation => "\uE770",
        _ => "\uECAA"
    };

    private void OnTileEnter(DockTile tile)
    {
        if (!CanHoverFolder(tile.Item) || MenuOpen || EditingDock ||
            folderRequest?.Item.Id == tile.Item.Id)
            return;

        hoverTile = tile;
        Restart(hover, effective.Behavior.FolderHoverDelayMs);
    }

    private void OnTileLeave(DockTile tile)
    {
        if (ReferenceEquals(hoverTile, tile))
        {
            hover.Stop();
            hoverTile = null;
        }
    }

    private bool CanHoverFolder(DockItem item) => OpensPanel(item) && (folderRequest?.Activity == DockFolderActivity.Held
        ? effective.Behavior.HoverSwitchHeldFolders : effective.Behavior.HoverFolderPreview);

    private static bool OpensPanel(DockItem item) =>
        item.Kind == DockItemKind.Folder && item.FolderOpenMode != FolderOpenMode.Explorer;

    public bool TryActivate(Guid itemId)
    {
        if (disposed || MenuOpen || !tiles.TryGetValue(itemId, out DockTile? tile))
            return false;
        if (OpensPanel(tile.Item))
        {
            ((IDockSurface)this).Show();
            tile.Button.BringIntoView();
            UpdateLayout();
            if (!TryGetAnchor(itemId, out _))
                return false;
        }
        _ = OnTileClick(tile);
        return true;
    }

    private void OnHoverElapsed()
    {
        DockTile? tile = hoverTile;
        hoverTile = null;
        if (tile is not null && tile.Button.IsMouseOver)
            OpenHoveredFolder(tile.Item);
    }

    private void OpenHoveredFolder(DockItem item)
    {
        if (!CanHoverFolder(item) || MenuOpen || EditingDock || folderRequest?.Item.Id == item.Id)
            return;

        if (folderRequest is { Activity: DockFolderActivity.Held } held)
            ShowFolder(item, DockFolderActivity.Held, held.ExplicitClick);
        else
            ShowFolder(item, DockFolderActivity.Preview);
    }

    private async Task OnTileMiddleClick(DockTile tile, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || effective.Behavior.NewWindowGesture != DockNewWindowGesture.MiddleClick ||
            !SupportsWindowActions(tile.Item))
            return;

        e.Handled = true;
        PlayClickMotion(tile.Button);
        await OnTileClick(tile, ShellLaunchMode.NewWindow);
    }

    private static bool SupportsWindowActions(DockItem item) => item.Kind is DockItemKind.Application or DockItemKind.Shortcut;

    private ShellLaunchMode TileClickMode(DockItem item)
    {
        if (!SupportsWindowActions(item))
            return ShellLaunchMode.Open;

        return effective.Behavior.NewWindowGesture == DockNewWindowGesture.ControlClick && DockWindows.IsControlPressed()
            ? ShellLaunchMode.NewWindow : ShellLaunchMode.ToggleApplication;
    }

    private async Task OnTileClick(DockTile tile, ShellLaunchMode mode = ShellLaunchMode.Open, bool explicitClick = false)
    {
        if (disposed || MenuOpen)
            return;

        HideNotice();
        hover.Stop();
        hoverTile = null;
        if (OpensPanel(tile.Item))
        {
            if (folderRequest is { Activity: DockFolderActivity.Held } active && active.Item.Id == tile.Item.Id &&
                (!explicitClick || active.ExplicitClick))
            {
                CloseFolder();
                ScheduleLeave();
                return;
            }

            ShowFolder(tile.Item, DockFolderActivity.Held, explicitClick);
            return;
        }

        CloseFolder();
        await Launch(tile, mode);
    }

    private void ShowFolder(DockItem item, DockFolderActivity activity, bool explicitClick = false)
    {
        if (source is null || !TryGetAnchor(item.Id, out DockAnchor? anchor) || anchor is null)
            return;

        leave.Stop();
        DockFolderRequest request;
        if (folderRequest is { } current && current.Item.Id == item.Id)
        {
            if (current.Activity == activity && (!explicitClick || current.ExplicitClick))
                return;
            request = current with { Activity = activity, Anchor = anchor, ExplicitClick = current.ExplicitClick || explicitClick };
        }
        else
        {
            // Let the panel replace its contents in place without hiding its window.
            request = new DockFolderRequest(item, anchor, activity, ++nextFolderGeneration, source.Handle, explicitClick);
        }

        bool selecting = activity == DockFolderActivity.Held;
        folderRequest = request;
        context.FolderPanel.Open(request);
        if (selecting && !context.FolderPanel.State.IsOpen)
            ShowNotice(item.DisplayName, "无法打开文件夹面板。", tiles[item.Id].Button);
    }

    private void CloseFolder()
    {
        if (folderRequest is not { } request || MenuOpen)
            return;

        folderRequest = null;
        folderMenuWasOpen = false;
        context.FolderPanel.Close(request.Generation);
    }

    private void UpdateFolderAnchor()
    {
        if (folderRequest is not { } request || MenuOpen)
            return;

        if (!TryGetAnchor(request.Item.Id, out DockAnchor? anchor) || anchor is null)
        {
            if (!IsMeasureValid || !IsArrangeValid)
                return;
            CloseFolder();
        }
        else if (request.Anchor != anchor)
        {
            folderRequest = request with { Anchor = anchor };
            context.FolderPanel.UpdateAnchor(request.Generation, anchor);
        }
    }

    private void OnPanelStateChanged(object? sender, EventArgs e)
    {
        FolderPanelState state = context.FolderPanel.State;
        if (folderRequest is not { } request || state.Generation != request.Generation)
            return;

        bool menuClosed = folderMenuWasOpen && !state.IsMenuOpen;
        folderMenuWasOpen = state.IsOpen && state.IsMenuOpen;
        if (!state.IsOpen)
        {
            folderRequest = null;
            ScheduleLeave();
            QueueDisplayUpdate();
            return;
        }

        if (state.Activity == DockFolderActivity.Held && request.Activity == DockFolderActivity.Preview)
            folderRequest = request with { Activity = DockFolderActivity.Held };

        if (state.IsMenuOpen)
        {
            hover.Stop();
            hoverTile = null;
            leave.Stop();
            return;
        }

        ScheduleLeave();
        if (menuClosed)
            QueueDisplayUpdate();
    }

    private void ScheduleLeave(int minimumDelay = 0)
    {
        leave.Stop();
        if (disposed || !wantsVisible || !expanded || Bar.IsMouseOver || PointerInPanel || MenuOpen || EditingDock ||
            folderRequest?.Activity == DockFolderActivity.Held ||
            folderRequest is null && effective.Behavior.AutoHide == DockAutoHide.Never)
            return;

        Restart(leave, Math.Max(effective.Behavior.FolderLeaveDelayMs, minimumDelay));
    }

    private void OnLeaveElapsed()
    {
        if (Bar.IsMouseOver || PointerInPanel || MenuOpen || EditingDock || folderRequest?.Activity == DockFolderActivity.Held)
            return;

        CloseFolder();
        if (effective.Behavior.AutoHide == DockAutoHide.WhenPointerLeaves)
            SetExpanded(false);
    }

    private void RevealFromEdge()
    {
        SetExpanded(true);
        ScheduleLeave();
    }

    private void SetExpanded(bool value)
    {
        if (value == expanded)
            return;

        expanded = value;
        Bar.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
        Backplate.Visibility = Bar.Visibility;
        EdgeSensor.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        if (!value)
        {
            ClearPointerMotion(animate: false);
            HideNotice();
        }
        QueueDisplayUpdate();
    }

    private void ScrollDock(object sender, MouseWheelEventArgs e)
    {
        if (MenuOpen)
        {
            e.Handled = true;
            return;
        }

        double change = -e.Delta / 120.0 * (iconSize + 6 + spacing);
        if (DockGeometry.Horizontal(effective.Layout.Edge) && Viewport.ScrollableWidth > 0)
        {
            Viewport.ScrollToHorizontalOffset(Viewport.HorizontalOffset + change);
            e.Handled = true;
        }
        else if (Viewport.ScrollableHeight > 0)
        {
            Viewport.ScrollToVerticalOffset(Viewport.VerticalOffset + change);
            e.Handled = true;
        }
    }

    private async Task Launch(DockTile tile, ShellLaunchMode mode,
        Func<LaunchRequest, CancellationToken, Task<LaunchResult>>? command = null)
    {
        if (source is null)
            return;

        long generation = ++nextLaunchGeneration;
        long folderGenerationAtDispatch = nextFolderGeneration;
        CancellationToken cancellationToken = lifetime.Token;
        try
        {
            LaunchResult result = await (command ?? context.Launcher.LaunchAsync)(
                new LaunchRequest(Identity(tile.Item), tile.Item.Launch, generation, source.Handle, mode), cancellationToken);
            if (disposed || result.Generation != nextLaunchGeneration ||
                !tiles.TryGetValue(tile.Item.Id, out DockTile? current) || !ReferenceEquals(current, tile))
                return;

            string? message = result.Status switch
            {
                ShellLaunchStatus.Dispatched or ShellLaunchStatus.Canceled => null,
                ShellLaunchStatus.Missing => "找不到启动目标。",
                ShellLaunchStatus.AccessDenied => "没有打开权限。",
                ShellLaunchStatus.RestoreUnavailable => "应用已运行，请通过系统托盘打开。",
                ShellLaunchStatus.Unavailable => "Windows 启动服务当前不可用。",
                _ => "启动失败。"
            };
            if (message is not null)
                NotifyLaunchFailure(tile, message, folderGenerationAtDispatch);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            if (!disposed && generation == nextLaunchGeneration)
                NotifyLaunchFailure(tile, "启动失败。", folderGenerationAtDispatch);
        }
    }

    private void NotifyLaunchFailure(DockTile tile, string message, long folderGenerationAtDispatch)
    {
        if (MenuOpen || nextFolderGeneration != folderGenerationAtDispatch)
            context.Notify($"{tile.Item.DisplayName} · {message}");
        else
            ShowNotice(tile.Item.DisplayName, message, tile.Button);
    }

    private void ShowNotice(string title, string message, Button target)
    {
        if (!PresentNotice($"{title} · {message}", target))
            context.Notify($"{title} · {message}");
        else
            Restart(noticeTimer, 3500);
    }

    private bool PresentNotice(string text, Button target)
    {
        if (!IsVisible || !expanded || !target.IsVisible || !DesktopWindowLayer.IsAttached(nativeWindow) ||
            DockDisplay.Find(effective.Layout.MonitorId) is not { } display)
            return false;

        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 280 };
        var content = new Border
        {
            Child = label,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 6, 10, 6),
            IsHitTestVisible = false
        };
        content.Background = Brush(effective.Layout.Theme == DockTheme.Dark ||
            effective.Layout.Theme == DockTheme.System && SystemPrefersDark() ? 0x242A35 : 0xF7F9FC);
        if (SystemParameters.HighContrast)
            content.Background = SystemColors.WindowBrush;
        content.BorderBrush = (Brush)Resources["DockBorder"];
        label.Foreground = (Brush)Resources["DockForeground"];
        if (notice is null or { ClosedByDesktop: true })
            notice = new DockDesktopNote();
        return notice.Present(content, ScreenBounds(target), display.WorkArea, effective.Layout.Edge,
            DockWindows.ReadDpi(nativeWindow));
    }

    private void HideNotice()
    {
        if (notice is { ClosedByDesktop: false, IsVisible: true })
            notice.Hide();
    }

    private void RequestIcons(uint dpi)
    {
        double scale = (MotionEnabled ? MotionMagnification : 1) * dpi / 96;
        if (!iconSizesDirty && scale == iconRequestScale)
            return;
        iconSizesDirty = false;
        iconRequestScale = scale;
        foreach (DockTile tile in tiles.Values)
        {
            int pixels = Math.Clamp((int)Math.Ceiling(tile.Item.ResolveIconSize(effective.Layout) * scale), 16, 512);
            // Reuse a nearby higher resolution while size and magnification sliders move.
            int step = pixels <= 96 ? 8 : 32;
            pixels = (pixels + step - 1) / step * step;
            if (pixels == tile.RequestedIconPixels)
                continue;
            tile.RequestedIconPixels = pixels;
            tile.IconGeneration = ++iconGeneration;
            iconRequests ??= CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            _ = LoadIcon(tile, pixels, tile.IconGeneration, iconRequests.Token);
        }
    }

    private async Task LoadIcon(DockTile tile, int pixels, long generation, CancellationToken cancellationToken)
    {
        try
        {
            ShellSourceIdentity identity = Identity(tile.Item);
            var request = new ShellIconRequest(identity, pixels, generation, tile.Item.Icon);
            ShellIconResult result = await context.Icons.GetIconAsync(request, cancellationToken).ConfigureAwait(false);
            if (result.Status is ShellIconStatus.Failed or ShellIconStatus.Unavailable)
            {
                await Task.Delay(250, cancellationToken).ConfigureAwait(false);
                if (generation != tile.IconGeneration)
                    return;
                result = await context.Icons.GetIconAsync(request, cancellationToken).ConfigureAwait(false);
            }
            if (result.Generation != generation || result.StableId != identity.StableId ||
                result is not { Status: ShellIconStatus.Loaded, Image: { } image })
                return;

            await Dispatcher.InvokeAsync(() =>
            {
                if (cancellationToken.IsCancellationRequested || generation != tile.IconGeneration ||
                    tile.Image.Parent is not Grid icon || icon.Children[0] is not TextBlock glyph)
                    return;

                tile.Image.Source = image;
                tile.Image.Visibility = Visibility.Visible;
                glyph.Visibility = Visibility.Hidden;
            }, DispatcherPriority.Background, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { System.Diagnostics.Debug.WriteLine(exception); }
    }

    private static ShellSourceIdentity Identity(DockItem item) => new(item.Id.ToString("D"),
        item.Source.Kind == DockSourceKind.FileSystem ? item.Source.Path : null, item.Source.KnownLocation);

    private sealed class DockTile(DockItem item, Button button, Image image)
    {
        internal DockItem Item { get; set; } = item;
        internal Button Button { get; } = button;
        internal Image Image { get; } = image;
        internal int RequestedIconPixels { get; set; }
        internal long IconGeneration { get; set; }
    }

    private sealed class DockTileButton : Button
    {
        internal bool IsMouseClick { get; private set; }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            IsMouseClick = true;
            try
            {
                base.OnMouseLeftButtonUp(e);
            }
            finally
            {
                IsMouseClick = false;
            }
        }
    }
}
