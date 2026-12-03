using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using QingzhouDock;
using QingzhouDock.Configuration;
using QingzhouDock.Services;
using QingzhouDock.Settings;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            if (args.Contains("--taskbar-component"))
            {
                TaskbarRenderer.ValidateComponent();
                Console.WriteLine("PASS: The verified native taskbar renderer loads and resolves its entry point.");
                return 0;
            }
            if (args is ["--taskbar-live" or "--taskbar-conflict", string liveDirectory])
            {
                TaskbarLiveCheck.Run(liveDirectory, args[0] == "--taskbar-conflict");
                return 0;
            }
            if (args is ["--taskbar-shell-views"])
            {
                using var launcher = TaskbarLauncherVisibility.TryCreate(() => { });
                using var views = TaskbarShellViews.TryCreate(() => { }, watchSearch: true, watchTasks: true);
                Check(launcher?.Visible is not null, "Windows Start menu visibility is available");
                Check(views?.SearchVisible is not null && views.TaskViewVisible is not null,
                    "Windows Search and Task View visibility subscriptions are available");
                return 0;
            }
            bool controlsOnly = args.Contains("--controls");
            bool taskbarOnly = args.Contains("--taskbar");
            string? output = args.FirstOrDefault(arg => arg is not ("--controls" or "--taskbar"));
            string baseDir = output is not null ? Path.GetFullPath(output) : Path.GetTempPath();
            string run = Path.Combine(baseDir, $"settings-{Guid.NewGuid():N}");
            Directory.CreateDirectory(run);
            var app = new Application
            {
                ShutdownMode = ShutdownMode.OnExplicitShutdown,
                Resources = new ResourceDictionary
                {
                    Source = new Uri("/IsleDock;component/Resources/Strings.zh-CN.xaml", UriKind.Relative)
                }
            };
#pragma warning disable WPF0001
            app.ThemeMode = ThemeMode.Light;
#pragma warning restore WPF0001
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            using var modules = new AppModules();
            if (taskbarOnly)
            {
                CheckTaskbar(run, modules);
                return 0;
            }
            if (controlsOnly)
            {
                CheckAnimationAndPanelSize(run, modules);
                return 0;
            }
            CheckAppearanceDefaults(run);
            CheckHotkeys(run);
            CheckTaskbar(run, modules);
            CheckManual(run, modules);
            Console.WriteLine($"Local test evidence: {run}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void CheckTaskbar(string run, AppModules modules)
    {
        string path = Path.Combine(run, "settings.json");
        File.WriteAllText(path, """
            // Sample for the native engine's configuration format.
            {"desktop_appearance":{"accent":"clear","color":"#12345670"},
             "maximized_window_appearance":{"enabled":true,"rules":{"process_name":{"test.exe":{"accent":"blur","inactive":{"accent":"normal"}}}}},
             "ignored_windows":{"window_title":["Test title"]},"verbosity":"warn","future_member":true,}
            """);
        var bridge = new TranslucentTaskbar(path);
        var original = bridge.Read();
        var session = new ConfigurationSession(new ConfigurationStore(Path.Combine(run, "taskbar-dock")),
            new(DockConfiguration.Empty, ConfigurationLoadStatus.Loaded));
        using ISettingsSurface surface = new DockSettingsSurface(new(session, modules.Icons, _ => { }), _ => true, bridge);
        var window = (Window)surface;
        surface.ShowTaskbar();
        Pump(70);
        var scenarios = ComboAt(window, "生效场景");
        var effects = ComboAt(window, "效果");
        Check(scenarios.Items.Count == 7 && effects.Items.Count == 5 && effects.SelectedIndex == 2 &&
            SliderAt(window, "模糊半径").Maximum == 750, "TranslucentTB provides seven scenarios and five native effects");
        scenarios.SelectedIndex = 2;
        Pump(30);
        Check(Button(window, "编辑此场景的窗口规则…") is not null, "Per-window rules can be edited in the maximized scenario");
        scenarios.SelectedIndex = 0;
        Pump(30);
        ComboAt(window, "效果").SelectedIndex = 3;
        SliderAt(window, "模糊半径").Value = 27;
        SliderAt(window, "色调不透明度").Value = 50;
        Click(window, "应用任务栏设置");
        var applied = bridge.Read();
        var desktop = applied.Document["desktop_appearance"]!;
        Check(desktop["accent"]!.GetValue<string>() == "blur" && desktop["blur_radius"]!.GetValue<double>() == 27 &&
            desktop["color"]!.GetValue<string>() == "#12345680", "Scene effects, blur and tint reach the engine's configuration format");
        Check(JsonNode.DeepEquals(applied.Document["maximized_window_appearance"], original.Document["maximized_window_appearance"]) &&
            JsonNode.DeepEquals(applied.Document["ignored_windows"], original.Document["ignored_windows"]) &&
            applied.Document["future_member"]!.GetValue<bool>() && JsonNode.DeepEquals(bridge.ReadBackup(), original.Document),
            "Saving preserves rules, unknown fields and the original backup");
        Click(window, "恢复 Windows 外观");
        Click(window, "应用任务栏设置");
        var plain = bridge.Read().Document;
        Check(TranslucentTaskbar.Modes.All(mode => plain[mode.Key]!["accent"]!.GetValue<string>() == "normal") &&
            plain["maximized_window_appearance"]!["enabled"]!.GetValue<bool>() == false &&
            JsonNode.DeepEquals(plain["maximized_window_appearance"]!["rules"], original.Document["maximized_window_appearance"]!["rules"]),
            "Windows appearance disables dynamic overrides while preserving existing rules");
        bool rejected = false;
        try { bridge.Save(applied, applied.Document); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected, "An external engine configuration change prevents an outdated save");
        CheckTaskbarQuickOptions(run, modules, session);
        CheckTaskbarAppearancePolicy();
        Console.WriteLine($"Local taskbar test evidence: {run}");
    }

    private static void CheckTaskbarAppearancePolicy()
    {
        var settings = TranslucentTaskbar.ParseEditor("""
            {
              "desktop_appearance": {"accent":"clear", "color":"#12345670"},
              "visible_window_appearance": {"enabled":true,"accent":"opaque"},
              "maximized_window_appearance": {"enabled":true,"accent":"acrylic","rules":{
                "process_name":{"editor.exe":{"accent":"blur","blur_radius":27,"inactive":{"accent":"normal"}}}
              }},
              "start_opened_appearance":{"enabled":true,"accent":"normal"},
              "search_opened_appearance":{"enabled":true,"accent":"acrylic"},
              "task_view_opened_appearance":{"enabled":true,"accent":"blur"},
              "battery_saver_appearance":{"enabled":true,"accent":"opaque","show_line":true},
              "ignored_windows":{"window_title":["Ignore me"]}
            }
            """);
        var policy = new TaskbarAppearancePolicy(settings);
        var editor = new TaskbarAppearancePolicy.WindowIdentity("Editor", "EDITOR.EXE", "Untitled", true);
        Check(policy.Resolve(false, false, false, false, null, false, null).Abgr == 0x70563412 &&
            policy.Resolve(false, false, false, false, null, true, editor).Effect == "opaque" &&
            policy.Resolve(false, false, false, false, editor, true, editor) is { Effect: "blur", Blur: 27 } &&
            policy.Resolve(false, false, false, false, editor with { IsForeground = false }, true, null).Effect == "normal" &&
            policy.Ignore(editor with { Title = "Ignore me — Editor" }), "Native taskbar rules resolve tint, ignored windows and active/inactive appearance");
        Check(policy.Resolve(true, true, true, true, editor, true, editor) is { Effect: "opaque", ShowLine: true } &&
            policy.Resolve(false, true, true, true, editor, true, editor).Effect == "blur" &&
            policy.Resolve(false, false, true, true, editor, true, editor).Effect == "normal" &&
            policy.Resolve(false, false, false, true, editor, true, editor).Effect == "acrylic", "Energy saver, Task View, Start and Search take precedence in order");
    }

    private static void CheckTaskbarQuickOptions(string run, AppModules modules, ConfigurationSession session)
    {
        string path = Path.Combine(run, "quick-settings.json");
        File.WriteAllText(path, """
            {"desktop_appearance":{"accent":"clear","color":"#32649880"},"future":{"value":42}}
            """, System.Text.Encoding.Unicode);
        var taskbar = new TranslucentTaskbar(path);
        var snapshot = taskbar.Read();
        string? openedScene = null;
        var entries = TaskbarTrayMenu.Build(snapshot, (original, edit) => taskbar.Save(original, edit), scene => openedScene = scene);
        var scenarios = entries.OfType<QingzhouDock.Dock.DockMenuItem>().Where(item => item.Children is not null).ToArray();
        Check(scenarios.Length == 7 && scenarios[0].Children!.Single(item => item.Title == "透明").Checked &&
            scenarios[1].Children!.Any(item => item.Title == "启用此场景"), "Tray menu lists seven scenes with current effect and enable state");
        scenarios[2].Children!.Single(item => item.Title == "色调与模糊设置…").Click!();
        Check(openedScene == "maximized_window_appearance", "Tray color options open their exact scene in the full settings");
        scenarios[0].Children!.Single(item => item.Title == "亚克力").Click!();
        var updated = taskbar.Read().Document;
        Check(updated["desktop_appearance"]!["accent"]!.GetValue<string>() == "acrylic" &&
            updated["desktop_appearance"]!["color"]!.GetValue<string>() == "#32649880" &&
            updated["future"]!["value"]!.GetValue<int>() == 42, "Tray effect applies directly and preserves the rest of the engine configuration");

        File.WriteAllText(path, "{broken");
        using (ISettingsSurface recovery = new DockSettingsSurface(new(session, modules.Icons, _ => { }), _ => true, taskbar))
        {
            var window = (Window)recovery;
            recovery.ShowTaskbar();
            Pump(40);
            Click(window, "载入上次备份");
            Click(window, "应用任务栏设置");
            Check(taskbar.Read().Document["desktop_appearance"]!["accent"]!.GetValue<string>() == "clear" &&
                JsonNode.DeepEquals(taskbar.ReadBackup(), snapshot.Document), "A damaged main configuration can be restored without rotating away the good backup");
        }

        using ISettingsSurface isolated = new DockSettingsSurface(new(session, modules.Icons, _ => { }, TaskbarReadOnly: true), _ => true, taskbar);
        isolated.ShowTaskbar("start_opened_appearance");
        Pump(40);
        var readOnly = (Window)isolated;
        Check(ComboAt(readOnly, "生效场景").SelectedIndex == 3 && !ComboAt(readOnly, "效果").IsEnabled &&
            Button(readOnly, "应用任务栏设置") is null && Button(readOnly, "启用或重试") is { IsEnabled: false },
            "An isolated profile can review the requested scene while taskbar writes and engine startup are inaccessible");

        var beforeRace = taskbar.Read();
        var first = (JsonObject)beforeRace.Document.DeepClone();
        var second = (JsonObject)beforeRace.Document.DeepClone();
        first["verbosity"] = "info";
        second["verbosity"] = "debug";
        int saved = 0;
        Parallel.Invoke(() => TrySave(first), () => TrySave(second));
        Check(saved == 1, "Two saves from the same snapshot cannot both succeed in the Dock process");

        void TrySave(JsonObject edit)
        {
            try { taskbar.Save(beforeRace, edit); Interlocked.Increment(ref saved); }
            catch (InvalidOperationException) { }
        }
    }

    private static void CheckAnimationAndPanelSize(string run, AppModules modules)
    {
        var store = new ConfigurationStore(run);
        File.WriteAllText(store.ConfigurationPath, """
            {"schemaVersion":2,"items":[],"layout":{},"behavior":{"reduceMotion":true}}
            """);
        var session = new ConfigurationSession(store, Wait(store.LoadAsync()));
        using var surface = modules.CreateSettings!(new SettingsSurfaceContext(session, modules.Icons, _ => { }));
        var window = (Window)surface;
        surface.Show();
        Go(window, "动画偏好");
        var speed = SliderAt(window, "动画速度");
        var dockMotion = Find<CheckBox>(window, check => Equals(check.Content, "减少桌面 Dock 动画"));
        var folderMotion = Find<CheckBox>(window, check => Equals(check.Content, "减少文件夹打开动画"));
        Check(session.InitialLoad.Status == ConfigurationLoadStatus.Loaded &&
            speed is { Minimum: 50, Maximum: 200, Value: 100, IsEnabled: false } &&
            dockMotion.IsChecked == true && folderMotion.IsChecked == true,
            "The old single reduce-motion preference carries over to both new switches");
        dockMotion.IsChecked = false;
        Check(!session.Effective.Behavior.DockAnimationReduced && session.Effective.Behavior.FolderOpeningAnimationReduced && speed.IsEnabled,
            "Restoring Dock movement leaves the folder preference in effect");
        speed.Value = 175;
        folderMotion.IsChecked = false;
        dockMotion.IsChecked = true;
        Check(session.Effective.Behavior is { AnimationSpeed: 175, DockAnimationReduced: true, FolderOpeningAnimationReduced: false } && speed.IsEnabled,
            "The slider remains usable when only folder movement is enabled");
        Go(window, "文件夹面板");
        var width = SliderAt(window, "面板宽度");
        var height = SliderAt(window, "面板最大高度");
        var panelPreview = Find<FolderSizePreview>(window, _ => true);
        Check(panelPreview.ActualHeight >= 340 && panelPreview.SampleContentBounds.Width >= 230,
            "The larger preview fits the complete folder at a legible scale");
        WaitUntil(() => panelPreview.HasShellIcons);
        var originalPanel = panelPreview.Sample;
        Check(width is { Minimum: 40, Maximum: 160, Value: 100 } &&
            height is { Minimum: 25, Maximum: 85, Value: 55 }, "Old settings gain the original panel dimensions");
        var originalPreviewWidth = panelPreview.SampleContentBounds.Width;
        width.Value = 135;
        Check(panelPreview.Sample.Width > originalPanel.Width && panelPreview.SampleContentBounds.Width > originalPreviewWidth,
            "The dimension illustration widens when the width slider moves");
        var widerPanel = panelPreview.Sample;
        var shorterPreview = panelPreview.SampleContentBounds;
        height.Value = 70;
        Check(panelPreview.Sample.Width == widerPanel.Width && panelPreview.Sample.Height > widerPanel.Height &&
            panelPreview.SampleContentBounds.Height > shorterPreview.Height && panelPreview.SampleContentBounds.Width == shorterPreview.Width,
            "The maximum height slider makes the illustrated panel taller without widening it");
        Check(session.Effective.Layout is { FolderPanelWidthPercent: 135, FolderPanelMaxHeightPercent: 70, FolderPanelIconSize: 32 },
            "Width and height preview independently of the panel icon size");
        string previewImage = Path.Combine(run, "folder-size-preview.png");
        Capture(window, previewImage);
        Console.WriteLine($"Folder size preview: {previewImage}");
        width.Value = width.Maximum;
        height.Value = height.Maximum;
        var maximumPreview = panelPreview.SampleContentBounds;
        Check(maximumPreview.Left > 0 && maximumPreview.Right < panelPreview.ActualWidth && maximumPreview.Top > 0 &&
            maximumPreview.Bottom < panelPreview.ActualHeight, "Even the largest folder preview keeps every edge visible");
        width.Value = 135;
        height.Value = 70;
        Click(window, "保存设置");
        WaitUntil(() => session.Committed.Behavior.AnimationSpeed == 175 && !Busy(window));
        var saved = Wait(store.LoadAsync()).Configuration;
        Check(saved.Behavior is { AnimationSpeed: 175, ReduceDockAnimation: true, ReduceFolderOpeningAnimation: false } &&
            saved.Layout is { FolderPanelWidthPercent: 135, FolderPanelMaxHeightPercent: 70 },
            "Animation speed and panel dimensions survive saving and loading");
    }

    private static void CheckManual(string run, AppModules modules)
    {
        string folder = Directory.CreateDirectory(Path.Combine(run, "合成工具箱")).FullName;
        string document = Path.Combine(run, "示例说明.txt");
        File.WriteAllText(document, "Settings fixture");
        var store = new ConfigurationStore(Path.Combine(run, "manual-profile"));
        var session = new ConfigurationSession(store, Wait(store.LoadAsync()));
        var startup = new MemoryStartup();
        using var runtime = new WindowsSettingsRuntime(session, isolated: true, _ => { }, _ => { }, startup);
        var confirmations = new List<string>();
        bool acceptConfirmation = false;
        using ISettingsSurface surface = new DockSettingsSurface(new SettingsSurfaceContext(session, modules.Icons, _ => { }, runtime), message =>
        {
            confirmations.Add(message);
            return acceptConfirmation;
        });
        var window = (Window)surface;
        surface.Show();
        Pump(60);
        var navigation = (ListBox)window.FindName("Navigation")!;
        var navigationRows = navigation.Items.OfType<ListBoxItem>().ToArray();
        Check(navigationRows.Where(row => row.IsEnabled).Select(AutomationProperties.GetName).SequenceEqual(
            ["外观", "位置与显示", "固定项目", "文件夹面板", "操作与快捷键", "动画偏好", "任务栏外观", "启动与备份"]) &&
            navigationRows.Where(row => !row.IsEnabled).Select(row => ((TextBlock)row.Content).Text).SequenceEqual(["桌面 Dock", "交互", "系统"]) &&
            AutomationProperties.GetName((ListBoxItem)navigation.SelectedItem) == "外观", "navigation opens appearance and groups related settings");
        WaitUntil(() => Children(window).OfType<Image>().Count(image => image.Source is not null) >= 4);
        Capture(window, Path.Combine(run, "01-dock-light.png"));
        Go(window, "固定项目");
        window.GetType().GetMethod("AddPaths", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [new[] { folder, document }]);
        Pump(50);
        Check(session.Effective.Items.Select(item => item.Kind).SequenceEqual([DockItemKind.Folder, DockItemKind.Document]), "manual files and folder enter draft in order");
        WaitUntil(() => Children(window).OfType<Image>().Any(image => image.Source is not null));
        Capture(window, Path.Combine(run, "02-items-light.png"));
        Go(window, "外观");
        ComboAt(window, "主题").SelectedIndex = 2;
        surface.ShowItem(session.Effective.Items[0].Id);
        Pump(55);
        var itemList = Find<ListBox>(window, list => AutomationProperties.GetName(list) == "固定项目列表");
        Check(AutomationProperties.GetName((ListBoxItem)navigation.SelectedItem) == "固定项目" && itemList.SelectedIndex == 0 &&
            Find<TextBox>(window, box => AutomationProperties.GetName(box) == "源文件或网址").Text == folder,
            "ShowItem navigates to and opens the requested item detail");
        surface.ShowItem(session.Effective.Items[1].Id);
        Pump(55);
        Check(Find<TextBox>(window, box => AutomationProperties.GetName(box) == "源文件或网址").Text == document,
            "ShowItem can switch items while the fixed-items page is open");
        WaitUntil(() => Children(window).OfType<Image>().Any(image => image.Source is not null));
        Capture(window, Path.Combine(run, "02-items-dark.png"));
        Go(window, "外观");
        ComboAt(window, "主题").SelectedIndex = 0;
        Go(window, "固定项目");
        Click(window, "上移");
        Check(session.Effective.Items[0].Kind == DockItemKind.Document, "reorder preserves items");
        Click(window, "解除固定");
        Check(File.Exists(document) && session.Effective.Items.Length == 1, "unpin leaves the source untouched");
        Click(window, "保存设置");
        WaitUntil(() => session.Committed.Items.Length == 1 && !Busy(window));
        var name = Find<TextBox>(window, box => AutomationProperties.GetName(box) == "显示名称");
        name.Text = "只修改名称";
        Check(Button(window, "保存设置")?.IsEnabled == true && session.Effective.Items[0].DisplayName != name.Text,
            "editing only a text field enables save before focus changes");
        Click(window, "保存设置");
        WaitUntil(() => session.Committed.Items[0].DisplayName == "只修改名称" && !Busy(window));
        Check(Wait(store.LoadAsync()).Configuration.Items[0].DisplayName == "只修改名称",
            "saving commits the text field without a prior focus change");
        name = Find<TextBox>(window, box => AutomationProperties.GetName(box) == "显示名称");
        name.Text = "仍未保存的名称";
        Check(!((DockSettingsSurface)surface).TryCloseForExit() && name.Text == "仍未保存的名称" &&
            session.Effective.Items[0].DisplayName == name.Text && confirmations[^1].Contains("未保存"),
            "exiting applies pending text to the draft and keeps it on cancellation");
        Click(window, "撤销更改");
        Check(Wait(new ConfigurationStore(Path.GetDirectoryName(store.ConfigurationPath)!).LoadAsync()).Configuration.Items[0].Source.Path == folder,
            "manual save reopens with the same source");

        Go(window, "外观");
        _ = Find<Border>(window, border => AutomationProperties.GetName(border) == "Dock 外观预览");
        Check(Children(window).OfType<Border>().All(border => AutomationProperties.GetName(border) != "文件夹面板外观预览"),
            "the appearance page shows only the Dock preview");
        SliderAt(window, "Dock 图标大小").Value = 61;
        SliderAt(window, "Dock 背景不透明度").Value = 0;
        SliderAt(window, "Dock 图标间距").Value = 16;
        var hoverPreview = Find<Border>(window, border => AutomationProperties.GetName(border) == "悬停放大预览");
        double LargestSample() => Children(hoverPreview).OfType<Image>().Max(image => ((Grid)VisualTreeHelper.GetParent(image)).Width);
        var magnification = SliderAt(window, "悬停放大");
        Check(magnification is { Minimum: 100, Maximum: 200, Value: 130 } && LargestSample() == 61 * 1.3,
            "hover magnification starts at 130 percent with a scaled preview");
        magnification.Value = 100;
        Check(LargestSample() == 61, "100 percent keeps the original icon size in the comparison");
        magnification.Value = 160;
        Check(LargestSample() == 61 * 1.6 && session.Effective.Layout.Magnification == 1.6 && session.Committed.Layout.Magnification == 1.3,
            "hover magnification updates the settings preview and effective Dock before saving");
        ComboAt(window, "主题").SelectedIndex = 2;
        Go(window, "位置与显示");
        SliderAt(window, "离边距离").Value = 0;
        Capture(window, Path.Combine(run, "03-display-dark.png"));
        Go(window, "文件夹面板");
        var folderPreview = Find<Border>(window, border => AutomationProperties.GetName(border) == "文件夹面板外观预览");
        var sampleTiles = Children(folderPreview).OfType<StackPanel>().Where(panel => panel.Orientation == Orientation.Vertical).ToArray();
        var initialTileWidth = sampleTiles[0].Width;
        var initialTileGap = sampleTiles[0].Margin.Left;
        SliderAt(window, "面板图标大小").Value = 58;
        SliderAt(window, "面板图标间距").Value = 13;
        SliderAt(window, "面板与 Dock 的距离").Value = 2;
        Check(sampleTiles.Length == 3 && sampleTiles.All(tile => tile.Width > initialTileWidth && tile.Margin.Left > initialTileGap),
            "the folder samples update size and spacing in place");
        Capture(window, Path.Combine(run, "03-folder-dark.png"));
        Go(window, "外观");
        Check(session.Effective.Layout is { Theme: DockTheme.Dark, IconSize: 61, IconSpacing: 16, EdgeOffset: 0,
                FolderPanelIconSize: 58, FolderPanelIconSpacing: 13, FolderPanelGap: 2, BackgroundOpacity: 0, Magnification: 1.6 },
            "appearance stages dark theme, both sizes, spacing, and zero opacity");
        Capture(window, Path.Combine(run, "03-appearance-dark.png"));
        Click(window, "撤销更改");
        Check(session.Effective.Layout == session.Committed.Layout && session.Effective.Layout == new DockLayout(), "undo restores all appearance settings");
        SliderAt(window, "Dock 图标大小").Value = 64;
        SliderAt(window, "Dock 背景不透明度").Value = 28;
        SliderAt(window, "悬停放大").Value = 160;
        Go(window, "文件夹面板");
        SliderAt(window, "面板图标大小").Value = 70;
        var closeDelay = SliderAt(window, "移开后关闭等待");
        Check(!closeDelay.IsEnabled, "the close delay is disabled until automatic closing is enabled");
        Find<CheckBox>(window, check => Equals(check.Content, "指针移开后关闭点击打开的面板")).IsChecked = true;
        Check(closeDelay.IsEnabled, "enabling automatic closing enables its delay in place");
        closeDelay.Value = 800;
        Click(window, "保存设置");
        WaitUntil(() => session.Committed.Layout.IconSize == 64 && !Busy(window));
        var saved = Wait(store.LoadAsync()).Configuration;
        Check(saved.Layout is { IconSize: 64, FolderPanelIconSize: 70, BackgroundOpacity: 0.28, Magnification: 1.6 },
            "appearance persists after reloading from disk");
        Check(saved.Behavior is { AutoCloseHeldFoldersOnPointerLeave: true, FolderLeaveDelayMs: 800 },
            "held-folder auto-close and its delay persist");

        Go(window, "固定项目");
        var followDefault = Find<CheckBox>(window, check => Equals(check.Content, "跟随 Dock 默认大小"));
        var itemSize = SliderAt(window, "此项目图标大小");
        Check(followDefault.IsChecked == true && !itemSize.IsEnabled && itemSize.Value == 64,
            "an existing item without an override follows the Dock size");
        followDefault.IsChecked = false;
        itemSize.Value = 48;
        Check(session.Effective.Items[0].IconSize == 48 && session.Effective.Layout.IconSize == 64,
            "an item size previews independently of the Dock size");
        followDefault.IsChecked = true;
        Check(session.Effective.Items[0].IconSize is null && !itemSize.IsEnabled,
            "following the Dock size clears the override");
        followDefault.IsChecked = false;
        Click(window, "保存设置");
        WaitUntil(() => session.Committed.Items[0].IconSize == 48 && !Busy(window));
        Check(Wait(store.LoadAsync()).Configuration.Items[0].IconSize == 48, "individual size persists after reloading from disk");

        Go(window, "操作与快捷键");
        ComboAt(window, "新开应用窗口").SelectedIndex = 1;
        Check(session.Effective.Behavior is { NewWindowGesture: DockNewWindowGesture.MiddleClick } &&
            Find<TextBox>(window, box => AutomationProperties.GetName(box) == "唤出 Dock 快捷键").IsEnabled,
            "mouse gestures and the Dock shortcut share the interaction page");
        Click(window, "撤销更改");
        Capture(window, Path.Combine(run, "04-commands-light.png"));
        Go(window, "启动与备份");
        Capture(window, Path.Combine(run, "05-system-light.png"));
        Find<CheckBox>(window, check => Equals(check.Content, "登录 Windows 时启动泊屿 Dock")).IsChecked = true;
        Check(!startup.Enabled && session.Effective.Behavior.StartWithWindows, "startup option stages without writing OS state");
        using (var locked = new FileStream(store.ConfigurationPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Click(window, "保存设置");
            WaitUntil(() => !Busy(window));
            Check(!startup.Enabled && startup.Rollbacks == 1 && !session.Committed.Behavior.StartWithWindows &&
                Status(window).Contains("保存失败"), "save failure rolls back startup and preserves unsaved draft");
        }
        Click(window, "保存设置");
        WaitUntil(() => session.Committed.Behavior.StartWithWindows && !Busy(window));
        Check(startup.Enabled && Status(window).Contains("已保存"), "saving updates startup and re-reads its state");

        Check(runtime.ReadStartup().Enabled == true && new StartupRegistration(isolated: true).Read().Enabled is null,
            "startup reports actual backend state and protects an isolated profile");

        Go(window, "外观");
        SliderAt(window, "悬停放大").Value = 172;
        Click(window, "保存设置");
        WaitUntil(() => session.Committed.Layout.Magnification == 1.72 && !Busy(window));
        SliderAt(window, "悬停放大").Value = 177;
        window.Close();
        Check(window.IsVisible && session.Effective.Layout.Magnification == 1.77 && confirmations[^1].Contains("未保存"),
            "canceling settings close keeps the window and draft");
        Go(window, "启动与备份");
        Click(window, "恢复上一份备份");
        Check(session.Committed.Layout.Magnification == 1.72 && session.Effective.Layout.Magnification == 1.77 &&
            confirmations[^1].Contains("未保存"), "canceling backup restore leaves saved settings and the draft intact");
        acceptConfirmation = true;
        Click(window, "恢复上一份备份");
        WaitUntil(() => session.Committed.Layout.Magnification == 1.6 && !Busy(window));
        Check(Status(window).Contains("已恢复") && Wait(store.LoadAsync()).Configuration.Layout.Magnification == 1.6,
            "the recovery action restores the previously saved configuration");

        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        Go(window, "外观");
        Capture(window, Path.Combine(run, "06-dock-compact.png"));
        Check(((DockSettingsSurface)surface).TryCloseForExit() && !window.IsVisible, "clean settings allow the app to exit");
    }

    private static void CheckAppearanceDefaults(string run)
    {
        string profile = Directory.CreateDirectory(Path.Combine(run, "schema-profile")).FullName;
        var store = new ConfigurationStore(profile);
        Check(Wait(store.LoadAsync()).Configuration.Layout is { IconSize: 36, FolderPanelIconSize: 32, BackgroundOpacity: 1 },
            "empty profile uses 36 DIP Dock, 32 DIP panel, and opaque background");
        File.WriteAllText(store.ConfigurationPath, """
            {"schemaVersion":2,"items":[],"layout":{"iconSize":40,"folderPanelIconSize":36},"behavior":{}}
            """);
        Check(Wait(store.LoadAsync()).Configuration.Layout is { IconSize: 40, FolderPanelIconSize: 36, BackgroundOpacity: 1 },
            "explicit legacy icon sizes are preserved and opacity defaults safely");
        File.WriteAllText(store.ConfigurationPath, """
            {"schemaVersion":2,"items":[],"layout":{"iconSize":37},"behavior":{}}
            """);
        Check(Wait(store.LoadAsync()).Configuration.Layout is { IconSize: 37, FolderPanelIconSize: 32 },
            "existing migration-sized Dock retains its value and gains the new panel default");
    }

    private static void CheckHotkeys(string run)
    {
        Check(HotkeyText.TryParse("Ctrl+Alt+F8", out var parsed) && HotkeyText.Format(parsed) == "Ctrl+Alt+F8" &&
            !HotkeyText.TryParse("A", out _) && !HotkeyText.TryParse("Ctrl+F12", out _), "hotkey parsing and reserved keys");
        using var blocker = new HwndSource(new HwndSourceParameters("Synthetic hotkey blocker") { ParentWindow = -3 });
        const DockKeyModifiers modifiers = DockKeyModifiers.Control | DockKeyModifiers.Alt | DockKeyModifiers.Shift;
        IHotkeyRegistration keys = new NativeHotkeyRegistration();
        int nativeError = 0;
        DockHotkey? available = Enumerable.Range(0x80, 8).Select(key => new DockHotkey(modifiers, key))
            .FirstOrDefault(key => (nativeError = keys.Register(blocker.Handle, 1, key)) == 0);
        if (available is null)
        {
            Console.WriteLine($"SKIP native hotkey registration: Windows error {nativeError}. Testing with isolated registration backend.");
            available = new DockHotkey(modifiers, 0x87);
            keys = new MemoryHotkeys();
            Check(keys.Register(blocker.Handle, 1, available) == 0, "isolated hotkey registry holds the test combination");
        }
        else Check(true, "reserved an unused Windows test combination");
        DockHotkey occupied = available;
        var empty = DockConfiguration.Empty;
        var store = new ConfigurationStore(Path.Combine(run, "hotkey-profile"));
        var blockedSession = new ConfigurationSession(store, new ConfigurationLoadResult(empty, ConfigurationLoadStatus.Loaded));
        using (var runtime = new WindowsSettingsRuntime(blockedSession, isolated: true, _ => { }, _ => { }, hotkeys: keys))
        {
            using var plan = runtime.Prepare(empty with { Behavior = empty.Behavior with { ShowDockHotkey = occupied } }, false, out string? issue);
            Check(plan is null && issue!.Contains("唤出 Dock") && issue.Contains("使用"), "Windows hotkey conflict names the affected setting");
        }
        keys.Unregister(blocker.Handle, 1);
        var loaded = empty with { Behavior = empty.Behavior with { ShowDockHotkey = occupied } };
        var session = new ConfigurationSession(store, new ConfigurationLoadResult(loaded, ConfigurationLoadStatus.Loaded));
        bool dispatched = false;
        using (var runtime = new WindowsSettingsRuntime(session, isolated: true, id => dispatched = id is null, _ => { }, hotkeys: keys))
        {
            Check(keys.Register(blocker.Handle, 1, occupied) != 0, "stored hotkey registers before settings opens");
            var host = (HwndSource)typeof(WindowsSettingsRuntime).GetField("host", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(runtime)!;
            SendMessage(host.Handle, 0x0312, 1, (occupied.VirtualKey << 16) | (int)occupied.Modifiers);
            Check(dispatched, "WM_HOTKEY dispatches to the configured Dock action");
            var edit = session.BeginEdit();
            Wait(session.CommitAsync(edit, empty));
            Check(keys.Register(blocker.Handle, 1, occupied) == 0, "clearing the saved binding releases the combination");
            keys.Unregister(blocker.Handle, 1);
        }
    }

    private static Button? Button(Window window, string caption) => Children(window).OfType<Button>().FirstOrDefault(button => Equals(button.Content, caption));
    private static void Click(Window window, string caption)
    {
        var button = Button(window, caption) ?? throw new InvalidOperationException($"Button not found: {caption}");
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent, button));
        Pump(40);
    }
    private static void Go(Window window, string name)
    {
        var navigation = (ListBox)window.FindName("Navigation")!;
        navigation.SelectedItem = navigation.Items.OfType<ListBoxItem>().Single(item => AutomationProperties.GetName(item) == name);
        Pump(60);
    }
    private static Slider SliderAt(Window window, string name) => Find<Slider>(window, slider => AutomationProperties.GetName(slider) == name);
    private static ComboBox ComboAt(Window window, string name) => Find<ComboBox>(window, combo => AutomationProperties.GetName(combo) == name);
    private static bool Busy(Window window) => !((ListBox)window.FindName("Navigation")!).IsEnabled;
    private static string Status(Window window) => ((TextBlock)window.FindName("Status")!).Text;
    private static T Find<T>(Window window, Func<T, bool> predicate) where T : DependencyObject => Children(window).OfType<T>().Single(predicate);
    private static IEnumerable<DependencyObject> Children(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            yield return child;
            foreach (var descendant in Children(child)) yield return descendant;
        }
    }
    private static void Capture(Window window, string path)
    {
        Pump(50);
        var dpi = VisualTreeHelper.GetDpi(window);
        var content = (FrameworkElement)window.Content;
        var image = new RenderTargetBitmap((int)Math.Ceiling(content.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var snapshot = new DrawingVisual();
        using (var drawing = snapshot.RenderOpen())
        {
            var bounds = new Rect(0, 0, content.ActualWidth, content.ActualHeight);
            drawing.DrawRectangle(window.Background, null, bounds);
            drawing.DrawRectangle(new VisualBrush(content) { Viewbox = bounds, ViewboxUnits = BrushMappingMode.Absolute }, null, bounds);
        }
        image.Render(snapshot);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        png.Save(stream);
    }
    private static T Wait<T>(Task<T> operation) { WaitUntil(() => operation.IsCompleted); return operation.GetAwaiter().GetResult(); }
    private static void WaitUntil(Func<bool> check)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!check() && watch.ElapsedMilliseconds < 3000) Pump(40);
        if (!check()) throw new TimeoutException("A settings update did not complete.");
    }
    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }
    private static void Check(bool passed, string test)
    {
        if (!passed) throw new InvalidOperationException(test);
        Console.WriteLine($"PASS {test}");
    }

    private sealed class MemoryStartup() : StartupRegistration(isolated: true)
    {
        internal bool Enabled { get; private set; }
        internal int Rollbacks { get; private set; }
        internal override StartupStatus Read() => new(Enabled, Enabled ? "模拟启动项已启用。" : "模拟启动项已关闭。");
        internal override bool TrySet(bool enabled, out StartupValue? previous, out string? issue)
        { previous = new StartupValue(Enabled, RegistryValueKind.DWord); Enabled = enabled; issue = null; return true; }
        internal override bool Restore(StartupValue value) { Rollbacks++; Enabled = (bool)value.Raw!; return true; }
    }

    private sealed class MemoryHotkeys : IHotkeyRegistration
    {
        private readonly Dictionary<(nint Window, int Id), DockHotkey> bindings = [];
        public int Register(nint hwnd, int id, DockHotkey keys)
        {
            if (bindings.ContainsValue(keys)) return 1409;
            bindings[(hwnd, id)] = keys;
            return 0;
        }
        public void Unregister(nint hwnd, int id) => bindings.Remove((hwnd, id));
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern nint SendMessage(nint window, int message, nint wParam, nint lParam);
}
