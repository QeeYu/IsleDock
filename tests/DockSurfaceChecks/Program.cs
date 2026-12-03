using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QingzhouDock;
using QingzhouDock.Configuration;
using QingzhouDock.Dock;
using QingzhouDock.Services;
using QingzhouDock.Shell;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            CheckGeometry();
            CheckPointerMotion();
            if (args is ["--geometry"])
                return 0;
            CheckDockEdits();
            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
                Resources = new ResourceDictionary
                {
                    Source = new Uri("/IsleDock;component/Resources/Strings.zh-CN.xaml", UriKind.Relative)
                }
            };
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            using var services = new AppModules();
            if (args is ["--folder-drop"])
                return CheckFolderDrop(app, services);
            if (args is ["--integration", var fixtureRoot, var evidence])
                return VerifyIntegration(app, services, fixtureRoot, evidence);
            if (args is ["--desktop-pixels"] or ["--desktop-pixels", "--wait-on-desktop"] or
                ["--desktop-shell-pixels"] or ["--show-desktop"])
                return CheckDesktopPixels(app, services, args[0], args.Length == 2);
            if (args is ["--desktop-occlusion"])
                return CheckDesktopOcclusion(app, services);

            bool motionOnly = args is ["--motion"];
            bool preview = !args.Contains("--check") && !motionOnly;
            using var panel = new DemoPanel();
            var calls = new DemoLauncher(preview ? () => Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Normal) : null);
            DockItem tool = Item("Tool", DockItemKind.Folder);
            DockItem temp = Item("Temp", DockItemKind.Folder);
            DockItem appItem = Item(preview ? "结束独立演示" : "示例程序", DockItemKind.Shortcut);
            var configuration = new DockConfiguration
            {
                Items = [tool, temp, appItem],
                Behavior = new(SuppressInFullscreen: false)
            };
            var session = new ConfigurationSession(new ConfigurationStore(Path.GetTempPath()),
                new ConfigurationLoadResult(configuration, ConfigurationLoadStatus.Loaded));
            var context = new DockSurfaceContext(session, panel, calls, calls, () => { }, Console.WriteLine,
                Commands: calls);
            using IDockSurface dock = services.CreateDock!(context);
            nint previousForeground = GetForegroundWindow();
            dock.Show();
            Pump();
            Window window = AppDockWindow(app);
            Check(window.IsVisible, "normal factory shows the Dock");
            Check(GetForegroundWindow() == previousForeground, "Dock show preserves prior foreground");
            Check(dock.TryGetAnchor(tool.Id, out DockAnchor? start) && start is not null, "physical window anchor exists");

            if (preview)
            {
                Dispatcher.Run();
                return 0;
            }

            var (toolTile, tempTile, launchTile) = (Tile(window, "Tool"), Tile(window, "Temp"), Tile(window, "示例程序"));
            Check(toolTile.FocusVisualStyle is not null &&
                toolTile.Template.FindName("Tile", toolTile) is Border { BorderBrush: SolidColorBrush { Color.A: 0 } },
                "Dock uses a keyboard focus cue and the pointer tile border stays transparent");
            CheckPointerRendering(window, dock, tool, toolTile, tempTile, calls, session);
            if (motionOnly)
                return 0;
            Click(toolTile);
            Check(panel.Request is { Item.DisplayName: "Tool", Activity: DockFolderActivity.Held, ExplicitClick: false },
                "a routed button invocation opens held without taking mouse-click focus");
            long first = panel.Request!.Generation;
            panel.Publish(menu: true);
            Click(tempTile);
            Check(panel.Request?.Generation == first && panel.Request?.Item == tool, "menu blocks switching");
            panel.Publish(menu: false);
            int oldCloses = panel.CloseCount;
            Click(tempTile);
            Check(panel.Request?.Generation > first && panel.Request?.Item == temp && panel.CloseCount == oldCloses,
                "switching sends a new request without hiding the current folder frame");
            Click(tempTile);
            Check(panel.Request is null, "second click closes held root");

            var hoverFolder = typeof(DockWindow).GetMethod("OpenHoveredFolder", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ShowFolder(window, tool, DockFolderActivity.Held, explicitClick: true);
            var heldGeneration = panel.Request!.Generation;
            hoverFolder.Invoke(window, [temp]);
            Check(panel.Request is { Activity: DockFolderActivity.Held, ExplicitClick: true } hovered && hovered.Item == temp &&
                hovered.Generation > heldGeneration, "hover switches the held folder and preserves its click-open state");
            var hoverEdit = session.BeginEdit();
            var hoverConfig = session.Effective;
            session.Preview(hoverEdit, hoverConfig with { Behavior = hoverConfig.Behavior with { HoverSwitchHeldFolders = false } });
            hoverFolder.Invoke(window, [tool]);
            Check(panel.Request?.Item == temp, "the held hover setting can keep the clicked folder fixed");
            session.CancelPreview(hoverEdit);
            ShowFolder(window, temp, DockFolderActivity.Preview);
            Click(tempTile);
            Click(tempTile);

            // Enter through the same production path as the completed hover timer without injecting mouse input.
            PreviewFolder(window, tool);
            Check(panel.Request is { Activity: DockFolderActivity.Preview, ExplicitClick: false }, "preview never requests click focus");
            long previewGeneration = panel.Request!.Generation;
            ShowFolder(window, tool, DockFolderActivity.Held, explicitClick: true);
            Check(panel.Request is { Activity: DockFolderActivity.Held, ExplicitClick: true } &&
                panel.Request.Generation == previewGeneration, "explicit click promotes the existing preview request");
            Click(toolTile);
            PreviewFolder(window, tool);
            previewGeneration = panel.Request!.Generation;
            panel.Publish(activity: DockFolderActivity.Held);
            Pump(420);
            Check(panel.Request?.Generation == previewGeneration, "panel interaction promotion survives pointer leave");
            ShowFolder(window, tool, DockFolderActivity.Held, explicitClick: true);
            Check(panel.Request is { Generation: var retained, ExplicitClick: true } && retained == previewGeneration,
                "an already interactive preview can still become a foreground folder on explicit click");
            Click(toolTile);
            Check(panel.Request is null, "promoted preview behaves like held root");

            Click(launchTile);
            Click(launchTile);
            Check(calls.Launches.Count == 2 && calls.Launches.All(call => call.Source.FileSystemPath == appItem.Source.Path),
                "each click dispatches the original source once");
            CheckDockMenu(window, toolTile, launchTile);

            SettingsEdit edit = session.BeginEdit();
            session.Preview(edit, configuration with { Layout = configuration.Layout with { IconSize = 56, Edge = DockEdge.Left, Theme = DockTheme.Dark } });
            Pump();
            Check(dock.TryGetAnchor(tool.Id, out DockAnchor? placed) && placed is { Edge: DockEdge.Left } &&
                Width(placed.Bounds) > Width(start!.Bounds), "settings preview updates scale and physical edge");
            session.CancelPreview(edit);
            Pump();
            Check(dock.TryGetAnchor(tool.Id, out DockAnchor? restored) && restored?.Bounds == start!.Bounds,
                "cancel preview restores anchor geometry");

            edit = session.BeginEdit();
            var originalToolTile = Tile(window, "Tool");
            session.Preview(edit, configuration with { Items = [tool with { IconSize = 64 }, temp with { IconSize = 24 }, appItem] });
            Pump();
            var large = Tile(window, "Tool");
            var small = Tile(window, "Temp");
            var unchanged = Tile(window, "示例程序");
            var plateBottom = ((FrameworkElement)large.Content).PointToScreen(new Point(0, 64)).Y;
            Check(ReferenceEquals(large, originalToolTile) && ((FrameworkElement)large.Content).ActualWidth == 64 &&
                ((FrameworkElement)small.Content).ActualWidth == 24 && ((FrameworkElement)unchanged.Content).ActualWidth == configuration.Layout.IconSize &&
                Math.Abs(plateBottom - ((FrameworkElement)small.Content).PointToScreen(new Point(0, 24)).Y) <= 1,
                "individual icon sizes keep the other tiles and remain aligned to the Dock edge");
            session.CancelPreview(edit);
            Pump();

            var centered = RectOf(Handle(window));
            edit = session.BeginEdit();
            var unlocked = configuration.Layout with { AnchorFraction = 0.2, EdgeOffset = 80, PositionLocked = false };
            session.Preview(edit, configuration with { Layout = unlocked });
            Pump();
            var moved = RectOf(Handle(window));
            Check(window.FindName("DragGrip") is FrameworkElement { IsVisible: true } && moved.Left < centered.Left &&
                moved.Bottom < centered.Bottom, "unlocked grip and custom position apply to the desktop HWND");
            session.CancelPreview(edit);
            Pump();
            Check(window.FindName("DragGrip") is FrameworkElement { IsVisible: false } && RectOf(Handle(window)) == centered,
                "locking and centered placement restore the original bounds");

            edit = session.BeginEdit();
            session.Preview(edit, configuration with { Layout = configuration.Layout with { EdgeOffset = 0, BackgroundOpacity = 0 } });
            Pump();
            var plate = (Border)window.FindName("Backplate");
            var bottom = plate.PointToScreen(new Point(0, plate.ActualHeight));
            var workArea = DockDisplay.Find(configuration.Layout.MonitorId)!.WorkArea;
            Check(Math.Abs(bottom.Y - workArea.Bottom) <= 1 && plate.Background is SolidColorBrush { Color.A: 1 } &&
                plate.BorderBrush is SolidColorBrush { Color.A: 0 }, "transparent plate keeps its hit area and reaches the work-area edge");
            session.CancelPreview(edit);

            window.Close();
            Check(!window.IsVisible, "close retains hidden instance");
            dock.Show();
            Pump();
            Check(window.IsVisible, "tray-equivalent Show restores same window");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static int CheckFolderDrop(Application app, AppModules services)
    {
        var fixture = Directory.CreateTempSubdirectory("qingzhou-drop-check-");
        try
        {
            var destination = fixture.CreateSubdirectory("destination").FullName;
            var folder = Item("拖入测试文件夹", DockItemKind.Folder) with
            {
                Source = new(DockSourceKind.FileSystem, destination), FolderOpenMode = FolderOpenMode.Explorer
            };
            var configuration = new DockConfiguration { Items = [folder], Behavior = new(SuppressInFullscreen: false) };
            var session = new ConfigurationSession(new ConfigurationStore(fixture.FullName), new(configuration, ConfigurationLoadStatus.Loaded));
            using var panel = new DemoPanel();
            var calls = new DemoLauncher(null);
            var context = new DockSurfaceContext(session, panel, calls, calls, () => { }, Console.WriteLine);
            using var dock = services.CreateDock!(context);
            dock.Show();
            Pump();
            var window = AppDockWindow(app);
            var tile = Tile(window, folder.DisplayName);
            var marker = (Border)window.FindName("DropMarker");
            var badge = (Border)window.FindName("DropBadge");
            var badgeGlyph = (TextBlock)window.FindName("DropBadgeGlyph");
            var constructor = typeof(DragEventArgs).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null,
                [typeof(IDataObject), typeof(DragDropKeyStates), typeof(DragDropEffects), typeof(DependencyObject), typeof(Point)], null)!;

            DragDropEffects Raise(RoutedEvent routedEvent, IDataObject data, DragDropKeyStates keys, FrameworkElement? source = null)
            {
                source ??= tile;
                var e = (DragEventArgs)constructor.Invoke([data, keys, DragDropEffects.Copy | DragDropEffects.Move, source,
                    new Point(tile.ActualWidth / 2, tile.ActualHeight / 2)]);
                e.RoutedEvent = routedEvent;
                source.RaiseEvent(e);
                Check(e.Handled, "folder drag is handled by the Dock");
                return e.Effects;
            }

            var copied = Path.Combine(fixture.FullName, "copy.txt");
            var moved = Path.Combine(fixture.FullName, "move.txt");
            var movedFolder = fixture.CreateSubdirectory("move-folder").FullName;
            File.WriteAllText(copied, "copy contents");
            File.WriteAllText(moved, "move contents");
            File.WriteAllText(Path.Combine(movedFolder, "child.txt"), "child contents");
            var move = new DataObject(DataFormats.FileDrop, new[] { moved, movedFolder });
            var nativeCopy = WindowsShellFileActions.CreateClipboardData(copied, move: false);
            try
            {
                var copy = new DataObject(nativeCopy);
                Check(Raise(DragDrop.PreviewDragOverEvent, copy, DragDropKeyStates.ControlKey | DragDropKeyStates.LeftMouseButton) == DragDropEffects.Copy &&
                    badge.IsVisible && badgeGlyph.Text == "\uE710" && !marker.IsVisible, "Ctrl shows a copy badge with no surrounding frame");
                Raise(DragDrop.PreviewDropEvent, copy, DragDropKeyStates.ControlKey);
                var copiedTo = Path.Combine(destination, "copy.txt");
                Check(WaitFor(() => File.Exists(copiedTo)) && File.Exists(copied) && File.ReadAllText(copiedTo) == "copy contents",
                    "Windows copies a native Shell drop and preserves the original");
            }
            finally { Marshal.ReleaseComObject(nativeCopy); }
            Check(!badge.IsVisible, "the drag badge clears after dropping");

            Check(Raise(DragDrop.PreviewDragOverEvent, move, DragDropKeyStates.LeftMouseButton) == DragDropEffects.Move,
                "same-volume drop defaults to move");
            Check(Raise(DragDrop.PreviewDropEvent, move, DragDropKeyStates.None) != DragDropEffects.Move && !badge.IsVisible,
                "drop returns to the UI without asking the drag source to delete anything");
            Check(WaitFor(() => !File.Exists(moved) && !Directory.Exists(movedFolder)) &&
                File.ReadAllText(Path.Combine(destination, "move.txt")) == "move contents" &&
                File.ReadAllText(Path.Combine(destination, "move-folder", "child.txt")) == "child contents",
                "Windows moves multiple files and folders into the Dock destination");
            Check(WaitFor(() => panel.ChangedDirectories.Contains(destination) && panel.ChangedDirectories.Contains(fixture.FullName)),
                "accepted moves request an in-place refresh of both the source and destination panels");

            var slipped = new DataObject(DataFormats.FileDrop, new[] { copied });
            Check(Raise(DragDrop.PreviewDragOverEvent, slipped, DragDropKeyStates.LeftMouseButton) == DragDropEffects.Move,
                "the folder was the indicated destination before the pointer slipped off");
            Check(Raise(DragDrop.PreviewDropEvent, slipped, DragDropKeyStates.None, (FrameworkElement)window.FindName("Bar")) == DragDropEffects.None &&
                File.Exists(copied), "slipping from a folder to a gap cancels instead of pinning or moving the file");
            Check(session.Effective.Items.SequenceEqual(configuration.Items), "dropping onto a folder does not pin any dragged item");
            return 0;
        }
        finally { fixture.Delete(recursive: true); }
    }

    private static int VerifyIntegration(Application app, AppModules services, string fixtureRoot, string evidence)
    {
        DockItem Folder(string title, string directory) => new(Guid.NewGuid(), title, DockItemKind.Folder,
            new DockItemSource(DockSourceKind.FileSystem, Path.GetFullPath(Path.Combine(fixtureRoot, directory))),
            new DockLaunchTarget(DockLaunchKind.ShellItem));
        DockItem tool = Folder("示例工具箱", "Tool");
        DockItem temp = Folder("示例文档", "Temp");
        var configuration = new DockConfiguration { Items = [tool, temp] };
        var session = new ConfigurationSession(new ConfigurationStore(Path.GetTempPath()),
            new ConfigurationLoadResult(configuration, ConfigurationLoadStatus.Loaded));
        using IFolderPanel panel = services.CreateFolderPanel!(new FolderPanelContext(session, services.Directories,
            services.Launcher, services.Icons, services.Menus, Console.WriteLine));
        using IDockSurface dock = services.CreateDock!(new DockSurfaceContext(session, panel, services.Launcher,
            services.Icons, () => { }, Console.WriteLine));
        dock.Show();
        Pump();
        Window dockWindow = AppDockWindow(app);
        Directory.CreateDirectory(evidence);
        WaitFor(() => Children(dockWindow).OfType<Image>().Any(image => image.Source is not null));
        Capture(dockWindow, Path.Combine(evidence, "dock.png"));

        nint foreground = GetForegroundWindow();
        PreviewFolder(dockWindow, tool);
        Pump(150);
        Check(panel.State is { IsOpen: true, Activity: DockFolderActivity.Preview }, "integrated preview opens");
        Check(GetForegroundWindow() == foreground, "integrated preview preserves foreground");
        Window panelWindow = app.Windows.Cast<Window>().Single(window => window.Title == "泊屿 Dock 文件夹");
        Check(WaitFor(() => ContainsEntry(panelWindow, "示例工具说明")), "integrated preview displays Shell directory contents");
        Capture(panelWindow, Path.Combine(evidence, "folder-preview.png"));

        long first = panel.State.Generation;
        Click(Tile(dockWindow, tool.DisplayName));
        Pump();
        Check(panel.State is { IsOpen: true, Activity: DockFolderActivity.Held } && panel.State.Generation == first,
            "integrated click promotes the same preview generation");
        Click(Tile(dockWindow, temp.DisplayName));
        Pump();
        Check(panel.State is { IsOpen: true, Activity: DockFolderActivity.Held } && panel.State.Generation > first,
            "integrated click changes the current folder generation");
        Check(WaitFor(() => ContainsEntry(panelWindow, "示例文档")) && !ContainsEntry(panelWindow, "示例工具说明"),
            "integrated switch displays only the current Shell directory");
        Click(Tile(dockWindow, temp.DisplayName));
        Check(!panel.State.IsOpen, "integrated second click closes the folder");

        PreviewFolder(dockWindow, tool);
        Pump(150);
        TextBox search = Children(panelWindow).OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "筛选当前文件夹");
        var searchEntry = search.IsVisible && search.ActualHeight > 0
            ? (Control)search
            : Children(panelWindow).OfType<Button>().Single(button =>
                button.IsVisible && AutomationProperties.GetName(button) == "筛选当前文件夹");
        searchEntry.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
        {
            RoutedEvent = UIElement.PreviewMouseDownEvent,
            Source = searchEntry
        });
        if (searchEntry is Button searchButton)
            Click(searchButton);
        Pump(420);
        Check(panel.State is { IsOpen: true, Activity: DockFolderActivity.Held }, "integrated panel input retains promoted preview");
        Check(search.IsVisible && search.ActualHeight > 0, "integrated search control expands when requested");
        Check(WaitFor(() => ContainsEntry(panelWindow, "示例工具说明")), "promoted panel retains completed directory contents");
        Capture(panelWindow, Path.Combine(evidence, "folder-held.png"));

        var child = Children(panelWindow).OfType<Button>()
            .FirstOrDefault(button => AutomationProperties.GetName(button).StartsWith("示例子目录", StringComparison.Ordinal));
        if (child is not null)
        {
            Click(child);
            Check(WaitFor(() => app.Windows.Cast<Window>().Any(window => window.Title == "泊屿 Dock 子文件夹" && window.IsVisible)),
                "integrated file button opens the side pane");
            var side = app.Windows.Cast<Window>().Single(window => window.Title == "泊屿 Dock 子文件夹");
            Check(panelWindow.IsVisible && DesktopWindowLayer.IsAttached(Handle(panelWindow)) &&
                DesktopWindowLayer.IsAttached(Handle(side)), "both folder panes stay on the Explorer desktop");
            Capture(side, Path.Combine(evidence, "folder-side.png"));
            side.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(side),
                Environment.TickCount, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent });
            Pump();
            Check(panelWindow.IsVisible && !side.IsVisible, "Esc closes the side pane and leaves the parent");
        }
        return 0;
    }

    private static int CheckDesktopPixels(Application app, AppModules services, string mode, bool waitOnDesktop)
    {
        var item = Item("像素测试", DockItemKind.Folder);
        var configuration = new DockConfiguration
        {
            Items = [item],
            Layout = new(AnchorFraction: 0.76, EdgeOffset: 6),
            Behavior = new(SuppressInFullscreen: false)
        };
        var session = new ConfigurationSession(new ConfigurationStore(Path.GetTempPath()),
            new ConfigurationLoadResult(configuration, ConfigurationLoadStatus.Loaded));
        using var panel = new DemoPanel();
        using var dock = services.CreateDock!(new DockSurfaceContext(session, panel, services.Launcher,
            services.Icons, () => { }, Console.WriteLine));
        dock.Show();
        Pump();
        var window = AppDockWindow(app);
        var bar = (Border)window.FindName("Backplate");
        bar.Background = new SolidColorBrush(Color.FromRgb(197, 10, 243));
        var physical = bar.PointToScreen(new Point(4, bar.ActualHeight / 2));
        var point = new NativePoint((int)Math.Round(physical.X), (int)Math.Round(physical.Y));
        const uint marker = 0xF30AC5;
        if (mode is "--desktop-shell-pixels" or "--show-desktop")
        {
            var coverBeforeDesktop = NewCover("显示桌面回归测试窗口", point);
            try
            {
                ActivateTestCover(coverBeforeDesktop);
                var desktop = DesktopWindowLayer.FindDesktopHost();
                Check(WaitFor(() => IsOrdinaryWindowCovering(point, desktop, Handle(window), marker)),
                    $"Ordinary window covers the Dock before showing the desktop (point {point}, " +
                    $"foreground {Describe(GetForegroundWindow())}, hit {Describe(WindowFromPoint(point))})");
                if (mode == "--show-desktop")
                {
                    VerifyShowDesktop(dock, item, Handle(window), desktop, point, marker);
                    return 0;
                }
                InvokeShellDesktop("MinimizeAll");
                try
                {
                    Check(WaitFor(() => WindowFromPoint(point) == Handle(window)),
                        $"Explorer's Show Desktop exposes the Dock hit target (hit {Describe(WindowFromPoint(point))}, " +
                        $"Dock {Describe(Handle(window))}, cover {Describe(Handle(coverBeforeDesktop))}, foreground {Describe(GetForegroundWindow())})");
                    Check(WaitFor(() => ReadScreenPixel(point) == marker),
                        $"Explorer's Show Desktop exposes the Dock pixels (read 0x{ReadScreenPixel(point):x6})");
                    Pump(400);
                }
                finally { InvokeShellDesktop("UndoMinimizeALL"); }
                coverBeforeDesktop.WindowState = WindowState.Normal;
                ActivateTestCover(coverBeforeDesktop);
                Check(WaitFor(() => IsOrdinaryWindowCovering(point, desktop, Handle(window), marker)),
                    $"Restoring ordinary windows covers Dock pixels and input again (foreground {Describe(GetForegroundWindow())}, " +
                    $"hit {Describe(WindowFromPoint(point))}, cover {Describe(Handle(coverBeforeDesktop))}, " +
                    $"desktop {Describe(desktop)}, pixel 0x{ReadScreenPixel(point):x6})");
            }
            finally { coverBeforeDesktop.Close(); }
            return 0;
        }

        Console.WriteLine("Waiting for the test location to be uncovered. Show the Windows desktop if necessary.");
        bool hit = WaitFor(() => WindowFromPoint(point) == Handle(window), waitOnDesktop ? 90000 : 4000);
        Check(hit, $"Test Dock can be hit on the exposed desktop. Point {point}, {RectOf(Handle(window))}, " +
            $"hit {Describe(WindowFromPoint(point))}, Dock {Describe(Handle(window))}, ordered {DesktopWindowLayer.IsAtDesktopOrder(Handle(window))}");
        Check(WaitFor(() => ReadScreenPixel(point) == marker),
            $"DWM draws the Dock's known background on the physical desktop (read 0x{ReadScreenPixel(point):x6})");
        Window cover = NewCover("桌面像素覆盖测试", point);
        try
        {
            ActivateTestCover(cover);
            dock.Show();
            Check(WaitFor(() => HitTopLevel(point) == Handle(cover) && ReadScreenPixel(point) != marker),
                "Ordinary window covers both Dock pixels and its mouse hit target");
        }
        finally { cover.Close(); }
        Check(WaitFor(() => WindowFromPoint(point) == Handle(window) && ReadScreenPixel(point) == marker),
            "Dock pixels and input return when the ordinary window closes");
        return 0;
    }

    private static bool IsOrdinaryWindowCovering(NativePoint point, nint desktop, nint dock, uint marker)
    {
        var stack = TopLevelWindows();
        int hitIndex = stack.IndexOf(HitTopLevel(point));
        return hitIndex >= 0 && hitIndex < stack.IndexOf(desktop) &&
            WindowFromPoint(point) != dock && ReadScreenPixel(point) != marker;
    }

    private static uint ReadScreenPixel(NativePoint point)
    {
        var dc = GetDC(0);
        if (dc == 0)
            return uint.MaxValue;
        try { return GetPixel(dc, point.X, point.Y); }
        finally { _ = ReleaseDC(0, dc); }
    }

    private static int CheckDesktopOcclusion(Application app, AppModules services)
    {
        DockItem tool = Item("桌面测试工具", DockItemKind.Folder);
        var configuration = new DockConfiguration
        {
            Items = [tool],
            Layout = new(Edge: DockEdge.Top, AnchorFraction: 0.24, EdgeOffset: 55),
            Behavior = new(SuppressInFullscreen: false)
        };
        var session = new ConfigurationSession(new ConfigurationStore(Path.GetTempPath()),
            new ConfigurationLoadResult(configuration, ConfigurationLoadStatus.Loaded));
        using IFolderPanel panel = services.CreateFolderPanel!(new FolderPanelContext(session, services.Directories,
            services.Launcher, services.Icons, services.Menus, Console.WriteLine));
        using IDockSurface dock = services.CreateDock!(new DockSurfaceContext(session, panel, services.Launcher,
            services.Icons, () => { }, Console.WriteLine));
        var foreground = GetForegroundWindow();
        dock.Show();
        Pump();

        var window = AppDockWindow(app);
        var dockHandle = Handle(window);
        Check(window.IsVisible && DesktopWindowLayer.IsAttached(dockHandle) &&
            GetForegroundWindow() == foreground, "Dock joins the Explorer desktop layer without taking focus");
        Check(dock.TryGetAnchor(tool.Id, out var anchor) && anchor is not null, "Desktop Dock provides a screen anchor");
        var dockPoint = Center(anchor!.Bounds);
        Click(Tile(window, tool.DisplayName));
        Pump();
        var folder = app.Windows.Cast<Window>().Single(item => item.Title == "泊屿 Dock 文件夹");
        var panelHandle = Handle(folder);
        Check(panel.State.IsOpen && DesktopWindowLayer.IsAttached(panelHandle) &&
            DesktopWindowLayer.IsAttached(dockHandle), "Folder and Dock use the Explorer desktop layer");
        bool ordered = WaitFor(() => DesktopWindowLayer.IsAtDesktopOrder(dockHandle) && DesktopWindowLayer.IsAtDesktopOrder(panelHandle));
        Check(ordered && (GetWindowLongPtr(dockHandle, -20) & 0x00040008) == 0 && (GetWindowLongPtr(panelHandle, -20) & 0x00040008) == 0,
            $"Dock and panel occupy desktop order without topmost or taskbar app styles (Dock ordered {DesktopWindowLayer.IsAtDesktopOrder(dockHandle)}, " +
            $"panel ordered {DesktopWindowLayer.IsAtDesktopOrder(panelHandle)}, styles 0x{GetWindowLongPtr(dockHandle, -20):x}, 0x{GetWindowLongPtr(panelHandle, -20):x})");
        var panelPoint = Center(RectOf(panelHandle));

        var firstCover = NewCover("轻舟测试覆盖窗口一", dockPoint);
        var secondCover = NewCover("轻舟测试覆盖窗口二", panelPoint);
        try
        {
            Pump(250);
            var first = Handle(firstCover);
            var second = Handle(secondCover);
            ActivateTestCover(firstCover);
            Check(SetWindowPos(second, first, 0, 0, 0, 0, 0x0013), "Place both ordinary covers above unrelated windows");
            Pump();
            var desktop = DesktopWindowLayer.FindDesktopHost();
            var stack = TopLevelWindows();
            int desktopOrder = stack.IndexOf(desktop);
            Check(desktopOrder >= 0 && stack.IndexOf(first) is >= 0 and var firstOrder && firstOrder < desktopOrder &&
                stack.IndexOf(second) is >= 0 and var secondOrder && secondOrder < desktopOrder,
                "Two ordinary windows are above the desktop parent in the actual z-order");
            Check(HitTopLevel(dockPoint) == first && HitTopLevel(panelPoint) == second,
                $"Two ordinary windows independently cover the Dock and folder panel. Dock {dockPoint} cover 0x{first:x} " +
                $"{RectOf(first)} hit {Describe(HitTopLevel(dockPoint))}, panel {panelPoint} cover 0x{second:x} " +
                $"{RectOf(second)} hit {Describe(HitTopLevel(panelPoint))}, desktop {Describe(desktop)}.");

            var beforeShow = GetForegroundWindow();
            dock.Show();
            Pump();
            Check(HitTopLevel(dockPoint) == first && GetForegroundWindow() == beforeShow,
                "Tray-equivalent show does not raise or activate the Dock");
            Check(dock.TryActivate(tool.Id), "Item hotkey can invoke the folder's normal input route");
            Pump();
            Check(dock.TryActivate(tool.Id), "Folder hotkey can reopen the panel");
            Pump();
            Check(HitTopLevel(dockPoint) == first && HitTopLevel(panelPoint) == second &&
                GetForegroundWindow() == beforeShow, "Repeated hotkeys keep both surfaces below ordinary applications");

        }
        finally
        {
            firstCover.Close();
            secondCover.Close();
        }

        window.Close();
        Check(!window.IsVisible, "Dock close hides the desktop child");
        dock.Show();
        Pump();
        Check(window.IsVisible && DesktopWindowLayer.IsAttached(dockHandle), "Dock show restores the desktop child");
        Check(DestroyWindow(dockHandle), "Desktop lifecycle test destroys only the test Dock handle");
        Check(WaitFor(() => app.Windows.Cast<Window>().Any(item => item.Title == "泊屿 Dock" && item.IsVisible &&
            Handle(item) != dockHandle && DesktopWindowLayer.IsAttached(Handle(item)))),
            "Loss of the native Dock window rebuilds it on the desktop");
        return 0;
    }

    private static void VerifyShowDesktop(IDockSurface dock, DockItem item, nint dockHandle, nint desktop,
        NativePoint point, uint marker)
    {
        bool isSibling = GetAncestor(dockHandle, 1) != desktop;
        var initialBounds = RectOf(dockHandle);
        bool fellBehindDesktop = false;
        bool markerAppeared = false;
        bool markerDisappeared = false;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        PressWindowsD();
        try
        {
            while (clock.ElapsedMilliseconds < 1000)
            {
                if (isSibling)
                {
                    var stack = TopLevelWindows();
                    fellBehindDesktop |= stack.IndexOf(dockHandle) > stack.IndexOf(desktop);
                }
                bool markerVisible = ReadScreenPixel(point) == marker;
                markerDisappeared |= markerAppeared && !markerVisible;
                markerAppeared |= markerVisible;
                Pump(8);
            }
            Check(!fellBehindDesktop, "Dock stays above the Explorer desktop throughout Win+D");
            Check(markerAppeared && !markerDisappeared, "Dock pixels appear once and stay visible through Win+D");
            Check(WindowFromPoint(point) == dockHandle && dock.TryGetAnchor(item.Id, out _) && RectOf(dockHandle) == initialBounds,
                "Win+D exposes the Dock hit target at its original position");
        }
        finally
        {
            PressWindowsD();
            Pump(250);
        }

        Check(WaitFor(() => IsOrdinaryWindowCovering(point, desktop, dockHandle, marker)),
            "Second Win+D restores ordinary window occlusion of Dock pixels and input");
    }

    private static void PressWindowsD()
    {
        const ushort windows = 0x5B;
        const ushort d = 0x44;
        const uint keyUp = 2;
        NativeKeyboardInput[] input = [new(windows), new(d), new(d, keyUp), new(windows, keyUp)];
        Check(SendInput((uint)input.Length, input, Marshal.SizeOf<NativeKeyboardInput>()) == input.Length,
            "Send the Windows+D keyboard shortcut");
    }

    private static void InvokeShellDesktop(string action)
    {
        var type = Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!;
        var shell = Activator.CreateInstance(type)!;
        try { type.InvokeMember(action, BindingFlags.InvokeMethod, null, shell, null); }
        finally { _ = Marshal.FinalReleaseComObject(shell); }
    }

    private static void ActivateTestCover(Window cover)
    {
        if (cover.Activate())
            return;

        uint current = GetCurrentThreadId();
        uint foreground = GetWindowThreadProcessId(GetForegroundWindow(), 0);
        if (foreground == 0 || foreground == current || !AttachThreadInput(current, foreground, true))
            return;

        try { cover.Activate(); }
        finally { _ = AttachThreadInput(current, foreground, false); }
    }

    private static Window AppDockWindow(Application app) =>
        app.Windows.Cast<Window>().Single(window => window.Title == "泊屿 Dock");

    private static Window NewCover(string title, NativePoint point)
    {
        var window = new Window
        {
            Title = title,
            WindowStartupLocation = WindowStartupLocation.Manual,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.CanMinimize,
            Background = Brushes.SteelBlue,
            Width = 12,
            Height = 12,
            Content = new Border()
        };
        window.Show();
        Check(SetWindowPos(Handle(window), 0, point.X - 15, point.Y - 15, 30, 30, 0x0010),
            "Place ordinary test window");
        return window;
    }

    private static List<nint> TopLevelWindows()
    {
        var windows = new List<nint>();
        _ = EnumWindows((test, data) =>
        {
            windows.Add(test);
            return true;
        }, 0);
        return windows;
    }

    private static nint Handle(Window window) => new WindowInteropHelper(window).Handle;

    private static nint HitTopLevel(NativePoint point) => GetAncestor(WindowFromPoint(point), 2);

    private static string Describe(nint window)
    {
        var name = new StringBuilder(100);
        _ = GetClassNameW(window, name, name.Capacity);
        return $"0x{window:x} {name}";
    }

    private static NativePoint Center(ScreenPixelRect rectangle) =>
        new((rectangle.Left + rectangle.Right) / 2, (rectangle.Top + rectangle.Bottom) / 2);

    private static ScreenPixelRect RectOf(nint window)
    {
        Check(GetWindowRect(window, out var rect), "Read exact physical HWND bounds");
        return new(rect.Left, rect.Top, rect.Right, rect.Bottom);
    }

    private static bool ContainsEntry(Window window, string name) => Children(window).OfType<Button>()
        .Any(button => AutomationProperties.GetName(button).StartsWith(name, StringComparison.Ordinal));

    private static bool WaitFor(Func<bool> condition, int timeoutMilliseconds = 4000)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && clock.ElapsedMilliseconds < timeoutMilliseconds)
            Pump(50);
        return condition();
    }

    private static void Capture(Window window, string destination)
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(window);
        var rendered = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        rendered.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rendered));
        using var stream = File.Create(destination);
        encoder.Save(stream);
    }

    private static void PreviewFolder(Window window, DockItem item) => ShowFolder(window, item, DockFolderActivity.Preview);

    private static void ShowFolder(Window window, DockItem item, DockFolderActivity activity, bool explicitClick = false) => window.GetType()
        .GetMethod("ShowFolder", BindingFlags.Instance | BindingFlags.NonPublic)!
        .Invoke(window, [item, activity, explicitClick]);

    private static void CheckGeometry()
    {
        var area = new ScreenPixelRect(-1200, 0, 0, 740);
        Check(DockGeometry.Place(area, DockEdge.Bottom, 96, 300, 64, false) == new ScreenPixelRect(-750, 672, -450, 736),
            "100% bottom respects negative work area");
        Check(DockGeometry.Place(area, DockEdge.Bottom, 144, 300, 64, false) == new ScreenPixelRect(-825, 638, -375, 734),
            "150% converts DIP and keeps taskbar clearance");
        Check(DockGeometry.Place(area, DockEdge.Left, 144, 2000, 64, true) == new ScreenPixelRect(-1200, 12, -1195, 728),
            "150% reveal strip touches edge with corner clearance");
        Check(DockGeometry.Place(area, DockEdge.Top, 96, 2000, 64, false) == new ScreenPixelRect(-1192, 4, -8, 68),
            "wide Dock is clipped to the work area");
        Check(DockGeometry.Place(area, DockEdge.Right, 96, 100, 64, false) == new ScreenPixelRect(-68, 320, -4, 420),
            "right Dock uses the vertical work area");
        Check(DockGeometry.Place(area, DockEdge.Bottom, 96, 300, 64, false, edgeOffset: 0).Bottom == area.Bottom,
            "zero edge distance sits flush with the work area");
        var bottomStart = DockGeometry.Place(area, DockEdge.Bottom, 144, 300, 64, false);
        var bottomDrag = DockGeometry.DragPosition(area, DockEdge.Bottom, 144, bottomStart, new(240, -90), 0.5);
        Check(bottomDrag.EdgeOffset == 64 &&
            DockGeometry.Place(area, DockEdge.Bottom, 144, 300, 64, false, bottomDrag.AnchorFraction, bottomDrag.EdgeOffset) ==
            new ScreenPixelRect(-585, 548, -135, 644), "bottom drag uses exact physical displacement at 150 percent");
        var rightStart = DockGeometry.Place(area, DockEdge.Right, 96, 100, 64, false);
        var rightDrag = DockGeometry.DragPosition(area, DockEdge.Right, 96, rightStart, new(-60, -100), 0.5);
        Check(DockGeometry.Place(area, DockEdge.Right, 96, 100, 64, false, rightDrag.AnchorFraction, rightDrag.EdgeOffset) ==
            new ScreenPixelRect(-128, 220, -64, 320), "right drag moves along the vertical edge and away from it");
        var overshoot = DockGeometry.DragPosition(area, DockEdge.Bottom, 144, bottomStart, new(-1500, -1000), 0.5);
        Check(overshoot is (0, 200) &&
            DockGeometry.Place(area, DockEdge.Bottom, 144, 300, 64, true, overshoot.AnchorFraction, overshoot.EdgeOffset) ==
            new ScreenPixelRect(-1188, 735, -738, 740), "drag clamps placement and keeps the auto-hide sensor at the screen edge");
        Check(DockGeometry.Covers(new(0, 0, 1600, 900), new(0, 0, 1600, 900)) &&
            !DockGeometry.Covers(new(0, 0, 1600, 860), new(0, 0, 1600, 900)), "fullscreen screen versus work area");
    }

    private static void CheckPointerMotion()
    {
        double[] sizes = [30, 72, 46, 24, 60, 36, 28, 50, 46];
        Check(DockPointerMotion.TrackingTime(2) > 0.012 &&
            DockPointerMotion.TrackingTime(35) < 0.007 &&
            DockPointerMotion.TrackingTime(500) >= 0.005,
            "quick pointer sweeps tighten tracking while small movements stay eased and large jumps remain bounded");
        Check(DockPointerMotion.Position(55, [15, 95, 154]) == 0.5 && DockPointerMotion.Position(154, [15, 95, 154]) == 2,
            "unequal slots map the mouse position continuously between their centers");
        Check(DockPointerMotion.Weight(4, 4) == 1 &&
            DockPointerMotion.Weight(4.5, 4) == DockPointerMotion.Weight(4.5, 5) &&
            DockPointerMotion.Weight(4.8, 4) < DockPointerMotion.Weight(4.8, 5),
            "magnification transfers continuously between adjacent icons");
        Span<double> weights = stackalloc double[DockPointerMotion.WeightBufferSize];
        Span<double> growthBefore = stackalloc double[DockPointerMotion.WeightBufferSize + 1];
        var centered = new DockPointerMotion.HoverProfile(4, sizes, weights, growthBefore);
        Check(centered.ShiftAt(4) == 0 && centered.ShiftAt(3) < 0 && centered.ShiftAt(5) > 0,
            "neighbors move away without shifting the focus");
        bool gapsHold = true;
        foreach (double pointer in new[] { 0, 0.3, 4d, 4.5, 7.4, 8 })
        {
            var profile = new DockPointerMotion.HoverProfile(pointer, sizes, weights, growthBefore);
            for (int index = 0; index < sizes.Length - 1; index++)
            {
                double separation = profile.ShiftAt(index + 1) - profile.ShiftAt(index);
                double required = (sizes[index] * DockPointerMotion.Weight(pointer, index) +
                    sizes[index + 1] * DockPointerMotion.Weight(pointer, index + 1)) / 2;
                gapsHold &= Math.Abs(separation - required) < 0.001;
            }
        }
        Check(gapsHold, "active and neighboring buttons keep their gap even at double size");
    }

    private static void CheckPointerRendering(Window window, IDockSurface dock, DockItem firstItem,
        Button first, Button next, DemoLauncher icons, ConfigurationSession session)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            Console.WriteLine("SKIP the WPF motion visual because Windows animation is disabled.");
            return;
        }

        var update = typeof(DockWindow).GetMethod("UpdatePointerMotion", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var clear = typeof(DockWindow).GetMethod("ClearPointerMotion", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var activeMotion = typeof(DockWindow).GetField("motionRun", BindingFlags.Instance | BindingFlags.NonPublic)!;
        TransformGroup Motion(Button button) => (TransformGroup)((FrameworkElement)button.Content).RenderTransform;
        Matrix State(Button button) => ((MatrixTransform)Motion(button).Children[0]).Matrix;
        Check(dock.TryGetAnchor(firstItem.Id, out DockAnchor? before), "motion test has a visible folder anchor");
        update.Invoke(window, [new Point(first.ActualWidth / 2, first.ActualHeight / 2)]);
        Check(State(first).M11 > 1 && State(first).M11 < session.Effective.Layout.Magnification,
            "first entry applies a partial hover transform before the next render");
        Pump(220);
        Check(State(first).M11 > State(next).M11 && State(first).OffsetY < 0 && State(next).OffsetX > 0,
            "hover lifts the centered icon and pushes its neighbor to the side");
        Check(activeMotion.GetValue(window) is null, "settled hover stops frame updates while the pointer is stationary");
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(window)
            .TransformBounds(new Rect(new Size(element.ActualWidth, element.ActualHeight)));
        var icon = (FrameworkElement)first.Content;
        var frame = Bounds((FrameworkElement)window.FindName("Backplate"));
        var viewport = Bounds((FrameworkElement)window.FindName("Viewport"));
        Check(frame.Height <= icon.ActualHeight + 11 && Bounds(icon).Top < frame.Top && viewport.Contains(Bounds(icon)),
            "a compact visible frame allows the lifted icon to draw completely above it");
        Check(before!.Bounds.Top <= (int)Math.Round(icon.PointToScreen(new Point()).Y),
            "the stationary folder anchor leaves room for the maximally lifted icon");
        var midpoint = (VisualTreeHelper.GetOffset(first).X + VisualTreeHelper.GetOffset(next).X + first.ActualWidth) / 2;
        update.Invoke(window, [new Point(midpoint, first.ActualHeight / 2)]);
        Check(State(first).M11 > State(next).M11, "pointer movement does not instantly jump to the next scale");
        Pump(220);
        Check(Math.Abs(State(first).M11 - State(next).M11) < 0.01 && State(first).M11 > 1,
            "both real buttons enlarge between adjacent slots");
        Check(dock.TryGetAnchor(firstItem.Id, out DockAnchor? after) && before == after,
            "animated icons do not move the folder popup anchor");
        clear.Invoke(window, [true]);
        Pump(240);
        Check(State(first).IsIdentity && State(next).IsIdentity && activeMotion.GetValue(window) is null,
            "leaving eases the icons to rest and turns off frame updates");
        Check(icons.IconSizes.Count > 0 && icons.IconSizes.Min() >= 47,
            "icons are fetched once at their maximum animated size at 100% DPI or above");
        var pulse = typeof(DockWindow).GetMethod("PlayClickMotion", BindingFlags.Instance | BindingFlags.NonPublic)!;
        update.Invoke(window, [new Point(first.ActualWidth / 2, first.ActualHeight / 2)]);
        Pump(235);
        double hoverScale = State(first).M11;
        pulse.Invoke(window, [first]);
        var pulseOffset = (TranslateTransform)Motion(first).Children[1];
        Check(State(first).M11 == hoverScale && pulseOffset.Y < 0 && viewport.Contains(Bounds(icon)),
            "the click immediately lifts the icon within the drawable area and keeps the hover magnification");
        Check(WaitFor(() => pulseOffset.Y == 0 && activeMotion.GetValue(window) is null, 600) && State(first).M11 == hoverScale,
            "the click settles into the existing hover position and stops frame updates");
        clear.Invoke(window, [false]);

        var edit = session.BeginEdit();
        var original = session.Effective;
        session.Preview(edit, original with { Behavior = original.Behavior with { AnimationSpeed = 50 } });
        update.Invoke(window, [new Point(first.ActualWidth / 2, first.ActualHeight / 2)]);
        double slowEntry = State(first).M11;
        clear.Invoke(window, [false]);
        session.Preview(edit, original with { Behavior = original.Behavior with { AnimationSpeed = 200 } });
        update.Invoke(window, [new Point(first.ActualWidth / 2, first.ActualHeight / 2)]);
        Check(State(first).M11 > slowEntry && slowEntry > 1, "animation speed scales progress at initial hover");
        session.Preview(edit, original with { Layout = original.Layout with { Magnification = 1.65 } });
        Pump();
        update.Invoke(window, [new Point(first.ActualWidth / 2, first.ActualHeight / 2)]);
        Pump(240);
        Check(Math.Abs(State(first).M11 - 1.65) < 0.01, "the configured hover size controls the actual dock drawing");
        session.Preview(edit, original with { Layout = original.Layout with { FolderPanelAvoidMagnifiedDock = false } });
        Pump();
        var backplate = (FrameworkElement)window.FindName("Backplate");
        Check(dock.TryGetAnchor(firstItem.Id, out var compact) && compact!.Bounds.Top == (int)Math.Round(backplate.PointToScreen(new Point()).Y),
            "turning off reserved icon space anchors the folder to the visible dock edge");
        session.Preview(edit, original with { Layout = original.Layout with { Magnification = 1 } });
        Pump();
        update.Invoke(window, [new Point(first.ActualWidth / 2, first.ActualHeight / 2)]);
        Check(State(first).IsIdentity && activeMotion.GetValue(window) is null, "100 percent disables idle hover rendering");
        session.Preview(edit, original with { Behavior = original.Behavior with { ReduceFolderOpeningAnimation = true, ReduceDockAnimation = false } });
        update.Invoke(window, [new Point(first.ActualWidth / 2, first.ActualHeight / 2)]);
        Check(State(first).M11 > 1, "reducing folder animation leaves real Dock hover movement enabled");
        session.Preview(edit, original with { Behavior = original.Behavior with { ReduceFolderOpeningAnimation = false, ReduceDockAnimation = true } });
        update.Invoke(window, [new Point(first.ActualWidth / 2, first.ActualHeight / 2)]);
        Check(State(first).IsIdentity && activeMotion.GetValue(window) is null, "reducing Dock animation stops its hover frames independently");
        session.CancelPreview(edit);
        Pump();
    }

    private static void CheckDockMenu(Window window, Button folder, Button application)
    {
        var menuField = typeof(DockWindow).GetField("dockMenu", BindingFlags.Instance | BindingFlags.NonPublic)!;
        DockMenuWindow Open(Button tile)
        {
            tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
            {
                RoutedEvent = UIElement.PreviewMouseUpEvent
            });
            Pump();
            return (DockMenuWindow)menuField.GetValue(window)!;
        }
        string[] Headers(DockMenuWindow menu) => Children(menu).OfType<Button>().Select(AutomationProperties.GetName).ToArray();
        DockMenuWindow menu = Open(folder);
        var titles = Headers(menu);
        Check(menu.IsOpen && titles.Take(4).SequenceEqual(["打开", "打开文件所在位置", "以管理员身份打开", "在资源管理器中打开文件夹"]) &&
            !titles.Contains("显示更多选项"), "Dock folder menu keeps its direct commands without the native menu entry");
        Check(Mouse.Captured is null, "an open Dock menu leaves mouse input free");
        menu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(menu), Environment.TickCount, Key.Escape)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
        Check(!menu.IsOpen, "Escape dismisses the open Dock menu");

        menu = Open(application);
        titles = Headers(menu);
        Check(menu.IsOpen && titles.Take(4).SequenceEqual(["打开", "打开文件所在位置", "以管理员身份打开", "打开新窗口"]) &&
            !titles.Contains("显示更多选项"), "Dock application menu keeps the direct new-window action without the native menu entry");
        var area = SystemParameters.WorkArea;
        var menuBounds = RectOf(Handle(menu));
        var scale = VisualTreeHelper.GetDpi(menu).DpiScaleX;
        var outsideLeft = menuBounds.Left < (area.Left + area.Width / 2) * scale ? area.Right - 104 : area.Left + 24;
        var outside = new Window
        {
            Left = outsideLeft, Top = area.Top + 24, Width = 80, Height = 72, Topmost = true,
            Background = Brushes.White, ShowActivated = false, ShowInTaskbar = false,
            WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual
        };
        var hasCursor = GetCursorPos(out var originalCursor);
        try
        {
            nint outsideHandle = new WindowInteropHelper(outside).EnsureHandle();
            HwndSource.FromHwnd(outsideHandle)!.AddHook(IgnoreMouseActivation);
            outside.Show();
            Pump(45);
            var point = outside.PointToScreen(new Point(25, 25));
            var actual = new NativePoint((int)Math.Round(point.X), (int)Math.Round(point.Y));
            Check(menu.IsOpen && (actual.X < menuBounds.Left || actual.X >= menuBounds.Right) && HitTopLevel(actual) == outsideHandle,
                "the tray-style menu is open beside a nonactivating click target");
            Check(SetCursorPos(actual.X, actual.Y), "the desktop accepts the test cursor position");
            Pump(32);
            Check(GetCursorPos(out var pressedAt) && pressedAt == actual && HitTopLevel(pressedAt) == outsideHandle,
                "the pointer is still over the nonactivating target before mouse-down");
            Check(SendMouseInput(1, [new(0x0002)], Marshal.SizeOf<NativeMouseInput>()) == 1, "Windows accepted the outside mouse-down");
            try { Check(WaitFor(() => !menu.IsOpen, 1200), "a real outside mouse-down dismisses the menu without needing activation"); }
            finally { SendMouseInput(1, [new(0x0004)], Marshal.SizeOf<NativeMouseInput>()); }
        }
        finally
        {
            if (menu.IsOpen)
                menu.Close();
            outside.Close();
            if (hasCursor)
                SetCursorPos(originalCursor.X, originalCursor.Y);
        }
    }

    private static nint IgnoreMouseActivation(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        handled = message == 0x0021;
        return handled ? 3 : 0;
    }

    private static void CheckDockEdits()
    {
        DockItem folder = Item("Folder", DockItemKind.Folder);
        DockItem document = Item("Document", DockItemKind.Document);
        var configuration = new DockConfiguration { Items = [folder, document] };
        var moved = DockWindow.ReorderItem(configuration, document.Id, folder.Id);
        Check(moved.Items.SequenceEqual([document, folder]), "Dock rearranges pinned items with their existing identities");
        Check(DockWindow.ReorderItem(moved, document.Id, folder.Id) == moved, "dropping at the current position is a no-op");

        string path = Path.Combine(Path.GetTempPath(), "DockSurfaceChecks.lnk");
        var inserted = DockWindow.PinPaths(configuration, [path, path.ToUpperInvariant(), "relative.exe"], document.Id);
        Check(inserted.Items is [var first, { Kind: DockItemKind.Shortcut } shortcut, var last] &&
            first == folder && last == document && shortcut.Source.Path == path && shortcut.Launch.Kind == DockLaunchKind.ShellItem,
            "external drop pins a shortcut at the insertion slot and deduplicates source paths");
    }

    private static int Width(ScreenPixelRect bounds) => bounds.Right - bounds.Left;
    private static DockItem Item(string name, DockItemKind kind) => new(Guid.NewGuid(), name, kind,
        new DockItemSource(DockSourceKind.FileSystem, Path.Combine(Path.GetTempPath(), name)), new DockLaunchTarget(DockLaunchKind.ShellItem));

    private static Button Tile(DependencyObject root, string name)
    {
        foreach (DependencyObject child in Children(root))
        {
            if (child is Button button && AutomationProperties.GetName(button) == name)
                return button;
        }
        throw new InvalidOperationException($"Missing test tile {name}.");
    }

    private static IEnumerable<DependencyObject> Children(DependencyObject node)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(node, i);
            yield return child;
            foreach (DependencyObject descendant in Children(child))
                yield return descendant;
        }
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));

    private static void Pump(int wait = 0)
    {
        var frame = new DispatcherFrame();
        if (wait == 0)
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        else
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(wait) };
            timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
            timer.Start();
        }
        Dispatcher.PushFrame(frame);
    }

    private static void Check(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException(name);
        Console.WriteLine($"PASS {name}");
    }

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, nint processId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint from, uint to, bool attach);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);

    // Win32 INPUT contains a type and a union of mouse, keyboard, and hardware input. The x64 union starts at byte 8.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private readonly struct NativeKeyboardInput(ushort key, uint flags = 0)
    {
        [FieldOffset(0)] private readonly uint type = 1;
        [FieldOffset(8)] private readonly ushort virtualKey = key;
        [FieldOffset(12)] private readonly uint keyboardFlags = flags;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, NativeKeyboardInput[] input, int size);

    private delegate bool WindowEnumeration(nint window, nint data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowEnumeration callback, nint data);

    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int count);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private readonly struct NativeMouseInput(uint flags)
    {
        [FieldOffset(0)] private readonly uint type = 0;
        [FieldOffset(20)] private readonly uint mouseFlags = flags;
    }

    [DllImport("user32.dll", EntryPoint = "SendInput")]
    private static extern uint SendMouseInput(uint count, NativeMouseInput[] inputs, int size);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtr(nint window, int index);

    [DllImport("user32.dll")]
    private static extern nint GetDC(nint window);

    [DllImport("user32.dll")]
    private static extern int ReleaseDC(nint window, nint dc);

    [DllImport("gdi32.dll")]
    private static extern uint GetPixel(nint dc, int x, int y);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(nint window);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    private sealed class DemoPanel : IFolderPanel
    {
        public FolderPanelState State { get; private set; } = new(0, false, false, false);
        public DockFolderRequest? Request { get; private set; }
        public int CloseCount { get; private set; }
        public List<string> ChangedDirectories { get; } = [];
        public event EventHandler? StateChanged;
        public void NotifyDirectoryChanged(string directory) => ChangedDirectories.Add(directory);

        public void Open(DockFolderRequest request)
        {
            Request = request;
            Publish(activity: request.Activity);
        }

        public void UpdateAnchor(long generation, DockAnchor anchor)
        {
            if (Request?.Generation == generation)
                Request = Request with { Anchor = anchor };
        }

        public void Close(long generation)
        {
            if (Request?.Generation != generation)
                return;
            CloseCount++;
            Request = null;
            State = new FolderPanelState(generation, false, false, false);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Publish(bool menu = false, DockFolderActivity? activity = null)
        {
            State = new FolderPanelState(Request!.Generation, true, false, menu, activity ?? State.Activity);
            StateChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Dispose() { }
    }

    private sealed class DemoLauncher(Action? onLaunch) : IShellLaunchService, IShellIconService, IDockShellCommands
    {
        public List<LaunchRequest> Launches { get; } = [];
        public List<int> IconSizes { get; } = [];

        public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
        {
            Launches.Add(request);
            onLaunch?.Invoke();
            return Task.FromResult(new LaunchResult(request.Generation, ShellLaunchStatus.Dispatched));
        }

        public Task<ShellIconResult> GetIconAsync(ShellIconRequest request, CancellationToken cancellationToken = default)
        {
            IconSizes.Add(request.PixelSize);
            return Task.FromResult(new ShellIconResult(request.Generation, request.Source.StableId, ShellIconStatus.Unavailable));
        }

        public bool CanLocate(ShellSourceIdentity source) => true;
        public bool CanRunAs(ShellSourceIdentity source, DockItemKind kind) =>
            kind is DockItemKind.Application or DockItemKind.Shortcut;
        public bool CanShowMoreOptions(ShellSourceIdentity source) => true;
        public Task<LaunchResult> LocateAsync(LaunchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LaunchResult(request.Generation, ShellLaunchStatus.Dispatched));
        public Task<LaunchResult> RunAsAsync(LaunchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LaunchResult(request.Generation, ShellLaunchStatus.Dispatched));
        public Task<ShellMenuResult> ShowMoreOptionsAsync(ShellMenuRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ShellMenuResult(request.Generation, ShellMenuStatus.Canceled));
    }
}
