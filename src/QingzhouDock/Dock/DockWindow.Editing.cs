using System.Collections.Immutable;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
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
    private ContextMenu? dockMenu;
    private WindowsMouseDownWatch? dockMenuMouseWatch;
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
        StopDockHover();
        CloseFolder();
        e.Handled = true;
        var menu = new ContextMenu
        {
            PlacementTarget = Bar,
            Placement = PlacementMode.MousePoint,
            StaysOpen = false,
            FontFamily = FontFamily,
            FontSize = FontSize
        };
        CloseDockMenu();
        dockMenu = menu;
        menu.Opened += (_, _) =>
        {
            if (ReferenceEquals(dockMenu, menu) && menu.IsOpen)
                dockMenuMouseWatch = new WindowsMouseDownWatch(point =>
                    Dispatcher.BeginInvoke(DispatcherPriority.Input, () => DismissDockMenuAtPoint(menu, point)));
        };
        menu.Closed += (_, _) =>
        {
            if (!ReferenceEquals(dockMenu, menu))
                return;
            CloseDockMenu();
            RefreshAfterDockMenu();
        };

        var commands = context.Commands;
        var identity = tile is null ? null : Identity(tile.Item);
        if (tile is not null && identity is not null)
        {
            DockItem item = tile.Item;
            menu.Items.Add(DockCommand("打开", async (_, _) => await OnTileClick(tile, explicitClick: true)));
            menu.Items.Add(DockCommand("打开文件所在位置", async (_, _) =>
            {
                if (commands is not null)
                    await Launch(tile, ShellLaunchMode.Open, commands.LocateAsync);
            }, commands?.CanLocate(identity) == true));
            menu.Items.Add(DockCommand("以管理员身份打开", async (_, _) =>
            {
                if (commands is not null)
                    await Launch(tile, ShellLaunchMode.Open, commands.RunAsAsync);
            }, commands?.CanRunAs(identity, item.Kind) == true));
            if (SupportsWindowActions(item))
                menu.Items.Add(DockCommand("打开新窗口", async (_, _) => await OnTileClick(tile, ShellLaunchMode.NewWindow)));
            if (OpensPanel(item))
                menu.Items.Add(DockCommand("在资源管理器中打开文件夹", async (_, _) => await Launch(tile, ShellLaunchMode.Open)));
            menu.Items.Add(new Separator());

            menu.Items.Add(DockCommand("图标与大小…", (_, _) =>
            {
                if (context.EditItem is { } editItem)
                    editItem(item.Id);
                else
                    context.ShowSettings();
            }));
            if (item.Icon is not null)
                menu.Items.Add(DockCommand("恢复默认图标", async (_, _) => await UpdateDockItem(item.Id, old => old with { Icon = null })));
            if (item.Kind == DockItemKind.Folder)
                menu.Items.Add(FolderModeMenu(item));
            menu.Items.Add(DockCommand("从 Dock 移除", async (_, _) => await SaveDockChange(configuration =>
                configuration with { Items = configuration.Items.RemoveAll(candidate => candidate.Id == item.Id) })));
            menu.Items.Add(new Separator());
        }

        menu.Items.Add(DockCommand(effective.Layout.PositionLocked ? "解锁 Dock 位置" : "锁定 Dock 位置",
            async (_, _) => await SaveDockChange(configuration => configuration with
            {
                Layout = configuration.Layout with { PositionLocked = !configuration.Layout.PositionLocked }
            })));
        menu.Items.Add(DockCommand(App.String("TraySettings"), (_, _) => context.ShowSettings()));
        if (identity is not null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(DockCommand("显示更多选项", async (_, _) =>
            {
                if (commands is not null)
                    await ShowMoreDockOptions(commands, identity, position);
            }, commands?.CanShowMoreOptions(identity) == true));
        }
        menu.IsOpen = true;
    }

    private void DismissDockMenuAtPoint(ContextMenu menu, ScreenPixelPoint point)
    {
        if (!ReferenceEquals(dockMenu, menu) || !menu.IsOpen || ContainsMenuWindow(menu, WindowsMouseDownWatch.WindowAt(point)))
            return;

        CloseDockMenu();
        RefreshAfterDockMenu();
    }

    private static bool ContainsMenuWindow(ItemsControl control, nint window)
    {
        if (HwndSource.FromVisual(control) is HwndSource source && source.Handle == window)
            return true;

        foreach (MenuItem item in control.Items.OfType<MenuItem>())
        {
            if (HwndSource.FromVisual(item) is HwndSource itemSource && itemSource.Handle == window ||
                item.IsSubmenuOpen && ContainsMenuWindow(item, window))
                return true;
        }
        return false;
    }

    private void CloseDockMenu()
    {
        var menu = dockMenu;
        dockMenu = null;
        dockMenuMouseWatch?.Dispose();
        dockMenuMouseWatch = null;
        if (menu is { IsOpen: true })
            menu.IsOpen = false;
    }

    private async Task ShowMoreDockOptions(IDockShellCommands commands, ShellSourceIdentity identity, ScreenPixelPoint position)
    {
        if (disposed || nativeWindow == 0)
            return;

        nativeDockMenuOpen = true;
        CloseDockMenu();
        CancellationToken cancellationToken = lifetime.Token;
        long generation = ++nextLaunchGeneration;
        try
        {
            // Let the WPF popup release its input menu mode before activating the native menu owner.
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (disposed || nativeWindow == 0)
                return;
            var result = await commands.ShowMoreOptionsAsync(new ShellMenuRequest(nativeWindow, identity, position, generation),
                cancellationToken);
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

    private static MenuItem DockCommand(string title, RoutedEventHandler? click = null, bool enabled = true)
    {
        var item = new MenuItem { Header = title, IsEnabled = enabled };
        if (click is not null)
            item.Click += click;
        return item;
    }

    private MenuItem FolderModeMenu(DockItem item)
    {
        var menu = DockCommand("文件夹打开方式");
        (string Title, FolderOpenMode Mode)[] options =
        [
            ("自动", FolderOpenMode.Automatic),
            ("网格", FolderOpenMode.Grid),
            ("列表", FolderOpenMode.List),
            ("资源管理器", FolderOpenMode.Explorer)
        ];
        foreach (var (title, mode) in options)
        {
            var option = DockCommand(title, async (_, _) =>
                await UpdateDockItem(item.Id, old => old with { FolderOpenMode = mode }));
            option.IsCheckable = true;
            option.IsChecked = item.FolderOpenMode == mode;
            menu.Items.Add(option);
        }
        return menu;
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

    private void StopDockHover()
    {
        ClearPointerMotion(animate: false);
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
