using Microsoft.Win32;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using QingzhouDock.Services;
using WpfDock = System.Windows.Controls.Dock;

namespace QingzhouDock.FolderPanel;

internal sealed partial class FolderPanelWindow : Window
{
    internal const string TileStyle = "FolderPanelTileStyle";
    internal const string ForegroundColor = "FolderPanelText";
    internal const string SelectionColor = "FolderPanelSelectionOutline";
    private const string SurfaceColor = "FolderPanelSurface";
    private const string ControlColor = "FolderPanelControl";
    private const string BorderColor = "FolderPanelBorder";
    internal const string MutedColor = "FolderPanelMutedText";
    private const string HoverColor = "FolderPanelHover";
    private const string PressColor = "FolderPanelPressed";
    private const string AccentColor = "FolderPanelAccent";
    private const int MaxSoftwareCachePixels = 2048;
    private static readonly BitmapCache OpeningCache = CreateOpeningCache();

    private readonly Grid openingVisual = new();
    private readonly Grid shadow = new() { IsHitTestVisible = false };
    private readonly Grid titleHost = new() { ClipToBounds = true };
    private readonly TextBlock status = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis,
        VerticalAlignment = VerticalAlignment.Center, Margin = new(3, 0, 3, 0) };
    private readonly TextBlock empty = new() { FontSize = 12, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock placeholder = new() { Text = "筛选当前文件夹", IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button retry;
    private readonly Button back;
    private readonly Button openExplorer;
    private readonly Button openSearch;
    private readonly RowDefinition searchRow = new() { Height = new GridLength(0) };
    private readonly RowDefinition statusRow = new() { Height = new GridLength(0) };
    private readonly Border surface = new() { CornerRadius = new(8), BorderThickness = new(FolderPanelPlacement.FrameBorder),
        Padding = new(FolderPanelPlacement.FramePadding), Margin = new(FolderPanelPlacement.FrameMargin) };
    private readonly Border ancestorChoices = new() { CornerRadius = new(8), BorderThickness = new(1),
        Padding = new Thickness(4), Visibility = Visibility.Collapsed };
    private Border? searchField;
    private AnimationClock? openingClock;
    private DispatcherOperation? pendingReveal;
    private bool waitingToReveal;
    private bool animateReveal;
    private bool attachedToDesktop;
    private bool heldOnDesktop;

    internal FolderPanelWindow(IShellIconService icons)
    {
        Title = "轻舟 Dock 文件夹";
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = new FontFamily("Segoe UI Variable, Microsoft YaHei UI, Segoe UI");
        FontSize = 13;
        UseLayoutRounding = true;
        SetResourceReference(ForegroundProperty, ForegroundColor);
        Resources[TileStyle] = BuildButtonStyle();
        surface.SetResourceReference(Border.BackgroundProperty, SurfaceColor);
        surface.SetResourceReference(Border.BorderBrushProperty, BorderColor);

        Viewport = new(icons);
        Search = new() { VerticalContentAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(0),
            Padding = new Thickness(0), Background = Brushes.Transparent, MinHeight = 25 };
        ContextMenuService.SetIsEnabled(Search, false);
        Search.SetResourceReference(Control.ForegroundProperty, ForegroundColor);
        AutomationProperties.SetName(Search, "筛选当前文件夹");
        placeholder.SetResourceReference(TextBlock.ForegroundProperty, MutedColor);
        status.SetResourceReference(TextBlock.ForegroundProperty, MutedColor);
        empty.SetResourceReference(TextBlock.ForegroundProperty, MutedColor);

        back = ToolbarButton("\uE72B", "返回上一级", 29);
        back.Click += (_, _) => BackRequested?.Invoke();
        openExplorer = ToolbarButton("\uE838", "在资源管理器中打开", 31);
        openExplorer.Click += (_, _) => ExplorerRequested?.Invoke();
        openSearch = ToolbarButton("\uE721", "筛选当前文件夹", 29);
        openSearch.Click += (_, _) => SearchRequested?.Invoke();
        retry = PlainButton("重试", "重试读取文件夹");
        retry.Height = 25;
        retry.Click += (_, _) => RetryRequested?.Invoke();
        Content = BuildUi();
        SizeChanged += (_, _) => CloseBreadcrumbMenu();
    }

    internal event Action<int>? BreadcrumbRequested;
    internal event Action? BackRequested;
    internal event Action? ExplorerRequested;
    internal event Action? SearchRequested;
    internal event Action? RetryRequested;
    internal event Action<bool>? BreadcrumbMenuChanged;
    internal FolderViewport Viewport { get; }
    internal TextBox Search { get; }
    internal bool IsSearchVisible => searchRow.Height.Value > 0;
    internal bool IsStatusVisible => statusRow.Height.Value > 0;
    internal string EmptyMessage => empty.Text;
    internal bool IsPointerOverBreadcrumbMenu => ancestorChoices.IsMouseOver;
    internal bool IsOpeningAnimated => openingClock is not null || waitingToReveal && animateReveal;
    internal void FocusSearchEntry() => (IsSearchVisible ? (Control)Search : openSearch).Focus();
    internal nint Handle => new WindowInteropHelper(this).Handle;

    internal void WarmUp()
    {
        new WindowInteropHelper(this).EnsureHandle();
        openingVisual.Measure(new Size(240, 140));
    }

    internal void PrepareOpening(bool reduceMotion)
    {
        StopOpeningAnimation();
        waitingToReveal = true;
        animateReveal = !reduceMotion && SystemParameters.ClientAreaAnimation;
        openingVisual.Opacity = animateReveal ? 0 : 1;
    }

    internal void RevealOpening()
    {
        if (!waitingToReveal || pendingReveal is not null)
            return;
        if (!animateReveal)
        {
            StopOpeningAnimation();
            return;
        }
        // Keep the base opacity at zero until the laid-out visual starts its fade.
        pendingReveal = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            pendingReveal = null;
            waitingToReveal = false;
            var transition = new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
            {
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
            };
            openingClock = transition.CreateClock();
            openingClock.Completed += OpeningCompleted;
            var dpi = VisualTreeHelper.GetDpi(openingVisual);
            if (openingVisual.ActualWidth * dpi.DpiScaleX <= MaxSoftwareCachePixels &&
                openingVisual.ActualHeight * dpi.DpiScaleY <= MaxSoftwareCachePixels)
                openingVisual.CacheMode = OpeningCache;
            openingVisual.ApplyAnimationClock(OpacityProperty, openingClock);
        }));
    }

    private void OpeningCompleted(object? sender, EventArgs e) => StopOpeningAnimation();

    internal void DisableOpeningMotion() => StopOpeningAnimation();

    internal void StopOpeningAnimation()
    {
        waitingToReveal = false;
        animateReveal = false;
        pendingReveal?.Abort();
        pendingReveal = null;
        openingVisual.Opacity = 1;
        if (openingClock is not null)
        {
            openingClock.Completed -= OpeningCompleted;
            openingClock = null;
            openingVisual.ApplyAnimationClock(OpacityProperty, null);
            openingVisual.CacheMode = null;
        }
    }

    private static BitmapCache CreateOpeningCache()
    {
        var cache = new BitmapCache { SnapsToDevicePixels = true };
        cache.Freeze();
        return cache;
    }

    internal bool MoveTo(FolderPanelPlacement placement, bool attachToDesktop, bool raise = false)
    {
        attachedToDesktop = attachToDesktop;
        // WPF follows the native size from WM_SIZE. Setting Width and Height separately would resize twice more.
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (attachToDesktop)
            return DesktopWindowLayer.TryAttach(hwnd, preserveVisibility: IsVisible) && DesktopWindowLayer.TryPosition(hwnd, placement.Bounds, show: IsVisible);
        return DesktopWindowLayer.TryPlaceForegroundPanel(hwnd, placement.Bounds, raise);
    }

    internal bool ConfirmShownPosition(FolderPanelPlacement placement, bool raise)
    {
        var hwnd = Handle;
        var atBounds = PanelNative.IsAtBounds(hwnd, placement.Bounds);
        if (attachedToDesktop)
            return atBounds && DesktopWindowLayer.IsAtDesktopOrder(hwnd) ||
                DesktopWindowLayer.TryAttach(hwnd, preserveVisibility: true) && DesktopWindowLayer.TryPosition(hwnd, placement.Bounds);
        return !raise && atBounds || DesktopWindowLayer.TryPlaceForegroundPanel(hwnd, placement.Bounds, raise);
    }

    internal bool SetHeld(bool held, bool attachToDesktop, bool focus = true)
    {
        if (Handle == 0)
            return false;
        attachedToDesktop = attachToDesktop;
        heldOnDesktop = held && attachToDesktop;
        var canActivate = held && (!attachToDesktop || DesktopWindowLayer.HasDesktopForeground());
        PanelNative.SetNoActivate(Handle, !canActivate);
        if (!held || !IsVisible || !focus)
            return false;
        if (!attachToDesktop)
            return Activate();
        return canActivate && PanelNative.Focus(Handle);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        HwndSource.FromHwnd(Handle)?.AddHook(WindowMessage);
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int mouseActivate = 0x0021;
        const int noActivate = 3;
        if (message != mouseActivate || !attachedToDesktop)
            return 0;

        var canActivate = heldOnDesktop && DesktopWindowLayer.HasDesktopForeground();
        PanelNative.SetNoActivate(hwnd, !canActivate);
        handled = !canActivate;
        return handled ? noActivate : 0;
    }

    internal void CloseBreadcrumbMenu()
    {
        if (ancestorChoices.Visibility != Visibility.Visible)
            return;
        ancestorChoices.Visibility = Visibility.Collapsed;
        ancestorChoices.Child = null;
        BreadcrumbMenuChanged?.Invoke(false);
    }

    internal void SetPath(IReadOnlyList<string> frames, bool showBackAtRoot)
    {
        CloseBreadcrumbMenu();
        back.Visibility = frames.Count > 1 || showBackAtRoot ? Visibility.Visible : Visibility.Collapsed;
        titleHost.Children.Clear();
        var title = frames[^1];
        var label = PathLabel(title);
        label.FontSize = 14;
        label.FontWeight = FontWeights.SemiBold;
        label.Margin = new Thickness(3, 0, 0, 0);
        if (frames.Count == 1)
        {
            titleHost.Children.Add(label);
            return;
        }

        var pathSelector = new DockPanel();
        var chevron = new TextBlock { Text = "⌄", FontSize = 11, Margin = new Thickness(4, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(chevron, WpfDock.Right);
        pathSelector.Children.Add(chevron);
        pathSelector.Children.Add(label);
        var button = PlainButton(pathSelector, $"{title} · 选择上级目录");
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(0, 0, 4, 0);
        button.Click += (_, _) => ToggleAncestorChoices(frames);
        titleHost.Children.Add(button);
    }

    private TextBlock PathLabel(string name)
    {
        return new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    }

    internal void SetSearchVisible(bool visible)
    {
        searchRow.Height = new GridLength(visible ? FolderPanelPlacement.SearchHeight : 0);
        searchField!.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        openSearch.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void Present(string? statusText, string? emptyText, bool showRetry)
    {
        status.Text = statusText ?? "";
        status.Visibility = statusText is null ? Visibility.Collapsed : Visibility.Visible;
        statusRow.Height = new GridLength(statusText is null ? 0 : FolderPanelPlacement.StatusHeight);
        empty.Text = emptyText ?? "";
        empty.Visibility = emptyText is null ? Visibility.Collapsed : Visibility.Visible;
        retry.Visibility = showRetry ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ApplyPalette(DockTheme theme)
    {
        var contrast = SystemParameters.HighContrast;
        var dark = theme == DockTheme.Dark || theme == DockTheme.System && IsSystemDark();
        Resources[SurfaceColor] = contrast ? SystemColors.WindowBrush : Brush(dark ? 0x232323 : 0xFAFAFA);
        Resources[ControlColor] = contrast ? SystemColors.WindowBrush : Brush(dark ? 0x303030 : 0xFFFFFF);
        Resources[ForegroundColor] = contrast ? SystemColors.WindowTextBrush : Brush(dark ? 0xF5F5F5 : 0x1A1A1A);
        Resources[MutedColor] = contrast ? SystemColors.WindowTextBrush : Brush(dark ? 0xBFBFBF : 0x5B5B5B);
        Resources[BorderColor] = contrast ? SystemColors.WindowTextBrush : Brush(dark ? 0x484848 : 0xD9D9D9);
        Resources[SelectionColor] = contrast ? SystemColors.HighlightBrush : Brush(dark ? 0x8E8E8E : 0x727272);
        Resources[HoverColor] = contrast ? SystemColors.ControlLightBrush : Brush(dark ? 0x363636 : 0xEDEDED);
        Resources[PressColor] = contrast ? SystemColors.ControlLightBrush : Brush(dark ? 0x404040 : 0xE1E1E1);
        Resources[AccentColor] = contrast ? SystemColors.HighlightBrush : AccentBrush(dark);
        shadow.Visibility = contrast ? Visibility.Collapsed : Visibility.Visible;
    }

    private UIElement BuildUi()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new() { Height = new GridLength(FolderPanelPlacement.ToolbarHeight) });
        grid.RowDefinitions.Add(searchRow);
        grid.RowDefinitions.Add(statusRow);
        grid.RowDefinitions.Add(new());
        surface.Child = grid;

        var toolbar = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(back, WpfDock.Left);
        DockPanel.SetDock(openExplorer, WpfDock.Right);
        DockPanel.SetDock(openSearch, WpfDock.Right);
        toolbar.Children.Add(back);
        toolbar.Children.Add(openExplorer);
        toolbar.Children.Add(openSearch);
        toolbar.Children.Add(titleHost);
        grid.Children.Add(toolbar);
        searchField = BuildFilter();
        searchField.Visibility = Visibility.Collapsed;
        Grid.SetRow(searchField, 1);
        grid.Children.Add(searchField);
        Grid.SetRow(status, 2);
        status.Visibility = Visibility.Collapsed;
        grid.Children.Add(status);
        Grid.SetRow(Viewport, 3);
        grid.Children.Add(Viewport);

        var emptyPanel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        emptyPanel.Children.Add(empty);
        emptyPanel.Children.Add(retry);
        Grid.SetRow(emptyPanel, 3);
        grid.Children.Add(emptyPanel);

        ancestorChoices.SetResourceReference(Border.BackgroundProperty, SurfaceColor);
        ancestorChoices.SetResourceReference(Border.BorderBrushProperty, BorderColor);
        Grid.SetRow(ancestorChoices, 1);
        Grid.SetRowSpan(ancestorChoices, 3);
        grid.Children.Add(ancestorChoices);
        AddFileMenuSurface(grid);

        // Draw only the narrow shadow around the frame. A blur effect would composite the whole panel.
        shadow.Children.Add(ShadowOutline(8, new Thickness(0, 1, 0, 0), 12));
        shadow.Children.Add(ShadowOutline(13, new Thickness(1, 2, 1, 1), 11));
        shadow.Children.Add(ShadowOutline(20, new Thickness(2, 3, 2, 2), 10));
        openingVisual.Children.Add(shadow);
        openingVisual.Children.Add(surface);
        return openingVisual;
    }

    private static Border ShadowOutline(byte alpha, Thickness margin, double radius)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, 0, 0, 0));
        brush.Freeze();
        return new Border { Margin = margin, CornerRadius = new(radius), BorderThickness = new(2), BorderBrush = brush };
    }

    private Border BuildFilter()
    {
        var filterBorder = new Border { CornerRadius = new(4), BorderThickness = new(1),
            Margin = new Thickness(0, 2, 0, 3), Padding = new Thickness(7, 0, 4, 0) };
        filterBorder.SetResourceReference(Border.BackgroundProperty, ControlColor);
        filterBorder.SetResourceReference(Border.BorderBrushProperty, BorderColor);
        Search.IsKeyboardFocusWithinChanged += (_, _) =>
            filterBorder.SetResourceReference(Border.BorderBrushProperty, Search.IsKeyboardFocusWithin ? AccentColor : BorderColor);
        var row = new DockPanel { LastChildFill = true };
        var glyph = new TextBlock { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Text = "\uE721",
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 7, 0), FontSize = 11 };
        row.Children.Add(glyph);
        var clear = ToolbarButton("\uE711", "清除筛选", 23);
        clear.Visibility = Visibility.Collapsed;
        clear.Click += (_, _) => { Search.Clear(); Search.Focus(); };
        DockPanel.SetDock(clear, WpfDock.Right);
        row.Children.Add(clear);
        var field = new Grid();
        field.Children.Add(Search);
        field.Children.Add(placeholder);
        row.Children.Add(field);
        filterBorder.Child = row;
        Search.TextChanged += (_, _) =>
        {
            placeholder.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            clear.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        };
        return filterBorder;
    }

    private void ToggleAncestorChoices(IReadOnlyList<string> frames)
    {
        if (ancestorChoices.Visibility == Visibility.Visible)
        {
            CloseBreadcrumbMenu();
            return;
        }
        var choices = new StackPanel();
        for (var index = 0; index < frames.Count - 1; index++)
        {
            var position = index;
            var entry = PlainButton(PathLabel(frames[index]), $"返回 {frames[index]}");
            entry.HorizontalContentAlignment = HorizontalAlignment.Left;
            entry.MinHeight = 30;
            entry.Click += (_, _) =>
            {
                CloseBreadcrumbMenu();
                BreadcrumbRequested?.Invoke(position);
            };
            choices.Children.Add(entry);
        }
        ancestorChoices.Child = new ScrollViewer { Content = choices, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        ancestorChoices.Visibility = Visibility.Visible;
        BreadcrumbMenuChanged?.Invoke(true);
        if (choices.Children.Count > 0)
            choices.Children[0].Focus();
    }

    private Button ToolbarButton(string glyph, string meaning, double width)
    {
        var button = PlainButton(glyph, meaning);
        button.Width = width;
        button.FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
        button.FontSize = 12;
        return button;
    }

    private Button PlainButton(object content, string meaning)
    {
        var button = new Button { Content = content, Background = Brushes.Transparent, BorderThickness = new(0),
            Padding = new Thickness(4, 0, 4, 0) };
        button.SetResourceReference(StyleProperty, TileStyle);
        button.SetResourceReference(ForegroundProperty, ForegroundColor);
        AutomationProperties.SetName(button, meaning);
        return button;
    }

    private static Style BuildButtonStyle()
    {
        var border = new FrameworkElementFactory(typeof(Border), "outline");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(MarginProperty, new TemplateBindingExtension(Control.PaddingProperty));
        presenter.SetValue(HorizontalAlignmentProperty, new TemplateBindingExtension(Control.HorizontalContentAlignmentProperty));
        presenter.SetValue(VerticalAlignmentProperty, new TemplateBindingExtension(Control.VerticalContentAlignmentProperty));
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        template.Triggers.Add(ColorTrigger(IsMouseOverProperty, HoverColor, Border.BackgroundProperty));
        template.Triggers.Add(ColorTrigger(System.Windows.Controls.Primitives.ButtonBase.IsPressedProperty, PressColor, Border.BackgroundProperty));
        template.Triggers.Add(ColorTrigger(IsKeyboardFocusedProperty, AccentColor, Border.BorderBrushProperty));
        var style = new Style(typeof(Button));
        style.Setters.Add(new Setter(TemplateProperty, template));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        return style;
    }

    private static Trigger ColorTrigger(DependencyProperty flag, string key, DependencyProperty property)
    {
        var trigger = new Trigger { Property = flag, Value = true };
        trigger.Setters.Add(new Setter(property, new DynamicResourceExtension(key), "outline"));
        return trigger;
    }

    private static SolidColorBrush Brush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static SolidColorBrush AccentBrush(bool dark)
    {
        var accent = SystemParameters.WindowGlassColor;
        var lightness = (accent.R * .2126 + accent.G * .7152 + accent.B * .0722) / 255;
        var blend = dark && lightness < .28 || !dark && lightness > .72 ? .64 : .36;
        var contrast = dark ? 255 : 0;
        int Channel(byte component) => (int)Math.Round(component * (1 - blend) + contrast * blend);
        return Brush((Channel(accent.R) << 16) | (Channel(accent.G) << 8) | Channel(accent.B));
    }

    private static bool IsSystemDark()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }
}
