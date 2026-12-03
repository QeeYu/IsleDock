using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using QingzhouDock.Configuration;
using QingzhouDock.Dock;
using QingzhouDock.Services;
using Forms = System.Windows.Forms;

namespace QingzhouDock.Settings;

internal sealed partial class DockSettingsSurface
{
    private const string ReorderFormat = "QingzhouDock.Settings.ItemId";

    private StackPanel BuildItems()
    {
        var page = PageHeader("固定项目");
        var group = Column();
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 12), LastChildFill = true };
        var toolbar = new WrapPanel();
        var addFile = ActionButton("添加文件", () => AddPaths(PickFiles()));
        var addFolder = ActionButton("添加文件夹", () => AddPaths(PickFolders()));
        toolbar.Children.Add(addFile);
        toolbar.Children.Add(addFolder);
        var systemItems = ActionButton("添加系统项目", () => { });
        var systemMenu = new ContextMenu { PlacementTarget = systemItems, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (DockItem item in new[] { StarterDock.ThisPc, StarterDock.RecycleBin })
        {
            var choice = new MenuItem { Header = item.DisplayName };
            choice.Click += (_, _) =>
            {
                var existing = draft.Items.FirstOrDefault(value => value.Source == item.Source);
                selectedItem = existing?.Id ?? item.Id;
                if (existing is null) MutateItems(draft.Items.Add(item));
                else RenderPage(false);
            };
            systemMenu.Items.Add(choice);
        }
        systemItems.Click += (_, _) => systemMenu.IsOpen = true;
        toolbar.Children.Add(systemItems);
        DockPanel.SetDock(toolbar, System.Windows.Controls.Dock.Right);
        heading.Children.Add(toolbar);
        var explanation = Column();
        var hint = Text("拖动项目调整 Dock 顺序。", 13, muted: true);
        hint.Margin = new Thickness(0, 7, 10, 0);
        explanation.Children.Add(hint);
        heading.Children.Add(explanation);
        group.Children.Add(heading);
        group.Children.Add(Divider());

        var list = new ListBox { MinHeight = draft.Items.IsEmpty ? 104 : 48, MaxHeight = 244, Margin = new Thickness(0, 8, 0, 0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
            ItemContainerStyle = (Style)FindResource("SettingsItemRow") };
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(list, "固定项目列表");
        var titles = new Dictionary<Guid, TextBlock>();
        pageIcons = new CancellationTokenSource();
        foreach (DockItem item in draft.Items)
        {
            var line = new DockPanel();
            var graphic = ItemGraphic(item, pageIcons.Token);
            DockPanel.SetDock(graphic, System.Windows.Controls.Dock.Left);
            line.Children.Add(graphic);
            var kind = Text(KindText(item.Kind), 12, muted: true);
            kind.VerticalAlignment = VerticalAlignment.Center;
            kind.Margin = new Thickness(16, 0, 0, 0);
            DockPanel.SetDock(kind, System.Windows.Controls.Dock.Right);
            line.Children.Add(kind);
            var name = Text(item.DisplayName, heading: true);
            name.TextWrapping = TextWrapping.NoWrap;
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            name.VerticalAlignment = VerticalAlignment.Center;
            name.ToolTip = item.DisplayName;
            line.Children.Add(name);
            titles.Add(item.Id, name);
            var row = new ListBoxItem { Content = line, Tag = item };
            AutomationProperties.SetName(row, item.DisplayName);
            list.Items.Add(row);
            if (item.Id == selectedItem) list.SelectedItem = row;
        }
        if (!draft.Items.IsEmpty && list.SelectedItem is null)
            list.SelectedIndex = 0;
        ConfigureDrag(list);
        var listHost = new Grid();
        listHost.Children.Add(list);
        if (draft.Items.IsEmpty)
        {
            var empty = Column();
            empty.IsHitTestVisible = false;
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            empty.VerticalAlignment = VerticalAlignment.Center;
            var icon = Glyph("\uE8B7", 25, new Thickness(0, 4, 0, 8));
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
            empty.Children.Add(icon);
            empty.Children.Add(Text("将文件、应用快捷方式或文件夹拖到这里", 13, muted: true));
            listHost.Children.Add(empty);
        }
        group.Children.Add(listHost);
        page.Children.Add(Card(group));

        var detail = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        void Select()
        {
            ApplyPendingTextEdits(discardInvalid: true);
            var row = list.SelectedItem as ListBoxItem;
            DockItem? tagged = row?.Tag as DockItem;
            DockItem? item = tagged is null ? null : draft.Items.FirstOrDefault(item => item.Id == tagged.Id);
            selectedItem = item?.Id;
            itemDetails = item is null ? null : BuildItemDetail(item, name =>
            {
                titles[item.Id].Text = name;
                titles[item.Id].ToolTip = name;
                AutomationProperties.SetName(row!, name);
            });
            detail.Content = itemDetails;
        }
        list.SelectionChanged += (_, _) => Select();
        Select();
        page.Children.Add(detail);
        return page;
    }

    private FrameworkElement BuildItemDetail(DockItem item, Action<string> rename)
    {
        var detail = Column();
        var heading = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var commands = new WrapPanel();
        var up = ActionButton("上移", () => Move(item.Id, IndexOf(item.Id) - 1));
        var down = ActionButton("下移", () => Move(item.Id, IndexOf(item.Id) + 1));
        up.IsEnabled = IndexOf(item.Id) > 0;
        down.IsEnabled = IndexOf(item.Id) < draft.Items.Length - 1;
        var unpin = ActionButton("解除固定", () => MutateItems(draft.Items.RemoveAll(value => value.Id == item.Id)));
        unpin.Margin = new Thickness(0);
        unpin.ToolTip = "只从 Dock 移除该项";
        commands.Children.Add(up);
        commands.Children.Add(down);
        commands.Children.Add(unpin);
        DockPanel.SetDock(commands, System.Windows.Controls.Dock.Right);
        heading.Children.Add(commands);
        var title = Text("项目详情", 18, heading: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        heading.Children.Add(title);
        detail.Children.Add(heading);
        detail.Children.Add(Divider());

        var name = Input("显示名称", item.DisplayName);
        TrackTextEdit(name, () =>
        {
            string value = name.Text.Trim();
            if (value.Length == 0)
            {
                ShowStatus("显示名称不能为空。");
                return false;
            }
            if (!ChangeItem(item.Id, old => old with { DisplayName = value }))
                return false;
            name.Text = value;
            rename(value);
            return true;
        });
        detail.Children.Add(Field("显示名称", name));

        var target = Input("源文件或网址", item.Source.Path ?? item.DisplayName);
        target.ToolTip = target.Text;
        target.IsReadOnly = item.Source.Kind == DockSourceKind.KnownLocation;
        TrackTextEdit(target, () =>
        {
            if (IndexOf(item.Id) < 0 || target.IsReadOnly)
                return false;
            if (!TryUpdateSource(Find(item.Id), target.Text, out DockItem updated))
            {
                ShowStatus("请填写完整的本地路径或有效网址。");
                return false;
            }
            if (!ChangeItem(item.Id, _ => updated))
                return false;
            target.Text = updated.Source.Path;
            target.ToolTip = target.Text;
            return true;
        });
        detail.Children.Add(Field("源文件或网址", target));

        if (item.Kind == DockItemKind.Folder)
        {
            detail.Children.Add(Field("文件夹打开方式", Options("文件夹打开方式", new[]
            {
                new Option<FolderOpenMode>(FolderOpenMode.Automatic, "自动"), new(FolderOpenMode.Grid, "图标网格"),
                new(FolderOpenMode.List, "名称列表"), new(FolderOpenMode.Explorer, "在资源管理器中打开")
            }, item.FolderOpenMode, value => ChangeItem(item.Id, old => old with { FolderOpenMode = value }))));
        }

        if (item.Kind is DockItemKind.Application or DockItemKind.Shortcut)
        {
            var arguments = Input("新开窗口参数", item.Launch.NewWindowArguments ?? "");
            arguments.ToolTip = "可选。支持命令行的应用可填写新开窗口参数，例如 --new-window。";
            TrackTextEdit(arguments, () =>
            {
                string? value = string.IsNullOrWhiteSpace(arguments.Text) ? null : arguments.Text.Trim();
                if (!ChangeItem(item.Id, old => old with { Launch = old.Launch with { NewWindowArguments = value } }))
                    return false;
                arguments.Text = value ?? "";
                return true;
            });
            detail.Children.Add(Field("新开窗口参数", arguments));
        }

        var icon = Text(item.Icon?.Path ?? "使用文件的系统图标", 12, muted: true);
        icon.Margin = new Thickness(0, 4, 12, 0);
        var iconSetting = new DockPanel();
        iconSetting.Children.Add(icon);
        var icons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        icons.Children.Add(ActionButton("更换图标", () =>
        {
            var dialog = new OpenFileDialog { Filter = "图标或程序资源 (*.ico;*.png;*.exe;*.dll)|*.ico;*.png;*.exe;*.dll|所有文件 (*.*)|*.*", DereferenceLinks = false };
            if (dialog.ShowDialog(this) == true && ResourceIconPicker.Pick(this, dialog.FileName, context.Icons) is { } picked)
            {
                ChangeItem(item.Id, old => old with { Icon = picked });
                icon.Text = picked.Path;
                RenderPage(false);
            }
        }));
        icons.Children.Add(ActionButton("使用系统图标", () =>
        {
            ChangeItem(item.Id, old => old with { Icon = null });
            icon.Text = "使用文件的系统图标";
            RenderPage(false);
        }));
        DockPanel.SetDock(icons, System.Windows.Controls.Dock.Right);
        iconSetting.Children.Insert(0, icons);
        detail.Children.Add(Field("图标", iconSetting));

        var followDefault = new CheckBox { IsChecked = item.IconSize is null, Content = "跟随 Dock 默认大小",
            Margin = new Thickness(0, 8, 0, 0) };
        double iconSize = item.ResolveIconSize(draft.Layout);
        var size = Range("此项目图标大小", DockItem.MinimumIconSize, DockItem.MaximumIconSize, iconSize, "DIP", value =>
        {
            iconSize = value;
            if (followDefault.IsChecked != true)
                ChangeItem(item.Id, old => old with { IconSize = value });
        });
        size.IsEnabled = item.IconSize is not null;
        size.Visibility = item.IconSize is null ? Visibility.Collapsed : Visibility.Visible;
        followDefault.Checked += (_, _) =>
        {
            size.IsEnabled = false;
            size.Visibility = Visibility.Collapsed;
            ChangeItem(item.Id, old => old with { IconSize = null });
        };
        followDefault.Unchecked += (_, _) =>
        {
            size.IsEnabled = true;
            size.Visibility = Visibility.Visible;
            ChangeItem(item.Id, old => old with { IconSize = iconSize });
        };
        detail.Children.Add(followDefault);
        detail.Children.Add(size);
        detail.Children.Add(HotkeyField("项目快捷键", item.Hotkey, keys => ChangeItem(item.Id, old => old with { Hotkey = keys })));
        return Card(detail);
    }

    private Grid ItemGraphic(DockItem item, CancellationToken token, int requestSize = 24, Action<ImageSource>? onLoaded = null)
    {
        string placeholder = item.Kind switch
        {
            DockItemKind.Folder => "\uE8B7", DockItemKind.Document => "\uE8A5", DockItemKind.InternetShortcut => "\uE774",
            DockItemKind.SystemLocation => "\uE770", _ => "\uECAA"
        };
        var container = new Grid { Width = 28, Height = 28, Margin = new Thickness(0, 0, 12, 0) };
        var glyph = Glyph(placeholder, 20, new Thickness(0));
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.SetResourceReference(TextBlock.ForegroundProperty, "SettingsMuted");
        var image = new Image { Margin = new Thickness(2), Stretch = Stretch.Uniform };
        image.SetValue(RenderOptions.BitmapScalingModeProperty, BitmapScalingMode.HighQuality);
        container.Children.Add(glyph);
        container.Children.Add(image);
        async void Load(object sender, RoutedEventArgs args)
        {
            container.Loaded -= Load;
            try
            {
                var identity = new ShellSourceIdentity(item.Id.ToString("D"),
                    item.Source.Kind == DockSourceKind.FileSystem ? item.Source.Path : null, item.Source.KnownLocation);
                int size = Math.Clamp((int)Math.Ceiling(requestSize * VisualTreeHelper.GetDpi(container).DpiScaleX), 16, 512);
                ShellIconResult result = await context.Icons.GetIconAsync(new ShellIconRequest(identity, size, pageRevision, item.Icon), token);
                if (!token.IsCancellationRequested && result is { Status: ShellIconStatus.Loaded, Image: { } source })
                {
                    image.Source = source;
                    glyph.Visibility = Visibility.Collapsed;
                    onLoaded?.Invoke(source);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) { System.Diagnostics.Debug.WriteLine(error); }
        }
        container.Loaded += Load;
        return container;
    }

    private static Border Divider(Thickness? margin = null)
    {
        var border = new Border { Height = 1, Margin = margin ?? new Thickness(0, 0, 0, 4) };
        border.SetResourceReference(Border.BackgroundProperty, "SettingsBorder");
        return border;
    }

    private static StackPanel Field(string title, UIElement child)
    {
        var stack = Column();
        stack.Margin = new Thickness(0, 8, 0, 4);
        var label = Text(title, heading: true);
        label.Margin = new Thickness(0, 0, 0, 4);
        stack.Children.Add(label);
        stack.Children.Add(child);
        return stack;
    }

    private StackPanel BuildAppearance()
    {
        var page = PageHeader("Dock 外观");
        var preview = new Grid { Margin = new Thickness(0, 0, 0, 20) };
        preview.ColumnDefinitions.Add(new ColumnDefinition());
        preview.ColumnDefinitions.Add(new ColumnDefinition());

        pageIcons = new CancellationTokenSource();
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var application = new DockItem(Guid.NewGuid(), "记事本", DockItemKind.Application,
            new(DockSourceKind.FileSystem, Path.Combine(windows, "System32", "notepad.exe")), new(DockLaunchKind.ShellItem));
        var folder = new DockItem(Guid.NewGuid(), "文件夹", DockItemKind.Folder,
            new(DockSourceKind.FileSystem, windows), new(DockLaunchKind.ShellItem));
        DockItem[] samples = [application, folder, StarterDock.ThisPc];
        var normal = DockSample("默认大小", "SettingsPreviewLeft", samples, pageIcons.Token);
        var hover = DockSample("指针悬停", "SettingsPreviewRight", samples, pageIcons.Token);
        normal.Frame.Margin = new Thickness(0, 0, 4, 0);
        hover.Frame.Margin = new Thickness(4, 0, 0, 0);
        AutomationProperties.SetName(hover.Frame, "悬停放大预览");
        Grid.SetColumn(hover.Frame, 1);
        preview.Children.Add(normal.Frame);
        preview.Children.Add(hover.Frame);
        var previewFrame = new Border { Child = preview };
        AutomationProperties.SetName(previewFrame, "Dock 外观预览");
        page.Children.Add(previewFrame);

        void UpdatePreview()
        {
            double gap = Math.Clamp(draft.Layout.IconSpacing, 0, 64);
            double baseSize = Math.Clamp(draft.Layout.IconSize, DockItem.MinimumIconSize, DockItem.MaximumIconSize);
            double magnification = draft.Behavior.DockAnimationReduced ? 1 : Math.Clamp(draft.Layout.Magnification, 1, 2);
            double[] hovered = Enumerable.Range(0, samples.Length)
                .Select(index => baseSize * (1 + (magnification - 1) * DockPointerMotion.Weight(1, index))).ToArray();
            double sampleWidth = hovered.Sum() + gap * (samples.Length - 1) + 24;
            double opacity = SystemParameters.HighContrast ? 1 : draft.Layout.BackgroundOpacity;
            normal.Sizing.Width = hover.Sizing.Width = sampleWidth;
            normal.Sizing.Height = hover.Sizing.Height = hovered[1] + 13;
            normal.Material.Opacity = hover.Material.Opacity = opacity;
            for (int index = 0; index < samples.Length; index++)
            {
                ResizePreviewIcon(normal.Graphics[index], baseSize);
                ResizePreviewIcon(hover.Graphics[index], hovered[index]);
                normal.Graphics[index].Margin = hover.Graphics[index].Margin = new Thickness(index == 0 ? 0 : gap, 0, 0, 0);
            }
        }
        void Change(Func<DockLayout, DockLayout> apply)
        {
            if (Stage(draft with { Layout = apply(draft.Layout) })) UpdatePreview();
        }

        refreshPreview = UpdatePreview;
        UpdatePreview();
        string magnificationHint = draft.Behavior.DockAnimationReduced ? "已在动画偏好中减少 Dock 动画" : "100% 为原大小";
        var magnification = Range("悬停放大", 100, 200, Math.Min(draft.Layout.Magnification * 100, 200), "%",
            value => Change(layout => layout with { Magnification = value / 100 }), magnificationHint);
        magnification.IsEnabled = !draft.Behavior.DockAnimationReduced;
        AddSection(page, "图标与悬停",
            Range("Dock 图标大小", 12, Math.Max(96, Math.Ceiling(draft.Layout.IconSize)), draft.Layout.IconSize, "DIP",
                value => Change(layout => layout with { IconSize = value })),
            magnification,
            Range("Dock 图标间距", 0, Math.Max(48, Math.Ceiling(draft.Layout.IconSpacing)), draft.Layout.IconSpacing, "DIP",
                value => Change(layout => layout with { IconSpacing = value })));
        AddSection(page, "背景与主题",
            Range("Dock 背景不透明度", 0, 100, draft.Layout.BackgroundOpacity * 100, "%",
                value => Change(layout => layout with { BackgroundOpacity = value / 100 })),
            ControlRow("主题", Options("主题",
                new[] { new Option<DockTheme>(DockTheme.System, "跟随系统"), new(DockTheme.Light, "浅色"), new(DockTheme.Dark, "深色") },
                draft.Layout.Theme, value => Change(layout => layout with { Theme = value }))));
        return page;
    }

    private (Border Frame, Grid Sizing, Border Material, Grid[] Graphics) DockSample(
        string label, string background, DockItem[] samples, CancellationToken token)
    {
        var sizing = new Grid();
        var band = new Grid { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
        var material = new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1) };
        material.SetResourceReference(Border.BackgroundProperty, "SettingsSurface");
        material.SetResourceReference(Border.BorderBrushProperty, "SettingsBorder");
        var icons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(11, 5, 11, 7) };
        Grid[] graphics = samples.Select(sample => ItemGraphic(sample, token, 96)).ToArray();
        foreach (var graphic in graphics)
        {
            graphic.VerticalAlignment = VerticalAlignment.Bottom;
            icons.Children.Add(graphic);
        }
        band.Children.Add(material);
        band.Children.Add(icons);
        sizing.Children.Add(band);

        var contents = Column();
        var caption = Text(label, 13, heading: true);
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        contents.Children.Add(caption);
        contents.Children.Add(new Viewbox { Child = sizing, Height = 96, Margin = new Thickness(8, 5, 8, 0),
            StretchDirection = StretchDirection.DownOnly });
        var frame = new Border { Child = contents, CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 12, 10, 10),
            BorderThickness = new Thickness(1) };
        frame.SetResourceReference(Border.BackgroundProperty, background);
        frame.SetResourceReference(Border.BorderBrushProperty, "SettingsBorder");
        return (frame, sizing, material, graphics);
    }

    private StackPanel BuildDisplay()
    {
        var page = PageHeader("位置与显示");
        void ChangeLayout(Func<DockLayout, DockLayout> apply) => Stage(draft with { Layout = apply(draft.Layout) });
        void ChangeBehavior(Func<DockBehavior, DockBehavior> apply) => Stage(draft with { Behavior = apply(draft.Behavior) });

        var displays = new List<Option<string?>> { new(null, "主显示器") };
        displays.AddRange(Forms.Screen.AllScreens.Select((screen, index) => new Option<string?>(screen.DeviceName,
            $"显示器 {index + 1} · {screen.Bounds.Width} × {screen.Bounds.Height}")));
        if (draft.Layout.MonitorId is { } monitor && displays.All(display => display.Value != monitor))
            displays.Add(new Option<string?>(monitor, "先前选择的显示器（未连接）"));
        AddSection(page, "停靠位置",
            ControlRow("显示器", Options("显示器", displays, draft.Layout.MonitorId,
                value => ChangeLayout(layout => layout with { MonitorId = value }))),
            ControlRow("停靠边缘", Options("停靠边缘", new[]
            {
                new Option<DockEdge>(DockEdge.Bottom, "底部"), new(DockEdge.Top, "顶部"),
                new(DockEdge.Left, "左侧"), new(DockEdge.Right, "右侧")
            }, draft.Layout.Edge, value => ChangeLayout(layout => layout with { Edge = value }))),
            Range("沿边位置", 0, 100, draft.Layout.AnchorFraction * 100, "%",
                value => ChangeLayout(layout => layout with { AnchorFraction = value / 100 })),
            Range("离边距离", 0, Math.Max(200, Math.Ceiling(draft.Layout.EdgeOffset)), draft.Layout.EdgeOffset, "DIP",
                value => ChangeLayout(layout => layout with { EdgeOffset = value })),
            Check("锁定在当前位置", draft.Layout.PositionLocked,
                value => ChangeLayout(layout => layout with { PositionLocked = value })),
            Check("避开 Windows 任务栏保留区域", draft.Layout.RespectWorkArea,
                value => ChangeLayout(layout => layout with { RespectWorkArea = value })));
        AddSection(page, "显示规则",
            Check("指针离开后自动隐藏", draft.Behavior.AutoHide == DockAutoHide.WhenPointerLeaves,
                value => ChangeBehavior(use => use with { AutoHide = value ? DockAutoHide.WhenPointerLeaves : DockAutoHide.Never })),
            Check("全屏应用占用时暂停边缘显示", draft.Behavior.SuppressInFullscreen,
                value => ChangeBehavior(use => use with { SuppressInFullscreen = value })));
        return page;
    }

    private StackPanel BuildCommands()
    {
        var page = PageHeader("操作与快捷键");
        bool Change(Func<DockBehavior, DockBehavior> apply) => Stage(draft with { Behavior = apply(draft.Behavior) });
        AddSection(page, "鼠标操作",
            ControlRow("新开应用窗口", Options("新开应用窗口", new[]
            {
                new Option<DockNewWindowGesture>(DockNewWindowGesture.ControlClick, "Ctrl + 左键"),
                new(DockNewWindowGesture.MiddleClick, "鼠标中键")
            }, draft.Behavior.NewWindowGesture, value => Change(use => use with { NewWindowGesture = value }))));

        var hotkeys = Column();
        hotkeys.Margin = new Thickness(0, 0, 0, 12);
        hotkeys.Children.Add(HotkeyField("唤出 Dock 快捷键", draft.Behavior.ShowDockHotkey,
            keys => Change(use => use with { ShowDockHotkey = keys })));
        if (context.Runtime is { ActiveHotkeyCount: > 0 } runtime)
            hotkeys.Children.Add(Text($"已注册 {runtime.ActiveHotkeyCount} 个全局快捷键。", 12, muted: true));
        foreach (string issue in context.Runtime?.HotkeyIssues ?? [])
            hotkeys.Children.Add(Text(issue, 12, muted: true));
        AddSection(page, "全局快捷键", hotkeys);
        return page;
    }

    private StackPanel BuildMotionSettings()
    {
        var page = PageHeader("动画偏好");
        var speed = Range("动画速度", DockBehavior.MinimumAnimationSpeed, DockBehavior.MaximumAnimationSpeed,
            draft.Behavior.AnimationSpeed, "%", value => Stage(draft with { Behavior = draft.Behavior with { AnimationSpeed = value } }),
            "适用于仍开启的动画和设置页过渡");
        void RefreshSpeed() => speed.IsEnabled = !draft.Behavior.InterfaceAnimationReduced;
        RefreshSpeed();
        AddSection(page, "桌面 Dock",
            Check("减少桌面 Dock 动画", draft.Behavior.DockAnimationReduced, value =>
            {
                Stage(draft with { Behavior = draft.Behavior with { ReduceDockAnimation = value } });
                RefreshSpeed();
            }));
        AddSection(page, "文件夹面板",
            Check("减少文件夹打开动画", draft.Behavior.FolderOpeningAnimationReduced, value =>
            {
                Stage(draft with { Behavior = draft.Behavior with { ReduceFolderOpeningAnimation = value } });
                RefreshSpeed();
            }));
        AddSection(page, "播放速度", speed);
        return page;
    }

    private StackPanel BuildFolderSettings()
    {
        var page = PageHeader("文件夹面板");
        var panelIcons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var panel = new Border { CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 7),
            BorderThickness = new Thickness(1), Child = panelIcons };
        panel.SetResourceReference(Border.BackgroundProperty, "SettingsSurface");
        panel.SetResourceReference(Border.BorderBrushProperty, "SettingsBorder");
        var preview = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Margin = new Thickness(0, 0, 0, 20), Padding = new Thickness(12),
            Child = new Viewbox { Child = panel, Height = 108, StretchDirection = StretchDirection.DownOnly } };
        preview.SetResourceReference(Border.BackgroundProperty, "SettingsPreviewLeft");
        preview.SetResourceReference(Border.BorderBrushProperty, "SettingsBorder");
        AutomationProperties.SetName(preview, "文件夹面板外观预览");
        var sizePreview = new FolderSizePreview { Height = 350, Margin = new Thickness(0, 0, 0, 10) };
        AutomationProperties.SetName(sizePreview, "面板宽度和最大高度预览");

        pageIcons = new CancellationTokenSource();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var samples = new[]
        {
            (Name: "项目资料", Kind: DockItemKind.Folder, Path: Path.Combine(windows, "System32")),
            (Name: "示例文档", Kind: DockItemKind.Document, Path: Path.Combine(windows, "System32", "drivers", "etc", "hosts"))
        };
        var tiles = new List<(StackPanel Tile, Grid Icon)>();
        foreach (var sample in samples)
        {
            var item = new DockItem(Guid.NewGuid(), sample.Name, sample.Kind, new(DockSourceKind.FileSystem, sample.Path),
                new(DockLaunchKind.ShellItem));
            var graphic = ItemGraphic(item, pageIcons.Token, 96, source => sizePreview.SetShellIcon(sample.Kind, source));
            graphic.Margin = new Thickness(0, 0, 0, 4);
            graphic.HorizontalAlignment = HorizontalAlignment.Center;
            var tile = Column();
            var label = Text(sample.Name, 12);
            label.TextAlignment = TextAlignment.Center;
            tile.Children.Add(graphic);
            tile.Children.Add(label);
            panelIcons.Children.Add(tile);
            tiles.Add((tile, graphic));
        }
        void UpdatePreview()
        {
            sizePreview.Layout = draft.Layout;
            var size = draft.Layout.FolderPanelIconSize;
            var gap = draft.Layout.FolderPanelIconSpacing / 2;
            foreach (var (tile, graphic) in tiles)
            {
                ResizePreviewIcon(graphic, size);
                tile.Width = Math.Max(56, size + 40);
                tile.Margin = new Thickness(gap, 0, gap, 0);
            }
        }
        void ChangeLayout(Func<DockLayout, DockLayout> apply)
        {
            if (Stage(draft with { Layout = apply(draft.Layout) })) UpdatePreview();
        }
        UpdatePreview();
        AddSection(page, "面板尺寸", sizePreview,
            Range("面板宽度", DockLayout.MinimumFolderPanelWidth, DockLayout.MaximumFolderPanelWidth,
                draft.Layout.FolderPanelWidthPercent, "%",
                value => ChangeLayout(layout => layout with { FolderPanelWidthPercent = value }),
                "调整网格最多能排几列，以及列表的宽度"),
            Range("面板最大高度", DockLayout.MinimumFolderPanelHeight, DockLayout.MaximumFolderPanelHeight,
                draft.Layout.FolderPanelMaxHeightPercent, "%",
                value => ChangeLayout(layout => layout with { FolderPanelMaxHeightPercent = value }),
                "按屏幕可用高度计算，条目少时自动收紧"));
        AddSection(page, "图标与间距", preview,
            Range("面板图标大小", 12, 96, draft.Layout.FolderPanelIconSize, "DIP",
                value => ChangeLayout(layout => layout with { FolderPanelIconSize = value })),
            Range("面板图标间距", 0, 24, draft.Layout.FolderPanelIconSpacing, "DIP",
                value => ChangeLayout(layout => layout with { FolderPanelIconSpacing = value })));
        AddSection(page, "展开位置",
            Range("面板与 Dock 的距离", 0, DockLayout.MaximumFolderPanelGap, draft.Layout.FolderPanelGap, "DIP",
                value => ChangeLayout(layout => layout with { FolderPanelGap = value })),
            Check("给放大的 Dock 图标留出空间", draft.Layout.FolderPanelAvoidMagnifiedDock,
                value => ChangeLayout(layout => layout with { FolderPanelAvoidMagnifiedDock = value })));

        void Change(Func<DockBehavior, DockBehavior> apply) => Stage(draft with { Behavior = apply(draft.Behavior) });
        var openDelay = Range("悬停打开或切换的等待时间", 0, Math.Max(1200, draft.Behavior.FolderHoverDelayMs), draft.Behavior.FolderHoverDelayMs, "ms",
            value => Change(use => use with { FolderHoverDelayMs = (int)value }));
        var closeDelay = Range("移开后关闭等待", 0, Math.Max(5000, draft.Behavior.FolderLeaveDelayMs), draft.Behavior.FolderLeaveDelayMs, "ms",
            value => Change(use => use with { FolderLeaveDelayMs = (int)value }));
        void UpdateOpenDelay() => openDelay.IsEnabled = draft.Behavior.HoverFolderPreview || draft.Behavior.HoverSwitchHeldFolders;
        UpdateOpenDelay();
        closeDelay.IsEnabled = draft.Behavior.AutoCloseHeldFoldersOnPointerLeave;
        AddSection(page, "悬停与关闭",
            Check("悬停预览顶层文件夹", draft.Behavior.HoverFolderPreview, value =>
            {
                Change(use => use with { HoverFolderPreview = value });
                UpdateOpenDelay();
            }),
            Check("点击打开后可悬停切换文件夹", draft.Behavior.HoverSwitchHeldFolders, value =>
            {
                Change(use => use with { HoverSwitchHeldFolders = value });
                UpdateOpenDelay();
            }),
            openDelay,
            Check("指针移开后关闭点击打开的面板", draft.Behavior.AutoCloseHeldFoldersOnPointerLeave, value =>
            {
                Change(use => use with { AutoCloseHeldFoldersOnPointerLeave = value });
                closeDelay.IsEnabled = draft.Behavior.AutoCloseHeldFoldersOnPointerLeave;
            }),
            closeDelay);
        return page;
    }

    private static void ResizePreviewIcon(Grid graphic, double size)
    {
        graphic.Width = graphic.Height = size;
        ((TextBlock)graphic.Children[0]).FontSize = size * .78;
    }

    private StackPanel BuildSystem()
    {
        var page = PageHeader("启动与备份");
        void Change(Func<DockBehavior, DockBehavior> apply) => Stage(draft with { Behavior = apply(draft.Behavior) });
        var windows = Column();
        windows.Margin = new Thickness(0, 0, 0, 12);
        var login = Check("登录 Windows 时启动泊屿 Dock", startupEdited ? draft.Behavior.StartWithWindows : startup.Enabled == true, value =>
        {
            startupEdited = value != startup.Enabled;
            Change(use => use with { StartWithWindows = startupEdited ? value : edit.Configuration.Behavior.StartWithWindows });
        });
        login.IsEnabled = startup.Enabled.HasValue;
        windows.Children.Add(login);
        windows.Children.Add(Text(startup.Message, 12, muted: true));
        if (startup.NeedsRepair)
        {
            var repair = Actions();
            repair.Children.Add(ActionButton("更新启动位置", () =>
            {
                startupEdited = true;
                Change(use => use with { StartWithWindows = true });
                RenderPage(false);
            }));
            windows.Children.Add(repair);
        }
        AddSection(page, "Windows 登录", windows);
        AddBackupCard(page);
        return page;
    }

    private StackPanel HotkeyField(string label, DockHotkey? keys, Func<DockHotkey?, bool> changed)
    {
        var stack = Column();
        var title = Text(label);
        title.Margin = new Thickness(0, 9, 0, 0);
        stack.Children.Add(title);
        var row = new DockPanel();
        var box = Input(label, HotkeyText.Format(keys));
        box.Margin = new Thickness(0, 4, 8, 7);
        const string example = "例 Ctrl+Alt+F8。仅保存后注册。";
        var hint = Text(example, 12, muted: true);
        var clear = ActionButton("清除", () =>
        {
            box.Text = "";
            ApplyPendingTextEdits();
            hint.Text = example;
        });
        clear.MinHeight = 32;
        clear.VerticalAlignment = VerticalAlignment.Center;
        clear.Margin = new Thickness(0, 4, 0, 7);
        DockPanel.SetDock(clear, System.Windows.Controls.Dock.Right);
        row.Children.Add(clear);
        row.Children.Add(box);
        TrackTextEdit(box, () =>
        {
            if (!HotkeyText.TryParse(box.Text, out DockHotkey? value))
            {
                hint.Text = "无法识别所填组合。请换键或清除。";
                ShowStatus(hint.Text);
                return false;
            }
            if (!changed(value))
                return false;
            box.Text = HotkeyText.Format(value);
            hint.Text = example;
            return true;
        });
        stack.Children.Add(row);
        stack.Children.Add(hint);
        return stack;
    }

    private static FrameworkElement Range(string label, double min, double max, double value, string unit, Action<double> changed,
        string? hint = null)
    {
        string Format(double current) => unit == "%" ? $"{current:0}%" : $"{current:0} {unit}";
        var count = Text(Format(Math.Clamp(value, min, max)), 13, muted: true);
        Typography.SetNumeralAlignment(count, FontNumeralAlignment.Tabular);
        var input = new Slider { Minimum = min, Maximum = max, TickFrequency = 1, IsSnapToTickEnabled = true, Value = value,
            IsMoveToPointEnabled = true, SmallChange = 1, LargeChange = Math.Max(1, Math.Round((max - min) / 20)),
            VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(input, label);
        if (hint is not null) AutomationProperties.SetHelpText(input, hint);
        input.ValueChanged += (_, e) => { count.Text = Format(e.NewValue); changed(e.NewValue); };
        return ControlRow(label, input, count, hint);
    }

    private static Grid ControlRow(string label, FrameworkElement input, TextBlock? value = null, string? hint = null)
    {
        var row = new Grid { MinHeight = hint is null ? 48 : 56 };
        row.ColumnDefinitions.Add(new() { Width = new GridLength(2, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new() { Width = new GridLength(3, GridUnitType.Star) });
        var caption = Column();
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.Margin = new Thickness(0, 3, 12, 3);
        caption.Children.Add(Text(label));
        if (hint is not null) caption.Children.Add(Text(hint, 12, muted: true));
        row.Children.Add(caption);
        input.Margin = new Thickness(0);
        input.VerticalAlignment = VerticalAlignment.Center;
        var control = new Grid();
        control.ColumnDefinitions.Add(new());
        control.Children.Add(input);
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        if (value is null)
        {
            input.MaxWidth = 210;
            input.HorizontalAlignment = HorizontalAlignment.Stretch;
            control.HorizontalAlignment = HorizontalAlignment.Right;
            control.Width = 210;
        }
        else
        {
            control.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            value.HorizontalAlignment = HorizontalAlignment.Right;
            value.VerticalAlignment = VerticalAlignment.Center;
            value.Margin = new Thickness(12, 0, 0, 0);
            value.MinWidth = 54;
            value.TextAlignment = TextAlignment.Right;
            Grid.SetColumn(value, 1);
            control.Children.Add(value);
        }
        return row;
    }

    private string[] PickFiles()
    {
        var dialog = new OpenFileDialog { Multiselect = true, DereferenceLinks = false, Filter = "所有文件 (*.*)|*.*" };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : [];
    }

    private string[] PickFolders()
    {
        var dialog = new OpenFolderDialog { Multiselect = true, DereferenceLinks = false };
        return dialog.ShowDialog(this) == true ? dialog.FolderNames : [];
    }

    private void AddPaths(IEnumerable<string> paths)
    {
        var items = draft.Items.ToBuilder();
        var pathsOnDock = items.Select(item => item.Source.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string path in paths)
        {
            if (DockFileItems.FromPath(path) is not { } item || !pathsOnDock.Add(item.Source.Path))
                continue;
            items.Add(item);
            selectedItem = item.Id;
        }
        if (items.Count != draft.Items.Length) MutateItems(items.ToImmutable());
    }

    private void ConfigureDrag(ListBox list)
    {
        list.AllowDrop = true;
        Point start = default;
        DockItem? picked = null;
        list.PreviewMouseLeftButtonDown += (_, e) =>
        {
            start = e.GetPosition(list);
            picked = RowUnder(list, e.OriginalSource)?.Tag as DockItem;
        };
        list.PreviewMouseMove += (_, e) =>
        {
            Point to = e.GetPosition(list);
            if (e.LeftButton != MouseButtonState.Pressed || picked is null ||
                Math.Abs(to.X - start.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(to.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var data = new DataObject(ReorderFormat, picked.Id.ToString("D"));
            picked = null;
            DragDrop.DoDragDrop(list, data, DragDropEffects.Move);
        };
        list.PreviewDragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(ReorderFormat) ? DragDropEffects.Move :
                e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        list.Drop += (_, e) =>
        {
            if (e.Data.GetData(ReorderFormat) is string id && Guid.TryParse(id, out Guid itemId))
            {
                int index = RowUnder(list, e.OriginalSource)?.Tag is DockItem target ? IndexOf(target.Id) : draft.Items.Length - 1;
                Move(itemId, index);
            }
            else if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) AddPaths(paths);
            e.Handled = true;
        };
    }

    private static ListBoxItem? RowUnder(ListBox list, object? source) => source is DependencyObject origin
        ? ItemsControl.ContainerFromElement(list, origin) as ListBoxItem : null;

    private int IndexOf(Guid id) => Array.FindIndex(draft.Items.ToArray(), item => item.Id == id);
    private DockItem Find(Guid id) => draft.Items.First(item => item.Id == id);

    private bool ChangeItem(Guid id, Func<DockItem, DockItem> apply)
    {
        int index = IndexOf(id);
        if (index < 0)
            return false;

        DockItem previous = draft.Items[index];
        DockItem updated = apply(previous);
        return updated == previous || Stage(draft with { Items = draft.Items.SetItem(index, updated) });
    }

    private void MutateItems(System.Collections.Immutable.ImmutableArray<DockItem> items)
    {
        if (Stage(draft with { Items = items })) RenderPage(resetScroll: false);
    }

    private void Move(Guid id, int index)
    {
        int from = IndexOf(id);
        if (from < 0 || index < 0 || index >= draft.Items.Length || from == index) return;
        selectedItem = id;
        MutateItems(draft.Items.RemoveAt(from).Insert(index, draft.Items[from]));
    }

    private static bool TryUpdateSource(DockItem old, string text, out DockItem updated)
    {
        updated = old;
        string value = text.Trim();
        if (old.Source.Kind == DockSourceKind.KnownLocation) return false;
        if (old.Source.Kind == DockSourceKind.Url)
        {
            if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.IsFile) return false;
        }
        else if (!Path.IsPathFullyQualified(value)) return false;

        var launch = old.Launch;
        if (launch.Kind == DockLaunchKind.Url || launch.Kind == DockLaunchKind.Program &&
            string.Equals(launch.Target, old.Source.Path, StringComparison.OrdinalIgnoreCase))
            launch = launch with { Target = value };
        updated = old with { Source = old.Source with { Path = value }, Launch = launch };
        return true;
    }

    private static string KindText(DockItemKind kind) => kind switch
    {
        DockItemKind.Application => "程序", DockItemKind.Shortcut => "快捷方式", DockItemKind.InternetShortcut => "网址快捷方式",
        DockItemKind.Document => "文档", DockItemKind.Folder => "文件夹", _ => "系统位置"
    };
}
