using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using QingzhouDock.Infrastructure;
using QingzhouDock.Services;
using QingzhouDock.Shell;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow
{
    private const double GripSize = 18;
    private DockMenuWindow? dockMenu;
    private bool nativeDockMenuOpen;
    private PositionDrag? positionDrag;
    private (double AnchorFraction, double EdgeOffset)? positionDraft;
    private WindowsShellFileActions? dropFileActions;

    private bool EditingDock => positionDrag is not null || draggedItemId is not null ||
        DropMarker.Visibility == Visibility.Visible;

    private void RegisterDockEditing()
    {
        Bar.PreviewMouseLeftButtonDown += BeginPositionDrag;
        Bar.PreviewMouseLeftButtonUp += EndPositionDrag;
        Bar.PreviewMouseMove += MovePositionDrag;
        Bar.LostMouseCapture += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, Bar))
                CancelPositionDrag();
        };
        Bar.PreviewMouseRightButtonUp += OpenDockMenu;
        Bar.PreviewDragOver += DragOverDock;
        Bar.PreviewDragLeave += (_, _) => ClearDropMarker();
        Bar.PreviewDrop += DropOnDock;
    }

    private void CloseDockEditing()
    {
        CancelPositionDrag();
        CloseDockMenu();
        dropFileActions?.Dispose();
    }

    private void BeginPositionDrag(object sender, MouseButtonEventArgs e)
    {
        if (effective.Layout.PositionLocked || positionDraft is not null || MenuOpen ||
            ButtonFrom(e.OriginalSource) is not null || lastPlacement is not { } bounds ||
            DockDisplay.Find(effective.Layout.MonitorId) is not { } display || !Bar.CaptureMouse())
            return;

        StopDockHover();
        CloseFolder();
        ScreenPixelRect area = effective.Layout.RespectWorkArea ? display.WorkArea : display.Bounds;
        positionDrag = new PositionDrag(PointerOnScreen(e), bounds, area, DockWindows.ReadDpi(nativeWindow));
        e.Handled = true;
    }

    private void MovePositionDrag(object sender, MouseEventArgs e)
    {
        if (positionDrag is not { } drag)
            return;

        ScreenPixelPoint pointer = PointerOnScreen(e);
        var delta = new ScreenPixelPoint(pointer.X - drag.Pointer.X, pointer.Y - drag.Pointer.Y);
        if (positionDraft is null &&
            Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance * drag.Dpi / 96 &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance * drag.Dpi / 96)
            return;

        positionDraft = DockGeometry.DragPosition(drag.Area, effective.Layout.Edge, drag.Dpi,
            drag.Bounds, delta, effective.Layout.AnchorFraction);
        RefreshDisplay();
        e.Handled = true;
    }

    private async void EndPositionDrag(object sender, MouseButtonEventArgs e)
    {
        if (positionDrag is null)
            return;

        MovePositionDrag(sender, e);
        positionDrag = null;
        Bar.ReleaseMouseCapture();
        e.Handled = true;
        if (positionDraft is { } position)
        {
            await SaveDockChange(configuration => configuration with
            {
                Layout = configuration.Layout with { AnchorFraction = position.AnchorFraction, EdgeOffset = position.EdgeOffset }
            });
            positionDraft = null;
            QueueDisplayUpdate();
        }
        ScheduleLeave();
    }

    private void CancelPositionDrag()
    {
        if (positionDrag is null)
            return;

        positionDrag = null;
        positionDraft = null;
        if (Bar.IsMouseCaptured)
            Bar.ReleaseMouseCapture();
        QueueDisplayUpdate();
        ScheduleLeave();
    }

    private ScreenPixelPoint PointerOnScreen(MouseEventArgs e)
    {
        var pointer = Bar.PointToScreen(e.GetPosition(Bar));
        return new((int)Math.Round(pointer.X), (int)Math.Round(pointer.Y));
    }

    private void OpenDockMenu(object sender, MouseButtonEventArgs e)
    {
        if (MenuOpen || EditingDock)
            return;

        DockTile? tile = ButtonFrom(e.OriginalSource) is { } button
            ? tiles.Values.FirstOrDefault(tile => ReferenceEquals(tile.Button, button))
            : null;
        ScreenPixelPoint position = PointerOnScreen(e);
        e.Handled = true;
        // Leave the desktop child's mouse-up dispatch before opening a separate input window.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () => OpenDockMenu(tile, position));
    }

    private void OpenDockMenu(DockTile? tile, ScreenPixelPoint position)
    {
        if (disposed || !IsVisible || MenuOpen || EditingDock || DockDisplay.Find(effective.Layout.MonitorId) is not { } display)
            return;
        StopDockHover(animate: true);
        CloseFolder();
        var items = new List<DockMenuItem?>();
        var commands = context.Commands;
        var identity = tile is null ? null : Identity(tile.Item);
        IShellMenuPreparation? preparedMoreOptions = null;
        if (tile is not null && identity is not null)
        {
            DockItem item = tile.Item;
            items.Add(new("打开", async () => await OnTileClick(tile, explicitClick: true)));
            items.Add(new("打开文件所在位置", async () =>
            {
                if (commands is not null)
                    await Launch(tile, ShellLaunchMode.Open, commands.LocateAsync);
            }, commands?.CanLocate(identity) == true));
            items.Add(new("以管理员身份打开", async () =>
            {
                if (commands is not null)
                    await Launch(tile, ShellLaunchMode.Open, commands.RunAsAsync);
            }, commands?.CanRunAs(identity, item.Kind) == true));
            if (SupportsWindowActions(item))
                items.Add(new("打开新窗口", async () => await OnTileClick(tile, ShellLaunchMode.NewWindow)));
            if (OpensPanel(item))
                items.Add(new("在资源管理器中打开文件夹", async () => await Launch(tile, ShellLaunchMode.Open)));
            items.Add(null);

            items.Add(new("图标与大小…", () =>
            {
                if (context.EditItem is { } editItem)
                    editItem(item.Id);
                else
                    context.ShowSettings();
            }));
            if (item.Icon is not null)
                items.Add(new("恢复默认图标", async () => await UpdateDockItem(item.Id, old => old with { Icon = null })));
            if (item.Kind == DockItemKind.Folder)
                items.Add(FolderModeMenu(item));
            items.Add(new("从 Dock 移除", async () => await SaveDockChange(configuration =>
                configuration with { Items = configuration.Items.RemoveAll(candidate => candidate.Id == item.Id) })));
            items.Add(null);
        }

        items.Add(new(effective.Layout.PositionLocked ? "解锁 Dock 位置" : "锁定 Dock 位置",
            async () => await SaveDockChange(configuration => configuration with
            {
                Layout = configuration.Layout with { PositionLocked = !configuration.Layout.PositionLocked }
            })));
        items.Add(new(App.String("TraySettings"), context.ShowSettings));
        if (identity is not null)
        {
            items.Add(null);
            bool canShowMore = commands?.CanShowMoreOptions(identity) == true;
            items.Add(new("显示更多选项", async () =>
            {
                var preparation = preparedMoreOptions;
                preparedMoreOptions = null;
                await ShowMoreDockOptions(commands!, identity, position, preparation);
            }, canShowMore, Prepare: canShowMore ? () => preparedMoreOptions ??= commands!.PrepareMoreOptions(identity) : null,
                CloseBeforeClick: false));
        }
        bool dark = effective.Layout.Theme == DockTheme.Dark ||
            effective.Layout.Theme == DockTheme.System && SystemPrefersDark();
        var menu = new DockMenuWindow(items, FontFamily, FontSize, dark, effective.Behavior.ReduceMotion);
        dockMenu = menu;
        menu.Closed += (_, _) =>
        {
            preparedMoreOptions?.Dispose();
            preparedMoreOptions = null;
            if (!ReferenceEquals(dockMenu, menu))
                return;
            dockMenu = null;
            RefreshAfterDockMenu();
        };
        menu.ShowAt(position, display.WorkArea, DockWindows.ReadDpi(nativeWindow));
    }

    private void CloseDockMenu()
    {
        var menu = dockMenu;
        dockMenu = null;
        menu?.Close();
    }

    private async Task ShowMoreDockOptions(IDockShellCommands commands, ShellSourceIdentity identity, ScreenPixelPoint position,
        IShellMenuPreparation? preparation)
    {
        using var prepared = preparation;
        if (disposed || nativeWindow == 0)
            return;

        nativeDockMenuOpen = true;
        CloseDockMenu();
        CancellationToken cancellationToken = lifetime.Token;
        long generation = ++nextLaunchGeneration;
        try
        {
            // Finish the WPF menu action before activating the native menu owner.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (disposed || nativeWindow == 0)
                return;
            var request = new ShellMenuRequest(nativeWindow, identity, position, generation);
            var result = await (prepared?.ShowAsync(request, cancellationToken) ?? commands.ShowMoreOptionsAsync(request, cancellationToken));
            if (!disposed && result.Generation == generation && result.Status is ShellMenuStatus.Unavailable or ShellMenuStatus.Failed)
                context.Notify("无法显示 Windows 右键菜单。");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine(error);
            if (!disposed)
                context.Notify("无法显示 Windows 右键菜单。");
        }
        finally
        {
            nativeDockMenuOpen = false;
            RefreshAfterDockMenu();
        }
    }

    private void RefreshAfterDockMenu()
    {
        ScheduleLeave();
        QueueDisplayUpdate();
    }

    private DockMenuItem FolderModeMenu(DockItem item)
    {
        (string Title, FolderOpenMode Mode)[] options =
        [
            ("自动", FolderOpenMode.Automatic),
            ("网格", FolderOpenMode.Grid),
            ("列表", FolderOpenMode.List),
            ("资源管理器", FolderOpenMode.Explorer)
        ];
        return new("文件夹打开方式", Children: options.Select(option => new DockMenuItem(option.Title, async () =>
            await UpdateDockItem(item.Id, old => old with { FolderOpenMode = option.Mode }),
            Checked: item.FolderOpenMode == option.Mode)).ToArray());
    }

    private Task UpdateDockItem(Guid id, Func<DockItem, DockItem> change) => SaveDockChange(configuration =>
        configuration with { Items = configuration.Items.Select(item => item.Id == id ? change(item) : item).ToImmutableArray() });

    private async Task SaveDockChange(Func<DockConfiguration, DockConfiguration> change)
    {
        if (disposed)
            return;

        var edit = context.Configuration.BeginEdit();
        var next = change(edit.Configuration);
        if (next == edit.Configuration)
            return;

        var status = await context.Configuration.CommitAsync(edit, next, lifetime.Token);
        if (disposed || status is SettingsChangeStatus.Applied or SettingsChangeStatus.Canceled)
            return;

        context.Notify(status is SettingsChangeStatus.Stale or SettingsChangeStatus.Busy
            ? "请先保存或取消设置窗口中的更改，再编辑 Dock。"
            : "无法保存 Dock 更改，请检查配置目录的读写权限。");
    }

    private void StopDockHover(bool animate = false)
    {
        ClearPointerMotion(animate);
        hover.Stop();
        hoverTile = null;
        leave.Stop();
        HideNotice();
    }

    private static Button? ButtonFrom(object originalSource)
    {
        for (DependencyObject? current = originalSource as DependencyObject; current is Visual;
            current = VisualTreeHelper.GetParent(current))
        {
            if (current is Button button)
                return button;
        }
        return null;
    }

    private sealed record PositionDrag(ScreenPixelPoint Pointer, ScreenPixelRect Bounds, ScreenPixelRect Area, uint Dpi);
}
