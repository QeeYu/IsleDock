using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using QingzhouDock;
using QingzhouDock.Configuration;
using QingzhouDock.FolderPanel;
using QingzhouDock.Services;
using QingzhouDock.Shell;

internal static class Program
{
    [STAThread]
    public static int Main(string[] arguments)
    {
        if (arguments is ["--mark", var marker])
        {
            File.WriteAllText(marker, "launched");
            return 0;
        }
        if (arguments is ["--panel-size"])
        {
            CheckPanelSize();
            return 0;
        }

        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Startup += async (_, _) =>
        {
            var basePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppContext.BaseDirectory));
            var fixture = Path.Combine(basePath, $"folder-panel-fixture-{Guid.NewGuid():N}");
            var exitCode = 0;
            try
            {
                Directory.CreateDirectory(fixture);
                var demo = arguments switch { ["--demo"] => "Tool", ["--demo", "Temp"] => "Temp", ["--demo", "Tool"] => "Tool", _ => null };
                var render = arguments is ["--render", var destination] ? Path.GetFullPath(destination) : null;
                await CheckAsync(fixture, demo, arguments is ["--desktop"], render, arguments is ["--file-actions"],
                    arguments is ["--opening"], arguments is ["--navigation"], arguments is ["--ordering"],
                    arguments is ["--return"]);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine(exception);
                exitCode = 1;
            }
            finally
            {
                if (Path.GetDirectoryName(Path.GetFullPath(fixture)) == basePath && Directory.Exists(fixture))
                    Directory.Delete(fixture, recursive: true);
                application.Shutdown(exitCode);
            }
        };
        return application.Run();
    }

    private static void CheckPanelSize()
    {
        var work = new ScreenPixelRect(0, 0, 1920, 1040);
        var anchor = new DockAnchor(Guid.Empty, new(940, 980, 980, 1020), DockEdge.Bottom);
        var normal = FolderPanelPlacement.Calculate(anchor, work, 1, 150, list: false);
        var narrow = FolderPanelPlacement.Calculate(anchor, work, 1, 150, list: false, widthPercent: 50);
        var wide = FolderPanelPlacement.Calculate(anchor, work, 1, 150, list: false, widthPercent: 150);
        Require(narrow.Columns == 3 && normal.Columns == 6 && wide.Columns == 9 && narrow.Width < normal.Width &&
            normal.Width < wide.Width && narrow.IconSize == wide.IconSize, "Grid width changes the column limit independently of icon size");
        var shortList = FolderPanelPlacement.Calculate(anchor, work, 1, 150, list: true, widthPercent: 50, maxHeightPercent: 25);
        var tallList = FolderPanelPlacement.Calculate(anchor, work, 1, 150, list: true, widthPercent: 150, maxHeightPercent: 85);
        Require(shortList.Columns == 1 && tallList.Columns == 1 && shortList.Width < tallList.Width &&
            shortList.Height < tallList.Height && tallList.Height <= work.Bottom * .85,
            "List width and maximum height change independently");
        var sideAnchor = anchor with { Bounds = normal.Bounds };
        var side = FolderPanelPlacement.Calculate(sideAnchor, work, 1, 150, list: false, sidePane: true,
            widthPercent: 160, maxHeightPercent: 85);
        var shortGrid = FolderPanelPlacement.Calculate(sideAnchor, work, 1, 2, list: false, sidePane: true,
            widthPercent: 160, maxHeightPercent: 85);
        Require(side.Bounds.Left >= work.Left && side.Bounds.Right <= work.Right && side.Bounds.Top >= work.Top &&
            side.Bounds.Bottom <= work.Bottom && shortGrid.Columns == 2 && shortGrid.Height < side.Height,
            "A side panel fits on screen and stays compact with few entries");
    }

    private static async Task CheckAsync(string fixture, string? demo, bool desktop, string? render, bool fileActions, bool opening,
        bool navigationInput, bool ordering, bool returnInput)
    {
        using var modules = new AppModules();
        Require(modules.CreateFolderPanel is not null && !modules.Directories.GetType().Name.Contains("Unavailable"), "production services and panel registered");
        var store = new ConfigurationStore(Path.Combine(fixture, "configuration"));
        var configuration = new ConfigurationSession(store, await store.LoadAsync());
        var notices = new List<string>();
        var context = new FolderPanelContext(configuration, modules.Directories, modules.Launcher, modules.Icons, modules.Menus, notices.Add, modules.Commands);
        using var registered = modules.CreateFolderPanel!(context);
        Require(registered is DockFolderPanel, "application factory creates the folder panel");
        using var panel = new DockFolderPanel(context, attachToDesktop: false);
        var (area, scale) = PanelNative.GetMonitor(new(Guid.Empty, new(0, 0, 1, 1), DockEdge.Bottom), 0);
        var x = (area.Right + area.Left) / 2;
        var anchor = new DockAnchor(Guid.Empty, new(x - 26, area.Bottom - 60, x + 26, area.Bottom - 8), DockEdge.Bottom);
        long generation = 0;
        Console.WriteLine($"Work area {area.Right - area.Left} x {area.Bottom - area.Top}; scale {scale:P0}");

        if (render is not null)
        {
            await RenderExampleAsync(panel, configuration, anchor, fixture, render);
            return;
        }
        if (desktop)
        {
            await VerifyPendingClickAsync(context, fixture, anchor, attachToDesktop: true);
            await CheckDesktopLayerAsync((DockFolderPanel)registered, anchor, scale, fixture);
            return;
        }
        if (fileActions)
        {
            await VerifyMenuFileActionsAsync(panel, fixture, anchor);
            return;
        }

        if (ordering)
        {
            await VerifyFolderOrderingAsync(context, fixture, anchor);
            return;
        }

        if (returnInput)
        {
            await VerifyReturnInputAsync(context, fixture, area);
            return;
        }

        if (navigationInput)
        {
            await VerifyNestedTransitionAsync(context, fixture, anchor);
            await VerifyNavigationInputAsync(context, fixture, anchor, area, scale);
            return;
        }

        if (demo is { } demoDirectory)
        {
            var directory = CatalogueFixture(fixture, demoDirectory);
            panel.Open(Request(directory, FolderOpenMode.Automatic, anchor, ++generation, DockFolderActivity.Held));
            while (panel.State.IsOpen)
                await Task.Delay(150);
            return;
        }

        if (opening)
        {
            await Dispatcher.Yield(DispatcherPriority.SystemIdle);
            var warmed = Application.Current.Windows.OfType<FolderPanelWindow>().Single();
            Require(warmed.Handle != 0 && !warmed.IsVisible, "the production panel prepares its native window without showing it");
            await VerifyFastReadAsync(context, fixture, anchor);
            await VerifyPendingClickAsync(context, fixture, anchor, attachToDesktop: false);
            await VerifyInPlaceSwitchAsync(context, fixture, anchor);
            await VerifyStableSlotsAsync(context, fixture, anchor);
            generation = await VerifyOpeningAnimationAsync(configuration, panel, Fixture(fixture, "opening", 1, ".txt"), anchor, 1);
            var gap = Request(Fixture(fixture, "adjust-gap", 2, ".txt"), FolderOpenMode.Grid, anchor, ++generation);
            panel.Open(gap);
            await UntilAsync(() => panel.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 2 });
            await VerifyDockGapAsync(configuration, panel, gap, scale);
            return;
        }

        CheckPlacement();
        await VerifyFastReadAsync(context, fixture, anchor);
        await VerifyPendingClickAsync(context, fixture, anchor, attachToDesktop: false);
        await VerifyInPlaceSwitchAsync(context, fixture, anchor);
        await VerifyStableSlotsAsync(context, fixture, anchor);
        await VerifyEntryLabelsAsync(context, fixture, anchor);
        await VerifyPointerTargetsAsync(context, fixture, anchor);
        await VerifyHeldLeaveAndMenuAsync(context, fixture, anchor);
        generation = await VerifyOpeningAnimationAsync(configuration, panel, Fixture(fixture, "opening", 1, ".txt"), anchor, ++generation);
        var maximum = FolderPanelPlacement.Calculate(anchor, area, scale, 10000, list: false);
        var exact = maximum.Columns * Math.Max(1, (int)((maximum.Height - FolderPanelPlacement.ChromeHeight) / maximum.RowHeight));
        var cases = new (string Label, int Count)[]
        {
            ("empty", 0), ("one", 1), ("two", 2), ("four", 4), ("exact", exact), ("plus_one", exact + 1),
            ("tool_grid", 27), ("three_hundred", 300), ("three_thousand", 3000), ("ten_thousand", 10000)
        };
        Console.WriteLine("case,entries,first_ms,complete_ms,first_screen_icons,peak_containers,visible_capacity,peak_working_mib");
        foreach (var scene in cases)
        {
            var directory = scene.Label == "tool_grid" ? CatalogueFixture(fixture, "Tool") : Fixture(fixture, scene.Label, scene.Count, ".txt");
            var open = Request(directory, scene.Label == "tool_grid" ? FolderOpenMode.Automatic : FolderOpenMode.Grid, anchor, ++generation);
            panel.Open(open);
            await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed &&
                (scene.Count == 0 || panel.Observe() is { Containers: > 0, FirstItemMs: not null }));
            var observed = panel.Observe();
            using var process = Process.GetCurrentProcess();
            Console.WriteLine(FormattableString.Invariant($"{scene.Label},{observed.Count},{observed.FirstItemMs:F1},{observed.CompleteMs:F1},{observed.IconRequests},{observed.PeakContainers},{observed.VisibleCapacity},{process.PeakWorkingSet64 / (1024d * 1024):F1}"));
            Require(observed.Count == scene.Count && observed.Matches == scene.Count && !observed.IsList, "matrix read count and grid");
            Require(observed.PeakContainers <= observed.VisibleCapacity + maximum.Columns * 3, "controls limited to the visible and prefetch rows");
            var window = WindowsPanel();
            if (scene.Count is 1 or 2)
            {
                Require(!window.IsStatusVisible && !window.IsSearchVisible && window.Viewport.ScrollableHeight <= 1 &&
                    window.Height - window.Viewport.ViewportHeight < 51, "one or two items fit without a reserved status or search row");
                window.Search.Text = "Sample";
                Require(window.IsStatusVisible && window.IsSearchVisible, "filtering still shows its count");
                window.Search.Clear();
                Require(!window.IsStatusVisible && !window.IsSearchVisible, "clearing the filter restores compact layout");
            }
            if (scene.Label == "exact")
                Require(window.Viewport.ScrollableHeight <= 1, "one screen fits without a scrollbar");
            if (scene.Label == "plus_one")
                Require(window.Viewport.ScrollableHeight > 0, "one additional item enables scrolling");
            if (scene.Count == 10000)
            {
                Require(observed.IconRequests < 150, "first screen only queries a bounded number of icons");
                panel.Open(open with { Activity = DockFolderActivity.Held });
                window.Viewport.FocusItem(scene.Count - 1, ensureVisible: true);
                var last = ShellIdentity.FromPath(Path.Combine(directory, "Sample 09999.txt")).StableId;
                await UntilAsync(() => panel.Observe().ScrollOffset > 0 && panel.Observe().Selection == last &&
                    window.Viewport.MenuPointFor(scene.Count - 1) is not null);
                Require(panel.Observe().PeakContainers <= observed.VisibleCapacity + maximum.Columns * 3, "end of the list remains virtualized");
                await VerifyResizingAsync(configuration, panel, list: false);
                await VerifySpacingAsync(configuration, panel);
            }
            panel.Close(open.Generation);
        }

        var documentFolder = CatalogueFixture(fixture, "Temp");
        var documents = Request(documentFolder, FolderOpenMode.Automatic, anchor, ++generation);
        panel.Open(documents);
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
        Require(panel.Observe() is { IsList: true, Count: 15 }, "documents use the automatic list");
        panel.Open(documents with { Activity = DockFolderActivity.Held });
        Require(panel.State is { Activity: DockFolderActivity.Held, IsOpen: true } && panel.Observe().Count == 15, "same-generation promotion preserves contents");
        await VerifyResizingAsync(configuration, panel, list: true);
        await VerifySpacingAsync(configuration, panel);
        await VerifyDockGapAsync(configuration, panel, documents, scale);
        panel.Close(documents.Generation - 1);
        Require(panel.State.IsOpen, "old close is ignored");
        panel.Close(documents.Generation);

        var deepRoot = Fixture(fixture, "depth", 120, ".txt");
        var sibling = Directory.CreateDirectory(Path.Combine(deepRoot, "Sample z sibling")).FullName;
        var paths = new List<string>();
        var directoryPath = deepRoot;
        for (var i = 2; i <= 10; i++)
        {
            directoryPath = Path.Combine(directoryPath, $"Sample z directory {i}");
            Directory.CreateDirectory(directoryPath);
            paths.Add(directoryPath);
        }
        var childFile = Path.Combine(paths[^1], "Sample fixture.txt");
        File.WriteAllText(childFile, "Test entry");

        var pendingMenu = new PendingMenu();
        using (var navigation = new DockFolderPanel(context with { Menus = pendingMenu }, attachToDesktop: false))
        {
            var deep = Request(deepRoot, FolderOpenMode.List, anchor, 1, DockFolderActivity.Held);
            navigation.Open(deep);
            await UntilAsync(() => navigation.Observe().Status == DirectoryBatchStatus.Completed);
            var navigationWindow = WindowsPanel();
            navigationWindow.Search.Text = "Sample";
            await UntilAsync(() => navigation.Observe().Matches == 122);
            navigationWindow.Viewport.FocusItem(121, ensureVisible: true);
            await UntilAsync(() => navigation.Observe().ScrollOffset > 0);
            var original = navigation.Observe();
            var parentBounds = navigation.Bounds;
            Require(original.Depth == 1, "root is level one");
            navigation.Invoke(Entry(paths[0], DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => navigation.VisibleSidePane?.Observe().Status == DirectoryBatchStatus.Completed);
            var childPane = navigation.VisibleSidePane!;
            Require(navigation.Bounds == parentBounds && navigation.Observe().ScrollOffset == original.ScrollOffset &&
                childPane.Bounds is { } childBounds && parentBounds is { } rootBounds && !Overlap(childBounds, rootBounds),
                "first child opens beside a stationary parent");
            navigation.Invoke(Entry(sibling, DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => childPane.Observe().Status == DirectoryBatchStatus.Completed);
            Require(navigation.VisibleSidePane == childPane && childPane.Observe().DirectoryId == ShellIdentity.FromPath(sibling).StableId &&
                navigation.Bounds == parentBounds, "switching siblings reuses the single child window and leaves the parent in place");
            navigation.Invoke(Entry(paths[0], DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => childPane.Observe().Status == DirectoryBatchStatus.Completed);
            for (var index = 1; index < paths.Count; index++)
            {
                childPane.Invoke(Entry(paths[index], DockItemKind.Folder), keepOpen: false);
                await UntilAsync(() => childPane.Observe().Status == DirectoryBatchStatus.Completed);
                Require(childPane.Observe().Depth == index + 1 && navigation.VisibleSidePane == childPane &&
                    navigation.Bounds == parentBounds, "deeper navigation stays in the one side pane");
            }

            var childWindow = WindowsPanel(child: true);
            childWindow.Search.Text = "fixture";
            var pending = childPane.OpenMenuAsync(Entry(childFile, DockItemKind.Document), new(anchor.Bounds.Left, anchor.Bounds.Top));
            Require(navigation.State.IsMenuOpen && pendingMenu.Source?.FileSystemPath == childFile, "menu retains the original source identity");
            navigation.Escape();
            await pending;
            Require(!navigation.State.IsMenuOpen && childPane.Observe() is { Filter: "fixture", Depth: 9 }, "first Esc dismisses only the side menu session");
            navigation.Escape();
            Require(childPane.Observe() is { Filter.Length: 0, Depth: 9 } && navigation.Observe().Filter == "Sample", "next Esc clears only the child filter");
            await VerifyLoopAsync(childPane, deepRoot, paths[^1]);
            for (var depth = 8; depth >= 1; depth--)
            {
                navigation.Escape();
                Require(childPane.Observe().Depth == depth, "Esc returns one child directory");
            }
            navigation.Escape();
            Require(navigation.VisibleSidePane is null && navigation.State.IsOpen && navigation.Bounds == parentBounds,
                "Esc closes the first child and leaves the stationary parent visible");
            await UntilAsync(() => navigation.Observe().ScrollOffset > 0);
            var returned = navigation.Observe();
            var childSelected = returned.Selection == ShellIdentity.FromPath(paths[0]).StableId;
            Require(returned.Filter == "Sample" && returned.ScrollAnchor == original.ScrollAnchor && childSelected,
                $"back restores filter, scroll anchor and selected child (filter: {returned.Filter}, " +
                $"offset: {original.ScrollOffset:G} → {returned.ScrollOffset:G}, child selected: {childSelected})");
            navigation.Escape();
            navigation.Escape();
            Require(!navigation.State.IsOpen, "Esc closes the root after clearing its filter");
        }

        var slowLaunch = new PendingLaunch();
        using (var delayed = new DockFolderPanel(context with
        {
            Launcher = slowLaunch,
            Directories = new DelayedDirectoryService(modules.Directories, TimeSpan.FromMilliseconds(35))
        }, attachToDesktop: false))
        {
            var first = Request(documentFolder, FolderOpenMode.List, anchor, 1);
            delayed.Open(first);
            await UntilAsync(() => delayed.Observe().Status == DirectoryBatchStatus.Completed);
            var document = Entry(Path.Combine(documentFolder, "文件索引.txt"), DockItemKind.Document);
            delayed.Invoke(document, keepOpen: false);
            Require(!delayed.State.IsOpen && slowLaunch.Request?.Generation == 1, "normal launch closes immediately and dispatches once");
            delayed.Open(Request(deepRoot, FolderOpenMode.List, anchor, 2));
            delayed.Open(Request(documentFolder, FolderOpenMode.List, anchor, 3));
            slowLaunch.Complete(ShellLaunchStatus.Failed);
            await UntilAsync(() => delayed.Observe().Status == DirectoryBatchStatus.Completed);
            Require(delayed.State is { Generation: 3, IsOpen: true } && delayed.Observe().Count == 15 && notices.Count == 0,
                "old launch and canceled directory do not replace the reopened panel");
            delayed.Invoke(document, keepOpen: true);
            Require(delayed.State.IsOpen && slowLaunch.Request?.Generation == 3, "Ctrl launch keeps the panel open");
            slowLaunch.Complete(ShellLaunchStatus.Dispatched);
        }

        var absent = Request(Path.Combine(fixture, "missing"), FolderOpenMode.Automatic, anchor, ++generation);
        panel.Open(absent);
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Missing);
        panel.Close(absent.Generation);

        await VerifyProductionLaunchAndMenuAsync(panel, fixture, anchor, ++generation);
        Console.WriteLine("Navigation depths 1/3/10, restoration, menu-session Escape, missing directory and both launch paths: PASS.");
    }

    private static async Task RenderExampleAsync(DockFolderPanel panel, ConfigurationSession configuration, DockAnchor anchor,
        string fixture, string destination)
    {
        var root = Directory.CreateDirectory(Path.Combine(fixture, "示例工具箱")).FullName;
        var documents = Directory.CreateDirectory(Path.Combine(root, "项目资料")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "图像工具"));
        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        WriteShortcut(Path.Combine(root, "画图.lnk"), Path.Combine(system, "mspaint.exe"));
        WriteShortcut(Path.Combine(root, "记事本.lnk"), Path.Combine(system, "notepad.exe"));
        File.WriteAllText(Path.Combine(documents, "交接记录.txt"), "Example");
        File.WriteAllText(Path.Combine(documents, "快捷键备忘.txt"), "Example");
        File.WriteAllText(Path.Combine(documents, "示例计划.txt"), "Example");

        panel.Open(Request(root, FolderOpenMode.Grid, anchor, 1, DockFolderActivity.Held));
        await UntilAsync(() => panel.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 4 });
        var original = panel.Bounds;
        panel.Invoke(Entry(documents, DockItemKind.Folder), keepOpen: false);
        await UntilAsync(() => panel.VisibleSidePane?.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 3 });
        Require(panel.Bounds == original, "rendered parent stays in place when the side opens");
        var parentWindow = WindowsPanel();
        var childWindow = WindowsPanel(child: true);
        await UntilAsync(() => !parentWindow.IsOpeningAnimated && !childWindow.IsOpeningAnimated);
        Require(!parentWindow.IsSearchVisible && !childWindow.IsSearchVisible, "small directories collapse both empty search fields");
        Directory.CreateDirectory(destination);
        var edit = configuration.BeginEdit();
        foreach (var theme in new[] { DockTheme.Light, DockTheme.Dark })
        {
            configuration.Preview(edit, edit.Configuration with { Layout = edit.Configuration.Layout with { Theme = theme } });
            await Task.Delay(180);
            var output = Path.Combine(destination, theme == DockTheme.Light ? "folder-side-light.png" : "folder-side-dark.png");
            RenderPanelLayers(output, theme, (parentWindow, panel.Bounds!.Value), (childWindow, panel.VisibleSidePane!.Bounds!.Value));
            Console.WriteLine(Path.GetFileName(output));
            var side = panel.VisibleSidePane!;
            if (childWindow.Viewport.EntryAt(0) is { } entry && childWindow.Viewport.MenuPointFor(0) is { } point)
            {
                await side.OpenMenuAsync(entry, point);
                var menuOutput = Path.Combine(destination, theme == DockTheme.Light ? "folder-menu-light.png" : "folder-menu-dark.png");
                var popup = FileMenuPopup(childWindow);
                await UntilAsync(() => PresentationSource.FromVisual(popup.Child) is HwndSource);
                var menu = (FrameworkElement)((HwndSource)PresentationSource.FromVisual(popup.Child)).RootVisual;
                menu.UpdateLayout();
                var topLeft = menu.PointToScreen(new Point());
                var bottomRight = menu.PointToScreen(new Point(menu.ActualWidth, menu.ActualHeight));
                var menuBounds = new ScreenPixelRect((int)Math.Round(topLeft.X), (int)Math.Round(topLeft.Y),
                    (int)Math.Round(bottomRight.X), (int)Math.Round(bottomRight.Y));
                RenderPanelLayers(menuOutput, theme, (parentWindow, panel.Bounds!.Value), (childWindow, side.Bounds!.Value), (menu, menuBounds));
                Console.WriteLine(Path.GetFileName(menuOutput));
                panel.Escape();
            }
        }
        configuration.CancelPreview(edit);
        panel.Close(1);
    }

    private static void RenderPanelLayers(string path, DockTheme theme, params (FrameworkElement Visual, ScreenPixelRect Bounds)[] layers)
    {
        const int padding = 24;
        var left = layers.Min(layer => layer.Bounds.Left) - padding;
        var top = layers.Min(layer => layer.Bounds.Top) - padding;
        var width = layers.Max(layer => layer.Bounds.Right) - left + padding;
        var height = layers.Max(layer => layer.Bounds.Bottom) - top + padding;
        var compositor = new DrawingVisual();
        using (var layer = compositor.RenderOpen())
        {
            var backing = new SolidColorBrush(theme == DockTheme.Light ? Color.FromRgb(228, 238, 248) : Color.FromRgb(30, 37, 48));
            layer.DrawRectangle(backing, null, new Rect(0, 0, width, height));
            foreach (var (visual, bounds) in layers)
            {
                visual.UpdateLayout();
                var dpi = VisualTreeHelper.GetDpi(visual);
                var rendered = new RenderTargetBitmap(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top,
                    dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                rendered.Render(visual);
                layer.DrawImage(rendered, new Rect(bounds.Left - left, bounds.Top - top, rendered.PixelWidth, rendered.PixelHeight));
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(compositor);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        png.Save(stream);
    }

    private static async Task CheckDesktopLayerAsync(DockFolderPanel panel, DockAnchor anchor, double scale, string fixture)
    {
        var folder = Fixture(fixture, "desktop-panel", 2, ".txt");
        var previewChild = Fixture(folder, "child", 2, ".txt");
        panel.Open(Request(folder, FolderOpenMode.Grid, anchor, 1));
        Require(panel.State.IsOpen, "Explorer desktop host accepts the real folder window");
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
        var window = WindowsPanel();
        Require(DesktopWindowLayer.IsAttached(window.Handle) && DesktopWindowLayer.IsAtDesktopOrder(window.Handle) && !window.Topmost,
            "real popup is attached to the desktop in desktop Z-order");
        panel.Invoke(Entry(previewChild, DockItemKind.Folder), keepOpen: false);
        await UntilAsync(() => panel.VisibleSidePane?.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: > 0 });
        var windowChild = WindowsPanel(child: true);
        Require(DesktopWindowLayer.IsAttached(windowChild.Handle) && DesktopWindowLayer.IsAtDesktopOrder(windowChild.Handle) && !windowChild.Topmost &&
            DesktopWindowLayer.IsAtDesktopOrder(window.Handle), "side pane and parent stay together in desktop Z-order");
        var tile = windowChild.Viewport.MenuPointFor(0)!.Value;
        var cover = new Window
        {
            Left = tile.X / scale - 80, Top = tile.Y / scale - 65, Width = 160, Height = 130,
            Background = Brushes.White, ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, WindowStyle = WindowStyle.None
        };
        try
        {
            cover.Show();
            var coverHandle = new WindowInteropHelper(cover).Handle;
            var target = PanelNative.HitWindow(tile);
            var hitRoot = GetAncestor(target, 2);
            var desktopRoot = GetAncestor(DesktopWindowLayer.FindDesktopHost(), 2);
            Require(hitRoot == coverHandle || hitRoot != 0 && hitRoot != desktopRoot &&
                !PanelNative.IsInputFor(target, window.Handle) && !PanelNative.IsInputFor(target, windowChild.Handle),
                "an ordinary window occludes the desktop popup");
            await panel.VisibleSidePane!.OpenMenuAsync(windowChild.Viewport.EntryAt(0)!, tile);
            Require(panel.State.IsMenuOpen, "the occluded side pane owns a file menu");
            panel.HandlePointerDown(target);
            Require(!panel.State.IsOpen && !panel.State.IsMenuOpen,
                "input on a covering window closes the file menu and both desktop panels");

            var preview = Request(folder, FolderOpenMode.Grid, anchor, 2);
            panel.Open(preview);
            await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
            var handle = window.Handle;
            var beforePromotion = ((UIElement)window.Content).Clip;
            var nativeVisibilityChanges = 0;
            var nativePosition = HwndSource.FromHwnd(handle)!;
            nint WatchVisibility(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
            {
                const int showWindow = 0x0018;
                const int windowPosChanging = 0x0046;
                const uint changeVisibility = 0x0040 | 0x0080;
                if (message == showWindow || message == windowPosChanging &&
                    (Marshal.PtrToStructure<NativeWindowPosition>(lParam).Flags & changeVisibility) != 0)
                    nativeVisibilityChanges++;
                return 0;
            }

            nativePosition.AddHook(WatchVisibility);
            try { panel.Open(preview with { Activity = DockFolderActivity.Held, ExplicitClick = true }); }
            finally { nativePosition.RemoveHook(WatchVisibility); }
            Require(WindowsPanel() == window && window.Handle == handle && !DesktopWindowLayer.IsAttached(handle) &&
                !IsNativeTopmost(handle) && nativeVisibilityChanges == 0 && ReferenceEquals(beforePromotion, ((UIElement)window.Content).Clip),
                "a Dock click promotes the same preview HWND without a show/hide cycle, topmost state or restarted reveal");
            panel.Invoke(Entry(previewChild, DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => panel.VisibleSidePane?.Observe().Status == DirectoryBatchStatus.Completed && !windowChild.IsOpeningAnimated &&
                windowChild.Viewport.MenuPointFor(0) is not null);
            var foregroundTile = windowChild.Viewport.MenuPointFor(0)!.Value;
            var hit = PanelNative.HitWindow(foregroundTile);
            Require(WindowsPanel(child: true) == windowChild && !DesktopWindowLayer.IsAttached(windowChild.Handle) && !IsNativeTopmost(windowChild.Handle) &&
                PanelNative.IsInputFor(hit, windowChild.Handle),
                $"the side pane follows the click and is accessible in front of the ordinary window (preview tile {tile}, explicit tile {foregroundTile}, hit {hit:X}, cover {coverHandle:X}, panel {windowChild.Handle:X})");
            var coverBounds = new ScreenPixelRect(foregroundTile.X - 40, foregroundTile.Y - 40, foregroundTile.X + 40, foregroundTile.Y + 40);
            Require(DesktopWindowLayer.TryPlaceForegroundPanel(coverHandle, coverBounds, raise: true) &&
                !IsNativeTopmost(coverHandle) && PanelNative.IsInputFor(PanelNative.HitWindow(foregroundTile), coverHandle),
                "a subsequent ordinary window can cover the folder panel again");
            panel.Close(2);

            panel.Open(Request(folder, FolderOpenMode.Grid, anchor, 3));
            await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
            Require(DesktopWindowLayer.IsAttached(window.Handle) && DesktopWindowLayer.IsAtDesktopOrder(window.Handle),
                "a later hover returns the reused window to the desktop layer");
            panel.Close(3);
        }
        finally { cover.Close(); }
        panel.Close(1);
        Require(!window.IsVisible && !windowChild.IsVisible && !panel.State.IsOpen, "close cleans up both desktop surfaces");
        Console.WriteLine("Desktop previews, foreground click promotion, side pane Z-order and cleanup: PASS.");
    }

    private static async Task VerifyResizingAsync(ConfigurationSession configuration, DockFolderPanel panel, bool list)
    {
        var original = panel.Observe();
        var topEntry = original.ScrollAnchor;
        var selected = original.Selection;
        var edit = configuration.BeginEdit();
        var preview = edit.Configuration with { Layout = edit.Configuration.Layout with { FolderPanelIconSize = 88 } };
        Require(configuration.Preview(edit, preview) == SettingsChangeStatus.Applied, "folder icon size preview applies");
        await UntilAsync(() => panel.Observe().IconSize == 88);
        var enlarged = panel.Observe();
        Require(enlarged.RowHeight >= enlarged.IconSize + (list ? 12 : 56) && enlarged.IsList == list,
            "grid and list rows grow with their icons");
        Require(enlarged.IsList || enlarged.Containers <= enlarged.VisibleCapacity + 18, "larger icons still virtualize");
        Require(enlarged.Selection == selected && (topEntry is null || enlarged.ScrollAnchor == topEntry || enlarged.ScrollOffset > 0),
            "enlarging retains selection and a scroll position near the end");
        Require(configuration.CancelPreview(edit) == SettingsChangeStatus.Canceled, "folder icon size preview can be undone");
        await UntilAsync(() => panel.Observe().IconSize == original.IconSize);
        Require(panel.Observe().Selection == selected && panel.Observe().IsList == list, "undo preserves selection and panel mode");
        Console.WriteLine($"{(list ? "List" : "Grid")} icon size preview/undo: {original.IconSize:g} → {enlarged.IconSize:g} → {panel.Observe().IconSize:g} DIP.");
    }

    private static async Task VerifySpacingAsync(ConfigurationSession configuration, DockFolderPanel panel)
    {
        var original = panel.Observe();
        var edit = configuration.BeginEdit();
        var wide = edit.Configuration with { Layout = edit.Configuration.Layout with { FolderPanelIconSpacing = 20 } };
        Require(configuration.Preview(edit, wide) == SettingsChangeStatus.Applied, "standalone panel spacing previews");
        await UntilAsync(() => panel.Observe().ItemSpacing == 20);
        var spacious = panel.Observe();
        Require(spacious.IconSize == original.IconSize && spacious.RowHeight - original.RowHeight == 12 && spacious.Selection == original.Selection,
            "spacing adds 12 DIP to the layout without resizing icons or replacing selection");
        Require(configuration.CancelPreview(edit) == SettingsChangeStatus.Canceled, "standalone panel spacing is reversible");
        await UntilAsync(() => panel.Observe().ItemSpacing == original.ItemSpacing);
        Require(panel.Observe().IconSize == original.IconSize && panel.Observe().Selection == original.Selection, "spacing undo restores the previous layout");
        Console.WriteLine($"{(original.IsList ? "List" : "Grid")} spacing preview/undo: {original.ItemSpacing:g} → {spacious.ItemSpacing:g} → {panel.Observe().ItemSpacing:g} DIP.");
    }

    private static async Task VerifyDockGapAsync(ConfigurationSession configuration, DockFolderPanel panel,
        DockFolderRequest request, double scale)
    {
        var original = panel.Bounds!.Value;
        var before = panel.Observe();
        var edit = configuration.BeginEdit();
        const int configuredGap = 80;
        var layout = edit.Configuration.Layout with { FolderPanelGap = configuredGap };
        Require(configuration.Preview(edit, edit.Configuration with { Layout = layout }) == SettingsChangeStatus.Applied,
            "folder gap preview applies");
        await UntilAsync(() => panel.Bounds?.Bottom == request.Anchor.Bounds.Top - (int)Math.Round(configuredGap * scale));
        Require(panel.Observe().Selection == before.Selection && panel.Observe().ScrollAnchor == before.ScrollAnchor,
            "changing only the panel gap preserves selection and scroll position");
        Require(configuration.CancelPreview(edit) == SettingsChangeStatus.Canceled, "folder gap preview is reversible");
        await UntilAsync(() => panel.Bounds == original);
        Console.WriteLine("Folder gap preview moves the root panel and restores it on undo: PASS.");
    }

    private static async Task<long> VerifyOpeningAnimationAsync(ConfigurationSession configuration, DockFolderPanel panel, string folder,
        DockAnchor anchor, long generation)
    {
        var edit = configuration.BeginEdit();
        var reduced = edit.Configuration with { Behavior = edit.Configuration.Behavior with { ReduceFolderOpeningAnimation = true, ReduceDockAnimation = false } };
        Require(configuration.Preview(edit, reduced) == SettingsChangeStatus.Applied, "reduce-motion preview applied");
        panel.Open(Request(folder, FolderOpenMode.Grid, anchor, generation));
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
        var window = WindowsPanel();
        Require(!window.IsOpeningAnimated, "reducing folder animation bypasses opening while Dock animation is enabled");
        Require(panel.Observe().Selection is null && !window.Viewport.HasTileFocus,
            "opening begins with no selected entry and no focus outline on a tile");
        panel.Close(generation);
        Require(configuration.CancelPreview(edit) == SettingsChangeStatus.Canceled, "reduce-motion preview undone");
        var dockOnly = configuration.BeginEdit();
        Require(configuration.Preview(dockOnly, dockOnly.Configuration with { Behavior = dockOnly.Configuration.Behavior with
            { ReduceDockAnimation = true, ReduceFolderOpeningAnimation = false } }) == SettingsChangeStatus.Applied,
            "Dock motion can be reduced without changing folder motion");
        var visual = (UIElement)window.Content;
        var scene = (FrameworkElement)VisualTreeHelper.GetChild(visual, 0);
        var frames = new List<(Matrix Transform, double Opacity)>();
        var unchangedNativeBounds = true;
        void RecordFrame(object? sender, EventArgs args)
        {
            if (!window.IsVisible || !window.IsOpeningAnimated)
                return;
            frames.Add((scene.RenderTransform.Value, scene.Opacity));
            unchangedNativeBounds &= panel.Bounds is { } bounds && PanelNative.IsAtBounds(window.Handle, bounds);
        }

        var watch = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Input, RecordFrame, window.Dispatcher);
        watch.Start();
        try
        {
            var click = Request(folder, FolderOpenMode.Grid, anchor, ++generation, DockFolderActivity.Held);
            panel.Open(click with { ExplicitClick = true });
            await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
            Require(window.IsOpeningAnimated == SystemParameters.ClientAreaAnimation, "folder opening follows Windows animation even with Dock motion reduced");
            await UntilAsync(() => !window.IsOpeningAnimated);
        }
        finally { watch.Stop(); configuration.CancelPreview(dockOnly); }
        if (SystemParameters.ClientAreaAnimation)
        {
            var bounds = panel.Bounds!.Value;
            var height = (bounds.Bottom - bounds.Top) / VisualTreeHelper.GetDpi(window).DpiScaleY;
            Require(frames.Select(frame => frame.Transform.M11).Distinct().Count() >= 3 && unchangedNativeBounds &&
                frames[0] is { Transform.M11: > 0 and < .6, Opacity: < 1 } &&
                frames.All(frame => frame.Transform.M11 == frame.Transform.M22 &&
                    Math.Abs(frame.Transform.OffsetY + frame.Transform.M22 * height - height) < 1) &&
                frames.Zip(frames.Skip(1)).All(pair => pair.First.Transform.M11 <= pair.Second.Transform.M11 &&
                    pair.First.Opacity <= pair.Second.Opacity),
                "the window expands and fades in from the Dock-facing edge at fixed native bounds");
            Console.WriteLine($"Window restore sampled {frames.Count} scaled frames.");
        }
        Require(panel.Observe().Selection is null && !window.Viewport.HasTileFocus,
            "clicking to reopen the folder also avoids auto-selection");
        var down = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, Environment.TickCount, Key.Down)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        visual.RaiseEvent(down);
        Require(down.Handled && panel.Observe().Selection == window.Viewport.EntryAt(0)?.Source.StableId,
            "pressing Down still selects the first visible entry");
        panel.Close(generation);
        Require(!window.IsOpeningAnimated && scene.RenderTransform.Value.IsIdentity && scene.Opacity == 1 && scene.CacheMode is null,
            "hidden panels release the temporary transform and cached scene");
        panel.Open(Request(folder, FolderOpenMode.Grid, anchor, ++generation, DockFolderActivity.Held) with { ExplicitClick = true });
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed && !window.IsOpeningAnimated);
        Require(panel.Observe().Selection is null && !window.Viewport.HasTileFocus,
            "an entry selected in the previous session stays unselected when the window is reused");
        panel.Close(generation);
        Console.WriteLine("Window restore motion, preference and hidden cleanup: PASS.");
        return generation;
    }

    private static async Task VerifyStableSlotsAsync(FolderPanelContext context, string fixture, DockAnchor anchor)
    {
        var location = Directory.CreateDirectory(Path.Combine(fixture, "stable-slots")).FullName;
        var firstPath = Path.Combine(location, "A.txt");
        var lastPath = Path.Combine(location, "Z.txt");
        File.WriteAllText(firstPath, "A");
        File.WriteAllText(lastPath, "Z");
        var batches = new ReversedBatches(Entry(lastPath, DockItemKind.Document), Entry(firstPath, DockItemKind.Document));
        var icons = new PendingIcons(context.Icons);
        using var panel = new DockFolderPanel(context with { Directories = batches, Icons = icons }, attachToDesktop: false);
        panel.Open(Request(location, FolderOpenMode.Grid, anchor, 1));
        await UntilAsync(() => panel.Observe().Count == 1);
        Require(panel.Observe().Containers == 0, "a provisional slot is absent while the first unsorted batch is visible in progress");
        await UntilAsync(() => Application.Current.Windows.OfType<FolderPanelWindow>().Any(window => window.IsVisible));
        var window = WindowsPanel();
        await UntilAsync(() => window.EmptyMessage.Contains("正在读取文件夹", StringComparison.Ordinal));
        batches.NextBatch();
        await UntilAsync(() => panel.Observe().Count == 2);
        Require(panel.Observe().Containers == 0, "the late A entry does not displace a displayed Z item");
        batches.Complete();
        await UntilAsync(() => window.Viewport.EntryAt(1) is not null);
        Require(window.EmptyMessage.Length == 0 && window.Viewport.LabelAt(0)?.Title == "A" && window.Viewport.LabelAt(1)?.Title == "Z" &&
            window.Viewport.EntryAt(0)?.DisplayName == "A.txt" && window.Viewport.EntryAt(1)?.DisplayName == "Z.txt",
            "all actionable slots first appear in normal sort order");
        var firstPoint = window.Viewport.MenuPointFor(0);
        var lastPoint = window.Viewport.MenuPointFor(1);
        Require(firstPoint is not null && lastPoint is not null, "both fixed screen slots have a hit point");
        icons.Release();
        await UntilAsync(() => icons.CompletedRequests >= 2);
        Require(window.Viewport.EntryAt(0)?.DisplayName == "A.txt" && window.Viewport.MenuPointFor(0) == firstPoint &&
            window.Viewport.EntryAt(1)?.DisplayName == "Z.txt" && window.Viewport.MenuPointFor(1) == lastPoint,
            "late Shell icons do not move names or screen hit regions");
        panel.Close(1);
        Console.WriteLine("Stable slots with reversed slow batches and delayed Shell icons: PASS.");
    }

    private static async Task VerifyFastReadAsync(FolderPanelContext context, string fixture, DockAnchor anchor)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "quick-empty")).FullName;
        var directories = new DeferredEmptyDirectory();
        using var panel = new DockFolderPanel(context with { Directories = directories }, attachToDesktop: false);
        panel.Open(Request(directory, FolderOpenMode.Grid, anchor, 1));
        Require(panel.State.IsOpen && Application.Current.Windows.OfType<FolderPanelWindow>().All(window => !window.IsVisible),
            "a pending first open stays logically open without showing a provisional window");
        directories.Complete();
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
        var window = WindowsPanel();
        Require(window.EmptyMessage == "此文件夹为空", "a completed empty directory shows its empty state");
        await Task.Delay(300);
        Require(window.EmptyMessage == "此文件夹为空", "the expired reading delay cannot overwrite the empty state");
        panel.Close(1);
        Console.WriteLine("Fast read hides progress until the empty state is known: PASS.");
    }

    private static async Task VerifyInPlaceSwitchAsync(FolderPanelContext context, string fixture, DockAnchor anchor)
    {
        var first = Fixture(fixture, "switch-first", 3, ".txt");
        var second = Fixture(fixture, "switch-second", 1, ".txt");
        var directories = new DelayedDirectoryRead(context.Directories, second);
        using var panel = new DockFolderPanel(context with { Directories = directories }, attachToDesktop: false);
        panel.Open(Request(first, FolderOpenMode.Grid, anchor, 1));
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
        var window = WindowsPanel();
        await UntilAsync(() => panel.Observe().Containers == 3 && !window.IsOpeningAnimated);
        var bounds = panel.Bounds;
        FolderPanelWindow? replacement = null;
        var oldMoved = false;
        var frames = new List<(Matrix Transform, double Opacity)>();
        void RecordFrame(object? sender, EventArgs e)
        {
            oldMoved |= window.IsVisible && bounds is { } original && !PanelNative.IsAtBounds(window.Handle, original);
            replacement ??= Application.Current.Windows.OfType<FolderPanelWindow>()
                .SingleOrDefault(candidate => candidate != window && candidate.IsVisible);
            if (replacement is not { IsOpeningAnimated: true } next)
                return;
            var scene = (UIElement)VisualTreeHelper.GetChild((Visual)next.Content, 0);
            frames.Add((scene.RenderTransform.Value, scene.Opacity));
        }

        var shiftedAnchor = anchor with { Bounds = anchor.Bounds with { Left = anchor.Bounds.Left + 88, Right = anchor.Bounds.Right + 88 } };
        panel.Open(Request(second, FolderOpenMode.Grid, shiftedAnchor, 2));
        Require(WindowsPanel() == window && panel.Bounds == bounds && window.Viewport.ContainerCount == 3 &&
            !window.IsOpeningAnimated && !window.IsHitTestVisible, "switching keeps the previous frame pending the new layout");
        await Task.Delay(300);
        Require(window.IsVisible && window.Viewport.ContainerCount == 3 && window.EmptyMessage.Length == 0,
            "a slow switch retains the old content through the progress delay");
        CompositionTarget.Rendering += RecordFrame;
        try
        {
            directories.Release();
            await UntilAsync(() => !window.IsVisible && panel.Observe().Containers == 1);
            replacement ??= WindowsPanel();
            Require(WindowsPanel() == replacement && replacement != window && panel.Bounds != bounds && !oldMoved &&
                replacement.Viewport.EntryAt(0)?.Source.FileSystemPath?.StartsWith(second, StringComparison.OrdinalIgnoreCase) == true,
                "the new surface appears at its anchor without moving the old surface while visible");
            await UntilAsync(() => !replacement.IsOpeningAnimated);
        }
        finally { CompositionTarget.Rendering -= RecordFrame; }
        if (SystemParameters.ClientAreaAnimation)
            Require(frames.Select(frame => frame.Transform.M11).Distinct().Count() >= 3 &&
                frames[0] is { Transform.M11: >= .8 and < .95, Opacity: < 1 } &&
                frames.Zip(frames.Skip(1)).All(pair => pair.First.Transform.M11 <= pair.Second.Transform.M11),
                "the visible replacement unfolds across several frames without shrinking to first-open size");

        panel.Open(Request(first, FolderOpenMode.Grid, anchor, 3));
        await UntilAsync(() => window.Viewport.ContainerCount == 3 && (!SystemParameters.ClientAreaAnimation || window.IsOpeningAnimated));
        var edit = context.Configuration.BeginEdit();
        var reduced = edit.Configuration with { Behavior = edit.Configuration.Behavior with { ReduceMotion = true } };
        Require(context.Configuration.Preview(edit, reduced) == SettingsChangeStatus.Applied, "reduce motion applies during a switch");
        panel.Open(Request(second, FolderOpenMode.Grid, shiftedAnchor, 4));
        await UntilAsync(() => !window.IsVisible && panel.Observe().Containers == 1);
        var finalScene = (UIElement)VisualTreeHelper.GetChild((Visual)replacement.Content, 0);
        Require(replacement.IsVisible && !replacement.IsOpeningAnimated && finalScene.RenderTransform.Value.IsIdentity && finalScene.CacheMode is null,
            "another rapid switch cancels the prior animation and respects reduced motion");
        panel.Close(4);
        Require(context.Configuration.CancelPreview(edit) == SettingsChangeStatus.Canceled, "reduce-motion preview undone");
        Console.WriteLine($"Folder switch kept the old bounds, sampled {frames.Count} animation callbacks and respected reduced motion: PASS.");
    }

    private static async Task VerifyPendingClickAsync(FolderPanelContext context, string fixture, DockAnchor anchor, bool attachToDesktop)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "pending-click")).FullName;
        var directories = new DeferredEmptyDirectory();
        using var panel = new DockFolderPanel(context with { Directories = directories }, attachToDesktop);
        await Dispatcher.Yield(DispatcherPriority.SystemIdle);
        var existingWindows = Application.Current.Windows.OfType<FolderPanelWindow>().ToHashSet();
        panel.ScheduleWarmUp();
        await Dispatcher.Yield(DispatcherPriority.SystemIdle);
        var window = Application.Current.Windows.OfType<FolderPanelWindow>().Single(candidate => !existingWindows.Contains(candidate));
        var hwnd = window.Handle;
        var hover = Request(directory, FolderOpenMode.Grid, anchor, 1);
        panel.Open(hover);
        Require(panel.State is { Activity: DockFolderActivity.Preview, IsOpen: true } && !window.IsVisible && panel.Bounds is null,
            "a pending hover has a reusable native window and defers the first layout");
        var anchorBounds = hover.Anchor.Bounds;
        var clickAnchor = hover.Anchor with { Bounds = anchorBounds with { Left = anchorBounds.Left + 16, Right = anchorBounds.Right + 16 } };
        panel.Open(hover with { Anchor = clickAnchor, Activity = DockFolderActivity.Held, ExplicitClick = true });
        Require(panel.State is { Activity: DockFolderActivity.Held, IsOpen: true, Generation: 1 } && !window.IsVisible && directories.Reads == 1,
            "click promotes the pending hover in place without a second read or provisional frame");
        directories.Complete();
        await UntilAsync(() => window.IsVisible && panel.Observe().Status == DirectoryBatchStatus.Completed);
        var layout = context.Configuration.Effective.Layout;
        var (area, scale) = PanelNative.GetMonitor(clickAnchor, 0);
        var expected = FolderPanelPlacement.Calculate(clickAnchor, area, scale, 0, list: false, layout.FolderPanelIconSize,
            searchVisible: false, preferredSpacing: layout.FolderPanelIconSpacing, dockGap: layout.FolderPanelGap);
        Require(WindowsPanel() == window && window.Handle == hwnd && panel.Bounds == expected.Bounds &&
            PanelNative.IsAtBounds(hwnd, expected.Bounds) && (!attachToDesktop || !DesktopWindowLayer.IsAttached(hwnd)),
            "the first visible click frame uses the same window, newest anchor, and ordinary window layer");
        await UntilAsync(() => !window.IsOpeningAnimated);
        var visual = (UIElement)window.Content;
        Require(visual.Opacity == 1 && visual.Clip is null,
            "the same frame settles fully revealed and removes its opening clip");
        panel.Close(1);

        panel.Open(hover with { Generation = 2 });
        await UntilAsync(() => window.IsVisible);
        Require(WindowsPanel() == window && window.Handle == hwnd && directories.Reads == 2 &&
            (!attachToDesktop || DesktopWindowLayer.IsAttached(hwnd) && DesktopWindowLayer.IsAtDesktopOrder(hwnd)),
            "later hover reuses the window and returns it to the desktop layer when enabled");
        panel.Close(2);
        Console.WriteLine("Pending hover promotes to click and reuses the same visible frame and window: PASS.");
    }

    private static async Task VerifyEntryLabelsAsync(FolderPanelContext context, string fixture, DockAnchor anchor)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "display-labels")).FullName;
        var labels = new Dictionary<string, FolderEntryLabel>(StringComparer.Ordinal)
        {
            ["report"] = new("report"),
            ["report.txt"] = new("report", "txt"),
            ["report.md"] = new("report", "md"),
            ["report.md.bak"] = new("report.md"),
            ["package.tar.gz"] = new("package.tar"),
            ["folder.v2"] = new("folder.v2"),
            [".config.local"] = new(".config.local"),
            ["flat"] = new("flat")
        };
        foreach (var file in labels.Keys.Where(name => name != "folder.v2"))
            File.WriteAllText(Path.Combine(directory, file), file);
        Directory.CreateDirectory(Path.Combine(directory, "folder.v2"));
        using var panel = new DockFolderPanel(context, attachToDesktop: false);
        foreach (var mode in new[] { FolderOpenMode.List, FolderOpenMode.Grid })
        {
            var request = Request(directory, mode, anchor, mode == FolderOpenMode.List ? 1 : 2);
            panel.Open(request);
            await UntilAsync(() => panel.Observe().Count == labels.Count && panel.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: > 0 });
            var window = WindowsPanel();
            var ordered = labels.Keys.Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
            for (var index = 0; index < ordered.Length; index++)
            {
                window.Viewport.FocusItem(index, ensureVisible: true);
                Require(window.Viewport.LabelAt(index) == labels[ordered[index]] &&
                    window.Viewport.EntryAt(index)?.Source.FileSystemPath == Path.Combine(directory, ordered[index]),
                    "labels preserve folder and dotfile names, distinguish shared titles and use the original source paths");
            }
            window.Search.Text = ".gz";
            await UntilAsync(() => panel.Observe().Matches == 1 && window.Viewport.LabelAt(0)?.Title == "package.tar");
            Require(window.Viewport.EntryAt(0)?.DisplayName == "package.tar.gz", "search still matches the original extension");
            panel.Close(request.Generation);
        }
        Console.WriteLine("List and grid labels hide the final extension and disambiguate collisions while search and actions retain sources: PASS.");
    }

    private static async Task VerifyReturnInputAsync(FolderPanelContext context, string fixture, ScreenPixelRect area)
    {
        var rootPath = Directory.CreateDirectory(Path.Combine(fixture, "return-input")).FullName;
        var shortPath = Directory.CreateDirectory(Path.Combine(rootPath, "短面板")).FullName;
        var widePath = Fixture(shortPath, "较宽面板", 15, ".txt");
        var edit = context.Configuration.BeginEdit();
        var behavior = edit.Configuration.Behavior with { AutoCloseHeldFoldersOnPointerLeave = true, FolderLeaveDelayMs = 270,
            ReduceFolderOpeningAnimation = true };
        Require(context.Configuration.Preview(edit, edit.Configuration with { Behavior = behavior }) == SettingsChangeStatus.Applied,
            "test Back and the path menu with pointer-leave close enabled");
        var right = area.Right - 120;
        var anchor = new DockAnchor(Guid.Empty, new(right - 20, area.Bottom - 58, right + 20, area.Bottom - 8), DockEdge.Bottom);
        var original = PanelNative.CursorPosition();
        using var root = new DockFolderPanel(context, attachToDesktop: false);
        try
        {
            root.Open(Request(rootPath, FolderOpenMode.Grid, anchor, 1, DockFolderActivity.Held) with { ExplicitClick = true });
            await UntilAsync(() => root.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 1 });
            var rootBounds = root.Bounds;
            root.Invoke(Entry(shortPath, DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => root.VisibleSidePane?.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 1 });
            var side = root.VisibleSidePane!;
            var shortBounds = side.Bounds;

            await ShowWideLevelAsync();
            var wideWindow = WindowsPanel(child: true);
            var title = FindButton(wideWindow, "较宽面板 · 选择上级目录");
            var wideBounds = side.Bounds;
            title.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu = ((Grid)wideWindow.Viewport.Parent).Children.OfType<Popup>().Single(popup => popup.Placement == PlacementMode.Custom);
            await UntilAsync(() => menu.IsOpen && menu.Child is FrameworkElement { ActualHeight: > 0 });
            var menuCard = (FrameworkElement)menu.Child;
            Require(menuCard.ActualWidth <= 212 && menuCard.ActualHeight <= 60 && side.Bounds == wideBounds &&
                menuCard.PointToScreen(new Point()).Y >= title.PointToScreen(new Point(0, title.ActualHeight)).Y - 3,
                "the ancestor menu drops below the title in a compact popup without relayout");
            await ClickButtonAsync(FindButton(menuCard, "返回 短面板"), ((HwndSource)PresentationSource.FromVisual(menuCard)).Handle);
            await UntilAsync(() => side.Bounds == shortBounds && side.Observe().Depth == 1);
            await Task.Delay(400);
            Require(root.State.IsOpen && root.VisibleSidePane == side && root.Bounds == rootBounds,
                "choosing a shorter ancestor from the dropdown keeps the folder group open");

            await ShowWideLevelAsync();
            var current = WindowsPanel(child: true);
            await ClickButtonAsync(FindButton(current, "返回上一级"), current.Handle);
            await UntilAsync(() => side.Bounds == shortBounds && side.Observe().Depth == 1);
            await Task.Delay(400);
            Require(root.State.IsOpen && root.VisibleSidePane == side, "stationary pointer after Back to a shorter frame does not close it");

            current = WindowsPanel(child: true);
            await ClickButtonAsync(FindButton(current, "返回上一级"), current.Handle);
            await UntilAsync(() => root.VisibleSidePane is null);
            await Task.Delay(400);
            Require(root.State.IsOpen && root.Bounds == rootBounds, "Back closes only the last child even when the pointer is beyond the parent");

            Require(SetCursorPos(area.Left + 15, area.Top + 15), "the test moves the mouse away after Back");
            await UntilAsync(() => !root.State.IsOpen);

            async Task ShowWideLevelAsync()
            {
                side.Invoke(Entry(widePath, DockItemKind.Folder), keepOpen: false);
                await UntilAsync(() => side.Observe() is { Depth: 2, Status: DirectoryBatchStatus.Completed } &&
                    Application.Current.Windows.OfType<FolderPanelWindow>().Count(window => window.IsVisible && window.Title == "泊屿 Dock 子文件夹") == 1);
                Require(side.Bounds is { } wide && shortBounds is { } compact && wide.Left < compact.Left,
                    "the wider child extends farther left than its compact ancestor");
            }
        }
        finally
        {
            context.Configuration.CancelPreview(edit);
            if (original is { } previous)
                SetCursorPos(previous.X, previous.Y);
        }
        Console.WriteLine("Downward ancestor menu, Back to a shorter frame, Back to the parent, and actual pointer-leave close: PASS.");

        static Button FindButton(DependencyObject current, string name) => ButtonIn(current, name)
            ?? throw new InvalidOperationException($"Missing folder command '{name}'.");

        static Button? ButtonIn(DependencyObject current, string name)
        {
            if (current is Button button && button.IsVisible && AutomationProperties.GetName(button) == name)
                return button;
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(current); index++)
                if (ButtonIn(VisualTreeHelper.GetChild(current, index), name) is { } found)
                    return found;
            return null;
        }

        static Task<long> ClickButtonAsync(FrameworkElement button, nint owner)
        {
            var point = button.PointToScreen(new Point(button.ActualWidth / 2, button.ActualHeight / 2));
            return ClickAsync(new((int)Math.Round(point.X), (int)Math.Round(point.Y)), owner);
        }
    }

    private static async Task VerifyNestedTransitionAsync(FolderPanelContext context, string fixture, DockAnchor anchor)
    {
        var rootPath = Directory.CreateDirectory(Path.Combine(fixture, "nested-transition")).FullName;
        var first = Fixture(rootPath, "first", 4, ".txt");
        var levels = new List<string> { first };
        for (var depth = 2; depth <= 10; depth++)
            levels.Add(Fixture(levels[^1], $"level-{depth}", depth % 2 == 0 ? 1 : 11, ".txt"));
        var gate = new DelayedDirectoryRead(context.Directories, levels[1]);
        using var root = new DockFolderPanel(context with { Directories = gate }, attachToDesktop: false);
        root.Open(Request(rootPath, FolderOpenMode.Grid, anchor, 1));
        await UntilAsync(() => root.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 1 });
        var parentBounds = root.Bounds;
        root.Invoke(Entry(first, DockItemKind.Folder), keepOpen: false);
        await UntilAsync(() => root.VisibleSidePane?.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: > 0 });
        var side = root.VisibleSidePane!;
        var original = WindowsPanel(child: true);
        await UntilAsync(() => !original.IsOpeningAnimated);
        var sideBounds = side.Bounds ?? throw new InvalidOperationException("The first child must retain its frame during nested navigation.");
        int originalSlots = original.Viewport.ContainerCount;
        side.Invoke(Entry(levels[1], DockItemKind.Folder), keepOpen: false);
        await Task.Delay(300);
        Require(original.IsVisible && original.EmptyMessage.Length == 0 && original.Viewport.ContainerCount == originalSlots &&
            PanelNative.IsAtBounds(original.Handle, sideBounds) && side.Bounds == sideBounds && root.Bounds == parentBounds,
            "a slow nested read keeps the previous content and bounds through the progress delay");
        side.Escape();
        Require(side.Observe().Depth == 1 && original.IsVisible && original.IsHitTestVisible && side.Bounds == sideBounds,
            "escaping a pending nested read restores the same interactive surface");

        bool hasVisibleFrame = true;
        bool movedOldFrame = false;
        bool checkOldFrame = true;
        void TrackFrames(object? sender, EventArgs args)
        {
            hasVisibleFrame &= ChildWindows().Any(window => window.IsVisible && !IsCloaked(window.Handle));
            if (checkOldFrame && original.IsVisible)
                movedOldFrame |= !PanelNative.IsAtBounds(original.Handle, sideBounds) || original.EmptyMessage.Length != 0;
        }
        CompositionTarget.Rendering += TrackFrames;
        try
        {
            side.Invoke(Entry(levels[1], DockItemKind.Folder), keepOpen: false);
            gate.Release();
            await UntilAsync(() => !original.IsVisible && side.Observe() is { Depth: 2, Status: DirectoryBatchStatus.Completed });
            checkOldFrame = false;
            Require(root.Bounds == parentBounds && side.Bounds != sideBounds && !movedOldFrame,
                "the new level takes its final different size without resizing or emptying the old frame");
            for (int index = 2; index < levels.Count; index++)
            {
                side.Invoke(Entry(levels[index], DockItemKind.Folder), keepOpen: false);
                await UntilAsync(() => side.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: > 0 } state &&
                    state.Depth == index + 1 && ChildWindows().Count(window => window.IsVisible) == 1);
                Require(root.Bounds == parentBounds && root.VisibleSidePane == side && ChildWindows().Count() <= 2,
                    "navigating deeper keeps the parent fixed and reuses at most two side surfaces");
            }
            for (int depth = levels.Count - 1; depth >= 1; depth--)
            {
                root.Escape();
                await UntilAsync(() => side.Observe().Depth == depth && ChildWindows().Count(window => window.IsVisible) == 1);
                Require(root.Bounds == parentBounds, "back navigation leaves the parent stationary");
            }
            Require(hasVisibleFrame, "every observed compositor frame contains a visible and uncloaked side surface");
        }
        finally { CompositionTarget.Rendering -= TrackFrames; }
        root.HandlePointerDown(0);
        Require(!root.State.IsOpen && root.Observe().Depth == 0 && side.Observe().Depth == 0 &&
            ChildWindows().All(window => !window.IsVisible), "an outside click closes all surfaces and clears both histories");

        var edit = context.Configuration.BeginEdit();
        Require(context.Configuration.Preview(edit, edit.Configuration with { Behavior = edit.Configuration.Behavior with
            { AutoCloseHeldFoldersOnPointerLeave = true, FolderLeaveDelayMs = 2000 } }) == SettingsChangeStatus.Applied,
            "test short-panel navigation with leave-to-close enabled");
        var originalCursor = PanelNative.CursorPosition();
        try
        {
            root.Open(Request(rootPath, FolderOpenMode.Grid, anchor, 2));
            await UntilAsync(() => root.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 1 });
            var baseWindow = WindowsPanel();
            await UntilAsync(() => !baseWindow.IsOpeningAnimated);
            root.Invoke(Entry(first, DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => root.VisibleSidePane?.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: > 0 });
            await UntilAsync(() => !WindowsPanel(child: true).IsOpeningAnimated);
            var tall = side.Bounds ?? throw new InvalidOperationException("The tall child must remain visible before entering its shorter level.");
            var cursor = new ScreenPixelPoint((tall.Left + tall.Right) / 2, tall.Bottom - 12);
            Require(SetCursorPos(cursor.X, cursor.Y), "position the pointer near the lower edge of the tall panel");
            side.Invoke(Entry(levels[1], DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => side.Bounds is { } shorter && shorter.Bottom - shorter.Top < sideBounds.Bottom - sideBounds.Top &&
                ChildWindows().Count(window => window.IsVisible) == 1 && !WindowsPanel(child: true).IsOpeningAnimated);
            var now = Stopwatch.GetTimestamp();
            var delay = 3 * Stopwatch.Frequency;
            root.UpdateHeldPointer(cursor, 0, false, now);
            root.UpdateHeldPointer(cursor, 0, false, now + delay);
            Require(root.State.IsOpen, "a stationary pointer is not treated as leaving after the panel shrinks");
            var away = new ScreenPixelPoint(-30000, -30000);
            root.UpdateHeldPointer(away, 0, false, now + delay);
            root.UpdateHeldPointer(away, 0, false, now + 2 * delay);
            Require(!root.State.IsOpen, "actual pointer movement outside still starts the configured close delay");
        }
        finally
        {
            context.Configuration.CancelPreview(edit);
            if (originalCursor is { } point)
                SetCursorPos(point.X, point.Y);
        }
        Console.WriteLine("Nested transition preserves the previous frame, survives cancellation and returns through ten levels: PASS.");

        static IEnumerable<FolderPanelWindow> ChildWindows() => Application.Current.Windows.OfType<FolderPanelWindow>()
            .Where(window => window.Title == "泊屿 Dock 子文件夹");
    }

    private static async Task VerifyFolderOrderingAsync(FolderPanelContext context, string fixture, DockAnchor anchor)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "manual-order")).FullName;
        Directory.CreateDirectory(Path.Combine(directory, "z folder"));
        foreach (var name in new[] { "file10.txt", "file2.txt" })
            File.WriteAllText(Path.Combine(directory, name), name);
        var store = new ConfigurationStore(Path.Combine(fixture, "order-profile"));
        var session = new ConfigurationSession(store, await store.LoadAsync());
        using var panel = new DockFolderPanel(context with { Configuration = session }, attachToDesktop: false);
        panel.Open(Request(directory, FolderOpenMode.Grid, anchor, 1, DockFolderActivity.Held) with { ExplicitClick = true });
        await UntilAsync(() => panel.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 3 });
        var window = WindowsPanel();
        await UntilAsync(() => !window.IsOpeningAnimated);
        var bounds = panel.Bounds;
        var evidence = Environment.GetEnvironmentVariable("ISLEDOCK_FOLDER_ORDER_EVIDENCE");
        Require(Names(window, 3).SequenceEqual(["z folder", "file2.txt", "file10.txt"]), "automatic order groups folders and compares numbers naturally");
        var original = PanelNative.CursorPosition();
        try
        {
            await SelectOrderingMenuAsync("自定义顺序");
            await UntilAsync(() => !panel.State.IsMenuOpen && window.SortMode == FolderSortMode.Manual);
            Require(!window.Viewport.Arranging && Names(window, 3).SequenceEqual(["z folder", "file2.txt", "file10.txt"]),
                "selecting custom order switches the reading view without entering edit mode");
            var committed = session.Committed.FolderArrangements;
            await BeginArrangementAsync();
            await MoveFirstToLastAsync();
            Require(ReferenceEquals(session.Committed.FolderArrangements, committed), "dragging changes the displayed order without saving the draft");
            ActivateButton(ByName(window, "取消排列"));
            await UntilAsync(() => !window.Viewport.Arranging && Names(window, 3).SequenceEqual(["z folder", "file2.txt", "file10.txt"]));
            Require(ReferenceEquals(session.Committed.FolderArrangements, committed), "Cancel restores the previous arrangement without a write");

            await BeginArrangementAsync();
            await MoveFirstToLastAsync();
            File.WriteAllText(Path.Combine(directory, "aaa.txt"), "new");
            panel.NotifyDirectoryChanged(directory);
            await Task.Delay(300);
            Require(panel.Observe().Count == 3, "directory updates wait during manual editing");
            ActivateButton(ByName(window, "完成排列并保存"));
            await UntilAsync(() => !window.Viewport.Arranging && !panel.State.IsMenuOpen);
            Require(AutomationProperties.GetItemStatus(ByName(window, "排序与排列图标")) == "排序已保存" && panel.Bounds == bounds,
                "Done shows a saved confirmation and keeps the folder frame in place");
        }
        finally { if (original is { } point) SetCursorPos(point.X, point.Y); }

        await UntilAsync(() => panel.Observe().Count == 4);
        Require(Names(window, 4).SequenceEqual(["file2.txt", "file10.txt", "z folder", "aaa.txt"]), "new entries append without moving the saved manual ranks");
        File.Delete(Path.Combine(directory, "file2.txt"));
        await UntilAsync(() => panel.Observe().Count == 3);
        Require(Names(window, 3).SequenceEqual(["file10.txt", "z folder", "aaa.txt"]) && window.IsVisible,
            "a deletion compacts the manual list in its existing window");
        panel.Close(1);

        var disk = new ConfigurationSession(store, await store.LoadAsync());
        using var reopened = new DockFolderPanel(context with { Configuration = disk }, attachToDesktop: false);
        reopened.Open(Request(directory, FolderOpenMode.Grid, anchor, 1));
        await UntilAsync(() => reopened.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 3 });
        Require(Names(WindowsPanel(), 3).SequenceEqual(["file10.txt", "z folder", "aaa.txt"]), "the manual order reloads from disk");
        reopened.Close(1);
        Console.WriteLine("Compact menu, draft drag, Cancel, Done, appended files, deletion and persisted order: PASS.");

        async Task SelectOrderingMenuAsync(string option)
        {
            ActivateButton(ByName(window, "排序与排列图标"));
            var popup = ((Grid)window.Viewport.Parent).Children.OfType<Popup>().Single(item => item.Placement == PlacementMode.Custom);
            await UntilAsync(() => popup.IsOpen && popup.Child is FrameworkElement { ActualHeight: > 0 });
            var menu = (FrameworkElement)popup.Child;
            Require(menu.ActualHeight <= 135 && menu.ActualWidth <= 165 && panel.Bounds == bounds,
                "sorting uses a compact popup and leaves the list beneath it laid out");
            if (evidence is not null && bounds is { } frame)
            {
                var start = menu.PointToScreen(new Point());
                var end = menu.PointToScreen(new Point(menu.ActualWidth, menu.ActualHeight));
                var menuBounds = new ScreenPixelRect((int)Math.Round(start.X), (int)Math.Round(start.Y),
                    (int)Math.Round(end.X), (int)Math.Round(end.Y));
                RenderPanelLayers(Path.Combine(evidence, "folder-order-menu.png"), DockTheme.Light, (window, frame), (menu, menuBounds));
            }
            ActivateButton(ByName(menu, option));
        }

        async Task BeginArrangementAsync()
        {
            await SelectOrderingMenuAsync("编辑顺序");
            await UntilAsync(() => window.Viewport.Arranging && panel.State.IsMenuOpen);
            Require(Visuals(window).OfType<TextBlock>().Any(label => label.IsVisible && label.Text == "正在排列"),
                "manual editing has a visible status and suspends hover switching");
            if (evidence is not null && bounds is { } editingFrame)
                RenderPanelLayers(Path.Combine(evidence, "folder-order-edit.png"), DockTheme.Light, (window, editingFrame));
        }

        async Task MoveFirstToLastAsync()
        {
            var from = await WaitForInputTileAsync(window, 0);
            var to = await WaitForInputTileAsync(window, 2);
            await PressAsync(from, window.Handle);
            try
            {
                Require(SetCursorPos(to.X + 5, to.Y), "move a tile after the last item");
                await Task.Delay(30);
            }
            finally { MouseEvent(0x0004, 0, 0, 0, 0); }
            await UntilAsync(() => Names(window, 3).SequenceEqual(["file2.txt", "file10.txt", "z folder"]));
        }

        static void ActivateButton(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        static Button ByName(DependencyObject parent, string name) => Visuals(parent).OfType<Button>()
            .Single(button => button.IsVisible && AutomationProperties.GetName(button) == name);

        static IEnumerable<DependencyObject> Visuals(DependencyObject parent)
        {
            for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                yield return child;
                foreach (var descendant in Visuals(child))
                    yield return descendant;
            }
        }

        static IEnumerable<string?> Names(FolderPanelWindow panel, int length) => Enumerable.Range(0, length)
            .Select(index => panel.Viewport.EntryAt(index)?.DisplayName);
    }

    private static async Task VerifyNavigationInputAsync(FolderPanelContext context, string fixture, DockAnchor anchor,
        ScreenPixelRect area, double scale)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "navigation-input")).FullName;
        var first = Directory.CreateDirectory(Path.Combine(directory, "A child")).FullName;
        var second = Fixture(directory, "B sibling", 1, ".txt");
        var firstId = ShellIdentity.FromPath(first).StableId;
        var secondId = ShellIdentity.FromPath(second).StableId;
        var nested = Directory.CreateDirectory(Path.Combine(first, "nested")).FullName;
        Fixture(nested, "deeper", 1, ".txt");
        using var panel = new DockFolderPanel(context, attachToDesktop: false);
        var outside = new Window
        {
            Left = (area.Left + 24) / scale, Top = (area.Top + 24) / scale,
            Width = 128, Height = 96, Background = Brushes.White, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
            WindowStartupLocation = WindowStartupLocation.Manual, WindowStyle = WindowStyle.None
        };
        var originalCursor = PanelNative.CursorPosition();
        var activatedBeforeClose = false;
        outside.Activated += (_, _) => activatedBeforeClose |= panel.State.IsOpen;
        try
        {
            var outsideHandle = new WindowInteropHelper(outside).EnsureHandle();
            HwndSource.FromHwnd(outsideHandle)!.AddHook(IgnoreMouseActivation);
            outside.Show();
            PanelNative.SetNoActivate(outsideHandle, true);
            panel.Open(Request(directory, FolderOpenMode.List, anchor, 1, DockFolderActivity.Held) with { ExplicitClick = true });
            await UntilAsync(() => panel.Observe() is { Status: DirectoryBatchStatus.Completed, Containers: 2 });
            var root = WindowsPanel();
            await UntilAsync(() => Application.Current.Windows.OfType<FolderPanelWindow>()
                .Any(window => window.Title == "泊屿 Dock 子文件夹" && window.Handle != 0));
            var child = Application.Current.Windows.OfType<FolderPanelWindow>().Single(window => window.Title == "泊屿 Dock 子文件夹");
            Require(child.Handle != 0 && !child.IsVisible, "the side window is prepared on idle while the parent stays visible");
            var firstTile = await WaitForInputTileAsync(root, 0);
            var secondTile = await WaitForInputTileAsync(root, 1);
            var rootBounds = panel.Bounds;

            FolderPanelWindow? switchedChild = null;
            var switchingChild = false;
            var frames = new List<Matrix>();
            void RecordFrame(object? sender, EventArgs e)
            {
                if (switchingChild)
                    switchedChild ??= Application.Current.Windows.OfType<FolderPanelWindow>()
                        .SingleOrDefault(candidate => candidate != child && candidate.IsVisible && candidate.Title == child.Title);
                var measured = switchingChild ? switchedChild : child;
                if (measured is { IsVisible: true, IsOpeningAnimated: true })
                    frames.Add(((UIElement)VisualTreeHelper.GetChild((Visual)measured.Content, 0)).RenderTransform.Value);
            }
            CompositionTarget.Rendering += RecordFrame;
            try
            {
                var openedAt = await ClickAsync(firstTile, root.Handle);
                await UntilAsync(() => panel.VisibleSidePane?.Observe() is { DirectoryId: { } active, Containers: 1 } &&
                    active == firstId && child.IsVisible);
                Console.WriteLine($"Side slots ready after {Stopwatch.GetElapsedTime(openedAt).TotalMilliseconds:F0} ms from click.");
                await WaitForInputTileAsync(child, 0);
            }
            finally { CompositionTarget.Rendering -= RecordFrame; }
            var side = panel.VisibleSidePane!;
            if (SystemParameters.ClientAreaAnimation)
            {
                var width = ((FrameworkElement)child.Content).ActualWidth;
                var sideOnRight = side.Bounds!.Value.Left >= rootBounds!.Value.Right;
                Require(frames.Select(frame => frame.M11).Distinct().Count() >= 3 && frames[0].M11 < .5 &&
                    frames.All(frame => Math.Abs(sideOnRight ? frame.OffsetX : frame.OffsetX + frame.M11 * width - width) < 1),
                    "the side reveal expands across multiple frames from the parent-facing edge");
            }

            frames.Clear();
            switchingChild = true;
            CompositionTarget.Rendering += RecordFrame;
            try
            {
                await ClickAsync(secondTile, root.Handle);
                await UntilAsync(() => side.Observe() is { DirectoryId: { } active, Status: DirectoryBatchStatus.Completed } && active == secondId);
                await UntilAsync(() => !child.IsVisible);
                switchedChild ??= WindowsPanel(child: true);
                await UntilAsync(() => !switchedChild.IsOpeningAnimated);
            }
            finally { CompositionTarget.Rendering -= RecordFrame; }
            child = switchedChild;
            Require(panel.VisibleSidePane == side && child.IsVisible && panel.Bounds == rootBounds,
                "clicking a sibling replaces the child surface and leaves the parent visible");
            if (SystemParameters.ClientAreaAnimation)
                Require(frames.Select(frame => frame.M11).Distinct().Count() >= 3 && frames[0].M11 is >= .8 and < .95,
                    "clicking a sibling animates the new child surface");
            await ClickAsync(secondTile, root.Handle);
            await UntilAsync(() => panel.VisibleSidePane is null);
            Require(panel.State.IsOpen && root.IsVisible && !child.IsVisible && panel.Bounds == rootBounds,
                "clicking the expanded folder again closes only its side window");

            await ClickAsync(firstTile, root.Handle);
            await UntilAsync(() => panel.VisibleSidePane?.Observe().Status == DirectoryBatchStatus.Completed);
            var blank = new Point(root.Viewport.ActualWidth / 2, 2);
            Require(!FolderViewport.IsFolderTileInput(root.Viewport.InputHitTest(blank)), "the parent click is between list items");
            var blankScreen = root.Viewport.PointToScreen(blank);
            await PressAsync(new((int)Math.Round(blankScreen.X), (int)Math.Round(blankScreen.Y)), root.Handle);
            try { await UntilAsync(() => panel.VisibleSidePane is null); }
            finally { MouseEvent(0x0004, 0, 0, 0, 0); }
            Require(panel.State.IsOpen && root.IsVisible && !child.IsVisible,
                "pressing blank space in the parent closes the child before mouse release");

            await ClickAsync(firstTile, root.Handle);
            await UntilAsync(() => panel.VisibleSidePane?.Observe().Status == DirectoryBatchStatus.Completed);
            for (var depth = 2; depth <= 3; depth++)
            {
                child = WindowsPanel(child: true);
                var tile = await WaitForInputTileAsync(child, 0);
                await ClickAsync(tile, child.Handle);
                var expectedDepth = depth;
                await UntilAsync(() => !child.IsVisible && side.Observe().Depth == expectedDepth &&
                    side.Observe().Status == DirectoryBatchStatus.Completed);
            }
            child = WindowsPanel(child: true);

            var outsideScreen = outside.PointToScreen(new Point(32, 32));
            var outsidePoint = new ScreenPixelPoint((int)Math.Round(outsideScreen.X), (int)Math.Round(outsideScreen.Y));
            var pressedAt = await PressAsync(outsidePoint, outsideHandle);
            try
            {
                await UntilAsync(() => !panel.State.IsOpen);
                Require(!root.IsVisible && !child.IsVisible && side.Observe().Depth == 0,
                    "the outside mouse-down clears the root and all child levels");
                Require(!activatedBeforeClose, "the outside target did not take focus before the panels closed");
                Require(PanelNative.IsPointerButtonDown(), "the windows closed before mouse release");
                Console.WriteLine($"Outside mouse-down closed all three child levels and the root within {Stopwatch.GetElapsedTime(pressedAt).TotalMilliseconds:F0} ms.");
            }
            finally { MouseEvent(0x0004, 0, 0, 0, 0); }
        }
        finally
        {
            outside.Close();
            if (originalCursor is { } cursor)
                SetCursorPos(cursor.X, cursor.Y);
        }
        Console.WriteLine("Native mouse navigation, sibling switching, and ancestor dismissal: PASS.");
    }

    private static nint IgnoreMouseActivation(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int mouseActivate = 0x0021;
        const int noActivate = 3;
        handled = message == mouseActivate;
        return handled ? noActivate : 0;
    }

    private static async Task<ScreenPixelPoint> WaitForInputTileAsync(FolderPanelWindow window, int index)
    {
        await UntilAsync(() => window.IsVisible && !window.IsOpeningAnimated && window.Viewport.MenuPointFor(index) is { } point &&
            PanelNative.IsInputFor(PanelNative.HitWindow(point), window.Handle));
        return window.Viewport.MenuPointFor(index)!.Value;
    }

    private static async Task<long> ClickAsync(ScreenPixelPoint point, nint expectedWindow)
    {
        await PressAsync(point, expectedWindow);
        try
        {
            await Task.Delay(30);
            return Stopwatch.GetTimestamp();
        }
        finally { MouseEvent(0x0004, 0, 0, 0, 0); }
    }

    private static async Task<long> PressAsync(ScreenPixelPoint point, nint expectedWindow)
    {
        Require(SetCursorPos(point.X, point.Y), "the test can move the pointer on the interactive desktop");
        await Task.Delay(30);
        var hit = PanelNative.HitWindow(point);
        Require(PanelNative.IsInputFor(hit, expectedWindow),
            $"native click at {point} reaches {expectedWindow:X}, hit {hit:X}");
        var pressedAt = Stopwatch.GetTimestamp();
        MouseEvent(0x0002, 0, 0, 0, 0);
        return pressedAt;
    }

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll", EntryPoint = "mouse_event")]
    private static extern void MouseEvent(uint flags, uint x, uint y, uint data, nuint extra);

    private static async Task VerifyPointerTargetsAsync(FolderPanelContext context, string fixture, DockAnchor anchor)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "pointer-root")).FullName;
        var childDirectory = Fixture(directory, "child", 1, ".txt");
        var owner = new Window();
        var ownerHandle = new WindowInteropHelper(owner).EnsureHandle();
        try
        {
            using var panel = new DockFolderPanel(context, attachToDesktop: false);
            panel.Open(Request(directory, FolderOpenMode.Grid, anchor, 1) with { OwnerHwnd = ownerHandle });
            await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
            var parentWindow = WindowsPanel();
            panel.Invoke(Entry(childDirectory, DockItemKind.Folder), keepOpen: false);
            var side = panel.VisibleSidePane!;
            await UntilAsync(() => side.Observe().Status == DirectoryBatchStatus.Completed);
            var childWindow = WindowsPanel(child: true);
            await UntilAsync(() => childWindow.Viewport.MenuPointFor(0) is not null);
            var item = childWindow.Viewport.EntryAt(0)!;
            var point = childWindow.Viewport.MenuPointFor(0)!.Value;
            await side.OpenMenuAsync(item, point);
            Require(panel.State.IsMenuOpen, "child menu opens");
            panel.HandlePointerDown(childWindow.Handle);
            Require(panel.State.IsMenuOpen && panel.State.IsOpen, "input on the child stays available to its menu");
            var inside = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };
            parentWindow.RaiseEvent(inside);
            Require(inside.Handled && !panel.State.IsMenuOpen && panel.VisibleSidePane == side,
                "clicking in the other pane dismisses only the menu and consumes the input");
            await side.OpenMenuAsync(item, point);
            panel.HandlePointerDown(ownerHandle);
            Require(!panel.State.IsMenuOpen && panel.State.IsOpen && panel.VisibleSidePane == side,
                "clicking the Dock clears its menu guard and leaves the panel state for icon switching");
            await side.OpenMenuAsync(item, point);
            panel.HandlePointerDown(0);
            Require(!panel.State.IsOpen && !panel.State.IsMenuOpen && !parentWindow.IsVisible && !childWindow.IsVisible,
                "an outside click closes the menu and both panes regardless of focus");

            var pendingMenu = new PendingMenu();
            using var pendingPanel = new DockFolderPanel(context with { Menus = pendingMenu }, attachToDesktop: false);
            pendingPanel.Open(Request(directory, FolderOpenMode.Grid, anchor, 1));
            var opening = pendingPanel.OpenMenuAsync(Entry(childDirectory, DockItemKind.Folder), point);
            Require(pendingPanel.State.IsMenuOpen, "the pending native menu holds a session");
            pendingPanel.HandlePointerDown(0);
            await opening;
            Require(!pendingPanel.State.IsOpen && !pendingPanel.State.IsMenuOpen, "the outside click also cancels a pending menu");
        }
        finally { owner.Close(); }
        Console.WriteLine("Parent/child, Dock, outside and transitioning menu click routing: PASS.");
    }

    private static async Task VerifyHeldLeaveAndMenuAsync(FolderPanelContext context, string fixture, DockAnchor anchor)
    {
        var folder = Directory.CreateDirectory(Path.Combine(fixture, "held-pointer")).FullName;
        var child = Fixture(folder, "child", 1, ".txt");
        var commands = new PendingShellCommands();
        using var panel = new DockFolderPanel(context with { Commands = commands }, attachToDesktop: false);
        var owner = new Window();
        var ownerHandle = new WindowInteropHelper(owner).EnsureHandle();
        var edit = context.Configuration.BeginEdit();
        try
        {
            panel.Open(Request(folder, FolderOpenMode.Grid, anchor, 1, DockFolderActivity.Held) with { OwnerHwnd = ownerHandle });
            await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
            panel.Invoke(Entry(child, DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => panel.VisibleSidePane?.Observe().Status == DirectoryBatchStatus.Completed);
            var rootWindow = WindowsPanel();
            var sideWindow = WindowsPanel(child: true);
            var side = panel.VisibleSidePane!;
            var entry = sideWindow.Viewport.EntryAt(0)!;
            var menuPoint = sideWindow.Viewport.MenuPointFor(0)!.Value;
            var outside = new ScreenPixelPoint(-32000, -32000);
            long step = Stopwatch.Frequency;
            panel.UpdateHeldPointer(outside, 0, false, 0);
            panel.UpdateHeldPointer(outside, 0, false, step);
            Require(panel.State.IsOpen, "held leave is disabled by default");

            var behavior = edit.Configuration.Behavior with { AutoCloseHeldFoldersOnPointerLeave = true, FolderLeaveDelayMs = 700 };
            Require(context.Configuration.Preview(edit, edit.Configuration with { Behavior = behavior }) == SettingsChangeStatus.Applied,
                "enable leave-close for held panels");
            await side.OpenMenuAsync(entry, menuPoint);
            var popup = FileMenuPopup(sideWindow);
            var rows = ((StackPanel)((Border)popup.Child).Child).Children.OfType<Button>().Select(AutomationProperties.GetName);
            Require(rows.SequenceEqual(["打开", "打开文件所在位置", "属性", "显示更多选项"]),
                "file menu orders applicable commands with the native menu last");
            await UntilAsync(() => PresentationSource.FromVisual(popup.Child) is HwndSource);
            var menuTarget = ((HwndSource)PresentationSource.FromVisual(popup.Child)).Handle;
            panel.HandlePointerDown(menuTarget);
            Require(panel.State.IsMenuOpen, "the file menu's own popup HWND can receive input");

            var extended = side.RunFileCommandAsync(FolderFileCommand.MoreOptions);
            await UntilAsync(() => commands.MenuRequest is not null);
            Require(panel.State.IsMenuOpen && commands.MenuRequest is { } shell && shell.Source == entry.Source && shell.Position == menuPoint,
                "opening the native menu retains the shell source and keeps the group menu active");
            panel.UpdateHeldPointer(outside, 0, false, 2 * step);
            panel.UpdateHeldPointer(outside, 0, false, 3 * step);
            Require(panel.State.IsOpen, "a native menu suspends held leave-close");
            side.Escape();
            await extended;
            Require(panel.State.IsOpen && !panel.State.IsMenuOpen, "canceling the native menu resumes folder interaction");

            panel.UpdateHeldPointer(outside, 0, false, 4 * step);
            panel.UpdateHeldPointer(outside, rootWindow.Handle, false, 4 * step + step / 2);
            panel.UpdateHeldPointer(outside, sideWindow.Handle, false, 5 * step);
            panel.UpdateHeldPointer(outside, ownerHandle, false, 6 * step);
            var rootBounds = panel.Bounds!.Value;
            var sideBounds = side.Bounds!.Value;
            var gap = new ScreenPixelPoint(sideBounds.Left >= rootBounds.Right ? rootBounds.Right : sideBounds.Right,
                (Math.Max(rootBounds.Top, sideBounds.Top) + Math.Min(rootBounds.Bottom, sideBounds.Bottom)) / 2);
            panel.UpdateHeldPointer(outside, 0, false, 7 * step);
            panel.UpdateHeldPointer(gap, 0, false, 8 * step);
            panel.UpdateHeldPointer(outside, 0, true, 9 * step);
            panel.UpdateHeldPointer(outside, 0, true, 10 * step);
            Require(panel.State.IsOpen, "Dock, both panes, their gap and a button gesture prevent leave-close");
            panel.UpdateHeldPointer(outside, 0, false, 11 * step);
            panel.UpdateHeldPointer(outside, 0, false, 11 * step + step / 2);
            Require(panel.State.IsOpen, "the configured leave delay allows the pointer to return");
            panel.UpdateHeldPointer(outside, 0, false, 12 * step);
            Require(!panel.State.IsOpen && !rootWindow.IsVisible && !sideWindow.IsVisible, "leaving the group closes both panes once");
        }
        finally
        {
            context.Configuration.CancelPreview(edit);
            owner.Close();
        }
        Console.WriteLine("Ordered popup menu, native handoff, held leave guards and shared close delay: PASS.");
    }

    private static async Task VerifyLoopAsync(DockFolderPanel navigation, string ancestor, string current)
    {
        var loop = Path.Combine(current, "Sample directory alias");
        try { Directory.CreateSymbolicLink(loop, ancestor); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (!await CreateJunctionAsync(loop, ancestor))
            {
                Console.WriteLine("Directory alias check skipped because this volume cannot create the fixture.");
                return;
            }
        }
        try
        {
            navigation.Invoke(Entry(loop, DockItemKind.Folder), keepOpen: false);
            await UntilAsync(() => navigation.Observe() is { Depth: 9, Notice: not null });
            Console.WriteLine("An on-disk directory alias to an ancestor returns safely: PASS.");
        }
        finally { Directory.Delete(loop); }
    }

    private static async Task<bool> CreateJunctionAsync(string alias, string ancestor)
    {
        var command = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe"),
            Arguments = "/d /c mklink /J \"%QINGZHOU_PANEL_ALIAS%\" \"%QINGZHOU_PANEL_ANCESTOR%\"",
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        command.Environment["QINGZHOU_PANEL_ALIAS"] = alias;
        command.Environment["QINGZHOU_PANEL_ANCESTOR"] = ancestor;
        using var process = Process.Start(command)!;
        await process.WaitForExitAsync();
        return process.ExitCode == 0;
    }

    private static async Task VerifyProductionLaunchAndMenuAsync(DockFolderPanel panel, string fixture, DockAnchor anchor, long generation)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "shell-source")).FullName;
        var shortcut = Path.Combine(directory, "示例 应用.lnk");
        var marker = Path.Combine(fixture, "launch-result.txt");
        WriteShortcut(shortcut, Environment.ProcessPath!, $"--mark \"{marker}\"");
        panel.Open(Request(directory, FolderOpenMode.Grid, anchor, generation));
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
        var entry = Entry(shortcut, DockItemKind.Shortcut);
        var window = WindowsPanel();
        await UntilAsync(() => window.Viewport.MenuPointFor(0) is not null);
        var point = window.Viewport.MenuPointFor(0)!.Value;
        await panel.OpenMenuAsync(entry, point);
        Require(window.Viewport.LabelAt(0)?.Title == "示例 应用" && panel.State.IsOpen && panel.State.IsMenuOpen,
            "the lightweight menu opens on a shortcut whose label hides the extension");
        panel.Escape();
        Require(panel.State.IsOpen && !panel.State.IsMenuOpen && panel.Observe().Selection == entry.Source.StableId,
            "Esc closes the lightweight menu and restores the same source item");
        await panel.OpenMenuAsync(entry, point);
        await panel.RunFileCommandAsync(FolderFileCommand.Open);
        await UntilAsync(() => File.Exists(marker));
        Require(File.ReadAllText(marker) == "launched", "real Shell launch resolves the source shortcut");
        Console.WriteLine("Lightweight file menu, source-preserving Escape and real Shell Open: PASS.");
    }

    private static async Task VerifyMenuFileActionsAsync(DockFolderPanel panel, string fixture, DockAnchor anchor)
    {
        var directory = Directory.CreateDirectory(Path.Combine(fixture, "actions-source")).FullName;
        var target = Path.Combine(fixture, "target.txt");
        var shortcut = Path.Combine(directory, "菜单项目.lnk");
        File.WriteAllText(target, "Keep target");
        WriteShortcut(shortcut, target);
        var entry = Entry(shortcut, DockItemKind.Shortcut);
        panel.Open(Request(directory, FolderOpenMode.Grid, anchor, 1));
        await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed);
        var window = WindowsPanel();
        await UntilAsync(() => window.Viewport.MenuPointFor(0) is not null);
        var menuPoint = window.Viewport.MenuPointFor(0)!.Value;

        if (Clipboard.GetDataObject()?.GetFormats().Length is null or 0)
        {
            try
            {
                await panel.OpenMenuAsync(entry, menuPoint);
                await panel.RunFileCommandAsync(FolderFileCommand.Copy);
                Require(Clipboard.GetFileDropList().Cast<string>().SequenceEqual([shortcut]), "Copy exposes the shortcut source as a pasteable file");
                await panel.OpenMenuAsync(entry, menuPoint);
                await panel.RunFileCommandAsync(FolderFileCommand.Cut);
                Require(Clipboard.GetFileDropList().Cast<string>().SequenceEqual([shortcut]) && File.Exists(shortcut),
                    "Cut exposes the shortcut source and leaves it on disk until paste");
                Console.WriteLine("Real Shell Copy and Cut, file drop contains the source shortcut: PASS.");
            }
            finally
            {
                if (Clipboard.GetFileDropList().Cast<string>().SequenceEqual([shortcut]))
                    Clipboard.Clear();
            }
        }
        else Console.WriteLine("Clipboard checks skipped because Windows already has clipboard contents.");

        await panel.OpenMenuAsync(entry, menuPoint);
        var originalBounds = panel.Bounds!.Value;
        var changedFrame = false;
        void RecordFrame(object? sender, EventArgs args) => changedFrame |= !window.IsVisible || window.IsOpeningAnimated ||
            !PanelNative.IsAtBounds(window.Handle, originalBounds);
        await UntilAsync(() => !window.IsOpeningAnimated);
        CompositionTarget.Rendering += RecordFrame;
        try
        {
            await panel.RunFileCommandAsync(FolderFileCommand.Recycle);
            await UntilAsync(() => panel.Observe().Status == DirectoryBatchStatus.Completed && panel.Observe().Count == 0);
        }
        finally { CompositionTarget.Rendering -= RecordFrame; }
        Require(!File.Exists(shortcut) && File.Exists(target), "Recycle removes only the source shortcut and refreshes the panel");
        Require(!changedFrame && window.IsVisible && panel.Bounds == originalBounds && window.EmptyMessage == "此文件夹为空",
            "deleting the final entry keeps the visible HWND and bounds while committing the empty state");
        Console.WriteLine("Real Shell Recycle and source refresh: PASS.");
    }

    private static void WriteShortcut(string shortcut, string target, string arguments = "")
    {
        var shellType = Type.GetTypeFromProgID("WScript.Shell", throwOnError: true)!;
        dynamic shell = Activator.CreateInstance(shellType)!;
        dynamic link = shell.CreateShortcut(shortcut);
        try
        {
            link.TargetPath = target;
            link.Arguments = arguments;
            link.Save();
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
            Marshal.FinalReleaseComObject(shell);
        }
    }

    private static void CheckPlacement()
    {
        foreach (var scale in new[] { 1.0, 1.5 })
        {
            var work = new ScreenPixelRect(-340, 58, 140, 638);
            var upperLeft = new DockAnchor(Guid.Empty, new(-330, 66, -280, 104), DockEdge.Top);
            var placement = FolderPanelPlacement.Calculate(upperLeft, work, scale, 10000, list: false);
            Require(placement.Bounds.Left >= work.Left && placement.Bounds.Right <= work.Right &&
                placement.Bounds.Top >= upperLeft.Bounds.Bottom && placement.Bounds.Bottom <= work.Bottom && placement.Columns >= 1 &&
                placement.RevealFrom == DockEdge.Top,
                "100%/150% narrow work area clamps the popup");
            var wrongSide = new DockAnchor(Guid.Empty, new(-330, 66, -280, 104), DockEdge.Bottom);
            var flipped = FolderPanelPlacement.Calculate(wrongSide, work, scale, 20, list: false);
            Require(flipped.Bounds.Top >= wrongSide.Bounds.Bottom && flipped.RevealFrom == DockEdge.Top,
                "reverse placement and reveal direction when the preferred side has insufficient room");
            foreach (var (setting, expected) in new (double, double)[] { (-5, 0), (0, 0), (4, 4), (24, 24), (50, 24), (double.NaN, 4) })
            {
                var gap = FolderPanelPlacement.Calculate(upperLeft, work, scale, 1, list: false, dockGap: setting);
                Require(gap.Bounds.Top - upperLeft.Bounds.Bottom == (int)Math.Round(expected * scale),
                    "top-level gap clamps and scales from DIP to screen pixels");
            }
        }

        var wide = new ScreenPixelRect(0, 0, 1400, 900);
        var nearLeft = new DockAnchor(Guid.Empty, new(30, 300, 400, 600), DockEdge.Left);
        var nearRight = nearLeft with { Bounds = new(1020, 300, 1370, 600) };
        var rightPane = FolderPanelPlacement.Calculate(nearLeft, wide, 1, 12, list: false, sidePane: true);
        var leftPane = FolderPanelPlacement.Calculate(nearRight, wide, 1, 12, list: false, sidePane: true);
        Require(rightPane.Bounds.Left > nearLeft.Bounds.Right && rightPane.RevealFrom == DockEdge.Left,
            "side pane opens to the right when wide enough");
        Require(leftPane.Bounds.Right < nearRight.Bounds.Left && leftPane.RevealFrom == DockEdge.Right,
            "side pane flips left near the right edge");
        var leftHasMoreRoom = nearLeft with { Bounds = new(625, 300, 990, 600) };
        foreach (var count in new[] { 1, 2, 30 })
        {
            var side = FolderPanelPlacement.Calculate(leftHasMoreRoom, wide, 1, count, list: false, sidePane: true);
            Require(side.Bounds.Right < leftHasMoreRoom.Bounds.Left, "side pane keeps the roomier side as content changes");
        }
        var childDefault = FolderPanelPlacement.Calculate(nearLeft, wide, 1, 12, list: false, sidePane: true);
        Require(childDefault == FolderPanelPlacement.Calculate(nearLeft, wide, 1, 12, list: false, sidePane: true, dockGap: 24),
            "the top-level Dock gap leaves submenu spacing alone");
        var tightWork = new ScreenPixelRect(0, 0, 600, 300);
        var tightAnchor = new DockAnchor(Guid.Empty, new(200, 38, 250, 158), DockEdge.Top);
        var tight = FolderPanelPlacement.Calculate(tightAnchor, tightWork, 1, 0, list: false, dockGap: 24);
        Require(tight.Bounds.Top >= tightAnchor.Bounds.Bottom && tight.Bounds.Bottom <= tightWork.Bottom &&
            tight.Bounds.Top < tightAnchor.Bounds.Bottom + 24, "the gap yields to available space at a work-area boundary");
        var narrow = new ScreenPixelRect(0, 0, 440, 820);
        var centered = nearLeft with { Bounds = new(48, 440, 392, 710) };
        Require(!FolderPanelPlacement.CanOpenBeside(centered.Bounds, narrow, 1), "narrow view requests in-place navigation");
        var vertical = FolderPanelPlacement.Calculate(centered, narrow, 1, 12, list: false, sidePane: true).Bounds;
        Require(!Overlap(centered.Bounds, vertical) && vertical.Left >= narrow.Left && vertical.Right <= narrow.Right &&
            vertical.Top >= narrow.Top && vertical.Bottom <= narrow.Bottom, "narrow view uses a bounded adjacent fallback");
    }

    private static bool Overlap(ScreenPixelRect a, ScreenPixelRect b) => a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    private static string Fixture(string root, string label, int count, string extension)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, label)).FullName;
        for (var index = 0; index < count; index++)
            File.WriteAllText(Path.Combine(directory, $"Sample {index:D5}{extension}"), "Sample");
        return directory;
    }

    private static string CatalogueFixture(string root, string label)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, label)).FullName;
        using var catalogue = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "directory-samples.json")));
        var notepad = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "notepad.exe");
        foreach (var element in catalogue.RootElement.GetProperty("directories").GetProperty(label).EnumerateArray())
        {
            var path = Path.Combine(directory, element.GetString()!);
            switch (Path.GetExtension(path))
            {
                case ".lnk": WriteShortcut(path, notepad); break;
                case ".url": File.WriteAllText(path, "[InternetShortcut]\r\nURL=https://example.invalid/\r\n"); break;
                default: File.WriteAllText(path, "Sample"); break;
            }
        }
        return directory;
    }

    private static DockFolderRequest Request(string directory, FolderOpenMode mode, DockAnchor anchor, long generation,
        DockFolderActivity activity = DockFolderActivity.Preview)
    {
        var id = Guid.NewGuid();
        var item = new DockItem(id, Path.GetFileName(directory), DockItemKind.Folder, new(DockSourceKind.FileSystem, directory),
            new(DockLaunchKind.ShellItem), FolderOpenMode: mode);
        return new(item, anchor with { ItemId = id }, activity, generation, 0);
    }

    private static DirectoryEntry Entry(string source, DockItemKind kind) => new(ShellIdentity.FromPath(source), Path.GetFileName(source), kind, new(DockLaunchKind.ShellItem));

    private static FolderPanelWindow WindowsPanel(bool child = false) => Application.Current.Windows.OfType<FolderPanelWindow>()
        .Single(window => window.IsVisible && window.Title == (child ? "泊屿 Dock 子文件夹" : "泊屿 Dock 文件夹"));

    private static Popup FileMenuPopup(FolderPanelWindow window) =>
        ((Grid)window.Viewport.Parent).Children.OfType<Popup>().Single(popup => popup.Placement == PlacementMode.RelativePoint);

    private static async Task UntilAsync(Func<bool> predicate)
    {
        var timeout = Stopwatch.StartNew();
        while (!predicate())
        {
            Require(timeout.Elapsed < TimeSpan.FromSeconds(10), "timed out waiting for panel state");
            await Task.Delay(10);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWindowPosition
    {
        public nint Window, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    private static bool IsNativeTopmost(nint window) => (GetWindowLong(window, -20) & 0x00000008) != 0;

    private static bool IsCloaked(nint window) => DwmGetWindowAttribute(window, 14, out var cloaked, sizeof(int)) == 0 && cloaked != 0;

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(nint window, int attribute, out int value, int size);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint window, int index);

    private sealed class PendingMenu : IShellMenuService
    {
        private readonly TaskCompletionSource<ShellMenuResult> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ShellSourceIdentity? Source { get; private set; }
        public Task<ShellMenuResult> OpenAsync(ShellMenuRequest request, CancellationToken cancellationToken = default)
        {
            Source = request.Source;
            return result.Task;
        }
        public Task CloseAsync(long generation)
        {
            result.TrySetResult(new(generation, ShellMenuStatus.Canceled));
            return Task.CompletedTask;
        }
    }

    private sealed class PendingShellCommands : IDockShellCommands
    {
        public ShellMenuRequest? MenuRequest { get; private set; }
        public bool CanLocate(ShellSourceIdentity source) => true;
        public bool CanRunAs(ShellSourceIdentity source, DockItemKind kind) => kind == DockItemKind.Application;
        public bool CanShowMoreOptions(ShellSourceIdentity source) => true;
        public Task<LaunchResult> LocateAsync(LaunchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LaunchResult(request.Generation, ShellLaunchStatus.Dispatched));
        public Task<LaunchResult> RunAsAsync(LaunchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LaunchResult(request.Generation, ShellLaunchStatus.Dispatched));

        public async Task<ShellMenuResult> ShowMoreOptionsAsync(ShellMenuRequest request, CancellationToken cancellationToken = default)
        {
            MenuRequest = request;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new(request.Generation, ShellMenuStatus.Canceled);
        }
    }

    private sealed class ReversedBatches(DirectoryEntry first, DirectoryEntry second) : IDirectoryService
    {
        private readonly TaskCompletionSource next = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void NextBatch() => next.SetResult();
        public void Complete() => completed.SetResult();

        public async IAsyncEnumerable<DirectoryBatch> ReadAsync(DirectoryRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            yield return new(request.Generation, DirectoryBatchStatus.Items, [first]);
            await next.Task.WaitAsync(cancellationToken);
            yield return new(request.Generation, DirectoryBatchStatus.Items, [second]);
            await completed.Task.WaitAsync(cancellationToken);
            yield return new(request.Generation, DirectoryBatchStatus.Completed, []);
        }
    }

    private sealed class DeferredEmptyDirectory : IDirectoryService
    {
        private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Reads { get; private set; }

        public void Complete() => completed.SetResult();

        public async IAsyncEnumerable<DirectoryBatch> ReadAsync(DirectoryRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Reads++;
            await completed.Task.WaitAsync(cancellationToken);
            yield return new(request.Generation, DirectoryBatchStatus.Completed, []);
        }
    }

    private sealed class DelayedDirectoryRead(IDirectoryService inner, string delayedPath) : IDirectoryService
    {
        private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => gate.SetResult();

        public async IAsyncEnumerable<DirectoryBatch> ReadAsync(DirectoryRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (request.Directory.FileSystemPath == delayedPath)
                await gate.Task.WaitAsync(cancellationToken);
            await foreach (var batch in inner.ReadAsync(request, cancellationToken))
                yield return batch;
        }
    }

    private sealed class PendingIcons(IShellIconService inner) : IShellIconService
    {
        private readonly TaskCompletionSource gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int CompletedRequests { get; private set; }
        public void Release() => gate.SetResult();

        public async Task<ShellIconResult> GetIconAsync(ShellIconRequest request, CancellationToken cancellationToken = default)
        {
            await gate.Task.WaitAsync(cancellationToken);
            var result = await inner.GetIconAsync(request, cancellationToken);
            CompletedRequests++;
            return result;
        }
    }

    private sealed class PendingLaunch : IShellLaunchService
    {
        private TaskCompletionSource<LaunchResult>? completion;
        public LaunchRequest? Request { get; private set; }
        public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
        {
            Request = request;
            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return completion.Task;
        }
        public void Complete(ShellLaunchStatus status) => completion!.SetResult(new(Request!.Generation, status));
    }
}
