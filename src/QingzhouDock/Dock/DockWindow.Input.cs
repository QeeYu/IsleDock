using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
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
        hover.Stop();
        hoverTile = null;
        loadedIconPixels = 0;
        iconRequests?.Cancel();
        HideNotice();
        Slots.Children.Clear();
        tiles.Clear();

        foreach (DockItem item in effective.Items)
        {
            var tile = CreateTile(item.DisplayName, Glyph(item.Kind));
            tiles.Add(item.Id, new DockTile(item, tile.Button, tile.Image));
            DockTile current = tiles[item.Id];
            if (folderRequest?.Item.Id == item.Id)
                tile.Button.Tag = folderRequest.Activity;
            tile.Button.MouseEnter += (_, _) => OnTileEnter(current);
            tile.Button.MouseLeave += (_, _) => OnTileLeave(current);
            tile.Button.Click += async (_, _) => await OnTileClick(current, TileClickMode(current.Item));
            EnableTileDrag(current);
            tile.Button.PreviewMouseDown += async (_, e) => await OnTileMiddleClick(current, e);
            Slots.Children.Add(tile.Button);
        }

        if (tiles.Count == 0)
        {
            var button = CreateTile(App.String("TraySettings"), "\uE713").Button;
            button.MouseEnter += (_, _) => SetScale(button, true);
            button.MouseLeave += (_, _) => SetScale(button, false);
            button.Click += (_, _) => context.ShowSettings();
            Slots.Children.Add(button);
        }
    }

    private (Button Button, Image Image) CreateTile(string label, string glyph)
    {
        var transform = new ScaleTransform(1, 1);
        var icon = new Grid
        {
            IsHitTestVisible = false,
            RenderTransform = transform,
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
        var image = new Image { Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed };
        icon.Children.Add(placeholder);
        icon.Children.Add(image);

        var button = new Button
        {
            Content = icon,
            Style = (Style)FindResource("DockTile"),
            FocusVisualStyle = null
        };
        button.PreviewMouseLeftButtonDown += (_, _) => SetScale(button, button.IsMouseOver, pressed: true);
        button.PreviewMouseLeftButtonUp += (_, _) => SetScale(button, button.IsMouseOver);
        button.LostMouseCapture += (_, _) => SetScale(button, button.IsMouseOver);
        button.MouseEnter += (_, _) =>
        {
            labelText = label;
            labelTarget = button;
            Restart(labelTimer, 500);
        };
        button.MouseLeave += (_, _) =>
        {
            if (ReferenceEquals(labelTarget, button))
            {
                labelTarget = null;
                labelTimer.Stop();
                if (noticeIsLabel)
                    HideNotice();
            }
        };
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
        SetScale(tile.Button, true);
        if (!CanPreview(tile.Item) || MenuOpen || EditingDock || folderRequest?.Activity == DockFolderActivity.Held ||
            folderRequest?.Item.Id == tile.Item.Id)
            return;

        hoverTile = tile;
        Restart(hover, effective.Behavior.FolderHoverDelayMs);
    }

    private void OnTileLeave(DockTile tile)
    {
        SetScale(tile.Button, false);
        if (ReferenceEquals(hoverTile, tile))
        {
            hover.Stop();
            hoverTile = null;
        }
    }

    private void SetScale(Button button, bool magnify, bool pressed = false)
    {
        if (button.Content is not FrameworkElement { RenderTransform: ScaleTransform transform })
            return;

        double target = magnify ? Math.Clamp(effective.Layout.Magnification, 1, 3) : 1;
        if (pressed)
            target *= 0.92;
        Panel.SetZIndex(button, magnify ? 1 : 0);
        if (effective.Behavior.ReduceMotion || !SystemParameters.ClientAreaAnimation)
        {
            transform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            transform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            transform.ScaleX = transform.ScaleY = target;
            return;
        }

        var animation = new DoubleAnimation(transform.ScaleX, target,
            TimeSpan.FromMilliseconds(pressed ? 85 : magnify ? 155 : 190))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop
        };
        transform.ScaleX = transform.ScaleY = target;
        transform.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
    }

    private bool CanPreview(DockItem item) => effective.Behavior.HoverFolderPreview && OpensPanel(item);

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
        if (tile is null || !tile.Button.IsMouseOver || !CanPreview(tile.Item) || MenuOpen || EditingDock ||
            folderRequest?.Activity == DockFolderActivity.Held)
            return;

        ShowFolder(tile.Item, DockFolderActivity.Preview);
    }

    private async Task OnTileMiddleClick(DockTile tile, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || effective.Behavior.NewWindowGesture != DockNewWindowGesture.MiddleClick ||
            !SupportsWindowActions(tile.Item))
            return;

        e.Handled = true;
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

    private async Task OnTileClick(DockTile tile, ShellLaunchMode mode = ShellLaunchMode.Open)
    {
        if (disposed || MenuOpen)
            return;

        HideNotice();
        hover.Stop();
        hoverTile = null;
        if (OpensPanel(tile.Item))
        {
            if (folderRequest is { Activity: DockFolderActivity.Held } active && active.Item.Id == tile.Item.Id)
            {
                CloseFolder();
                ScheduleLeave();
                return;
            }

            ShowFolder(tile.Item, DockFolderActivity.Held);
            return;
        }

        CloseFolder();
        await Launch(tile, mode);
    }

    private void ShowFolder(DockItem item, DockFolderActivity activity)
    {
        if (source is null || !TryGetAnchor(item.Id, out DockAnchor? anchor) || anchor is null)
            return;

        leave.Stop();
        DockFolderRequest request;
        if (folderRequest is { } current && current.Item.Id == item.Id)
        {
            if (current.Activity == activity)
                return;
            request = current with { Activity = activity, Anchor = anchor };
        }
        else
        {
            CloseFolder();
            request = new DockFolderRequest(item, anchor, activity, ++nextFolderGeneration, source.Handle);
        }

        bool selecting = activity == DockFolderActivity.Held;
        folderRequest = request;
        context.FolderPanel.Open(request);
        if (folderRequest is { } opened && context.FolderPanel.State.IsOpen)
            tiles[item.Id].Button.Tag = opened.Activity;
        if (selecting && !context.FolderPanel.State.IsOpen)
            ShowNotice(item.DisplayName, "无法打开文件夹面板。", tiles[item.Id].Button);
    }

    private void CloseFolder()
    {
        if (folderRequest is not { } request || MenuOpen)
            return;

        folderRequest = null;
        if (tiles.TryGetValue(request.Item.Id, out var previous))
            previous.Button.Tag = null;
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

        if (!state.IsOpen)
        {
            folderRequest = null;
            if (tiles.TryGetValue(request.Item.Id, out var previous))
                previous.Button.Tag = null;
            ScheduleLeave();
            QueueDisplayUpdate();
            return;
        }

        if (state.Activity == DockFolderActivity.Held && request.Activity == DockFolderActivity.Preview)
        {
            folderRequest = request with { Activity = DockFolderActivity.Held };
            if (tiles.TryGetValue(request.Item.Id, out var promoted))
                promoted.Button.Tag = DockFolderActivity.Held;
        }

        if (state.IsMenuOpen)
        {
            hover.Stop();
            hoverTile = null;
            leave.Stop();
            return;
        }

        ScheduleLeave();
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
        EdgeSensor.Visibility = value ? Visibility.Collapsed : Visibility.Visible;
        if (!value)
            HideNotice();
        QueueDisplayUpdate();
    }

    private void ScrollDock(object sender, MouseWheelEventArgs e)
    {
        if (MenuOpen)
        {
            e.Handled = true;
            return;
        }

        double change = -e.Delta / 120.0 * (slotSize + spacing);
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

    private async Task Launch(DockTile tile, ShellLaunchMode mode)
    {
        if (source is null)
            return;

        long generation = ++nextLaunchGeneration;
        long folderGenerationAtDispatch = nextFolderGeneration;
        CancellationToken cancellationToken = lifetime.Token;
        try
        {
            LaunchResult result = await context.Launcher.LaunchAsync(
                new LaunchRequest(Identity(tile.Item), tile.Item.Launch, generation, source.Handle, mode), cancellationToken);
            if (disposed || result.Generation != nextLaunchGeneration ||
                !tiles.TryGetValue(tile.Item.Id, out DockTile? current) || !ReferenceEquals(current, tile))
                return;

            string? message = result.Status switch
            {
                ShellLaunchStatus.Dispatched or ShellLaunchStatus.Canceled => null,
                ShellLaunchStatus.Missing => "找不到启动目标。",
                ShellLaunchStatus.AccessDenied => "没有打开权限。",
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
        if (!PresentNotice($"{title} · {message}", target, isLabel: false))
            context.Notify($"{title} · {message}");
        else
            Restart(noticeTimer, 3500);
    }

    private void ShowHoverLabel()
    {
        if (!MenuOpen && !EditingDock && notice is not { IsVisible: true } && labelTarget is { IsMouseOver: true } target &&
            labelText is { } text)
            PresentNotice(text, target, isLabel: true);
    }

    private bool PresentNotice(string text, Button target, bool isLabel)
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
        noticeIsLabel = isLabel;
        return notice.Present(content, ScreenBounds(target), display.WorkArea, effective.Layout.Edge,
            DockWindows.ReadDpi(nativeWindow));
    }

    private void HideNotice()
    {
        if (notice is { ClosedByDesktop: false, IsVisible: true })
            notice.Hide();
        noticeIsLabel = false;
    }

    private void RequestIcons(uint dpi)
    {
        int pixels = Math.Clamp((int)Math.Ceiling(iconSize * dpi / 96), 16, 512);
        if (pixels == loadedIconPixels)
            return;

        loadedIconPixels = pixels;
        iconRequests?.Cancel();
        iconRequests?.Dispose();
        iconRequests = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        long generation = ++iconGeneration;
        foreach (DockTile tile in tiles.Values)
            _ = LoadIcon(tile, pixels, generation, iconRequests.Token);
    }

    private async Task LoadIcon(DockTile tile, int pixels, long generation, CancellationToken cancellationToken)
    {
        try
        {
            ShellSourceIdentity identity = Identity(tile.Item);
            ShellIconResult result = await context.Icons.GetIconAsync(
                new ShellIconRequest(identity, pixels, generation, tile.Item.Icon), cancellationToken);
            if (cancellationToken.IsCancellationRequested || result.Generation != iconGeneration ||
                result.StableId != identity.StableId || result is not { Status: ShellIconStatus.Loaded, Image: not null } ||
                tile.Image.Parent is not Grid icon || icon.Children[0] is not TextBlock glyph)
                return;

            glyph.Visibility = Visibility.Collapsed;
            tile.Image.Source = result.Image;
            tile.Image.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception exception) { System.Diagnostics.Debug.WriteLine(exception); }
    }

    private static ShellSourceIdentity Identity(DockItem item) => new(item.Id.ToString("D"),
        item.Source.Kind == DockSourceKind.FileSystem ? item.Source.Path : null, item.Source.KnownLocation);

    private sealed record DockTile(DockItem Item, Button Button, Image Image);
}
