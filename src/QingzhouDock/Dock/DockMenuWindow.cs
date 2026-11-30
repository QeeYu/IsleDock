using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using QingzhouDock.Infrastructure;
using QingzhouDock.Services;

namespace QingzhouDock.Dock;

internal sealed record DockMenuItem(string Title, Action? Click = null, bool Enabled = true,
    IReadOnlyList<DockMenuItem>? Children = null, bool Checked = false,
    Action? Prepare = null, bool CloseBeforeClick = true);

// This independent window owns focus only while the menu is in use. A WPF
// ContextMenu would put the Explorer-hosted Dock into mouse capture and menu mode.
internal sealed class DockMenuWindow : Window
{
    private readonly Popup submenu = new() { Placement = PlacementMode.Right, AllowsTransparency = true, StaysOpen = true };
    private readonly StackPanel rows;
    private readonly Brush surface;
    private readonly Brush text;
    private readonly Brush edge;
    private readonly Brush selection;
    private readonly Brush selectionText;
    private readonly ControlTemplate rowTemplate;
    private readonly bool animate;
    private WindowsMouseDownWatch? outsideClick;
    private Button? submenuOwner;
    private bool closing;

    internal DockMenuWindow(IReadOnlyList<DockMenuItem?> items, FontFamily font, double fontSize, bool dark, bool reduceMotion)
    {
        Title = "轻舟 Dock";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        FontFamily = font;
        FontSize = fontSize;
        SizeToContent = SizeToContent.WidthAndHeight;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        animate = !reduceMotion && SystemParameters.MenuAnimation;
        if (SystemParameters.HighContrast)
        {
            surface = SystemColors.MenuBrush;
            text = SystemColors.MenuTextBrush;
            edge = SystemColors.WindowTextBrush;
            selection = SystemColors.HighlightBrush;
            selectionText = SystemColors.HighlightTextBrush;
        }
        else
        {
            surface = dark ? Solid(0x2C2C2C) : Solid(0xFAFAFA);
            text = dark ? Brushes.White : Solid(0x1B1B1B);
            edge = dark ? Solid(0x484848) : Solid(0xD6D6D6);
            selection = dark ? Solid(0x404040) : Solid(0xECECEC);
            selectionText = text;
        }
        rowTemplate = CreateRowTemplate();
        submenu.PopupAnimation = animate ? PopupAnimation.Fade : PopupAnimation.None;
        Content = MenuCard(items, out rows);
        PreviewKeyDown += MenuKeyDown;
        Deactivated += (_, _) => Dismiss();
        Loaded += (_, _) => Focus();
    }

    internal bool IsOpen => IsVisible && !closing;

    internal void ShowAt(ScreenPixelPoint point, ScreenPixelRect workArea, uint dpi)
    {
        var content = (FrameworkElement)Content;
        content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        double scale = dpi / 96d;
        int width = (int)Math.Ceiling(content.DesiredSize.Width * scale);
        int height = (int)Math.Ceiling(content.DesiredSize.Height * scale);
        int left = Math.Clamp(point.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - width));
        int top = point.Y + height <= workArea.Bottom ? point.Y : point.Y - height;
        top = Math.Clamp(top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - height));
        Left = left / scale;
        Top = top / scale;
        nint handle = new WindowInteropHelper(this).EnsureHandle();
        const uint keepSizeOrderAndActivation = 0x0015;
        _ = SetWindowPos(handle, 0, left, top, 0, 0, keepSizeOrderAndActivation);
        if (animate)
            content.Opacity = 0;
        Show();
        if (!IsOpen)
            return;
        _ = SetWindowPos(handle, 0, left, top, 0, 0, keepSizeOrderAndActivation);
        if (animate)
        {
            content.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(95))
            {
                FillBehavior = FillBehavior.Stop
            });
            content.Opacity = 1;
        }

        // A click on the desktop, taskbar, or another Dock slot may leave the menu active.
        // The hook queues work only. Window bounds are checked after it returns.
        outsideClick = new WindowsMouseDownWatch(p => Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsOpen && !ContainsPoint(handle, p) &&
                !(submenu.Child is { } child && PresentationSource.FromVisual(child) is HwndSource popup && ContainsPoint(popup.Handle, p)))
                Dismiss();
        }));
        if (!IsActive)
            _ = Activate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        closing = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        CloseSubmenu();
        outsideClick?.Dispose();
        outsideClick = null;
        base.OnClosed(e);
    }

    private Border MenuCard(IEnumerable<DockMenuItem?> items, out StackPanel panel)
    {
        panel = new StackPanel();
        KeyboardNavigation.SetTabNavigation(panel, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(panel, KeyboardNavigationMode.Cycle);
        foreach (DockMenuItem? item in items)
            panel.Children.Add(item is null
                ? new Border { Height = 1, Background = edge, Margin = new(5, 3, 5, 3) }
                : MakeRow(item));
        return new Border
        {
            Background = surface, BorderBrush = edge, BorderThickness = new(1), CornerRadius = new(7),
            Padding = new(4), MinWidth = 172, Child = panel
        };
    }

    private Button MakeRow(DockMenuItem item)
    {
        var label = new Grid();
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        label.ColumnDefinitions.Add(new ColumnDefinition());
        label.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
        var title = new TextBlock { Text = item.Title, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(title, 1);
        label.Children.Add(title);
        if (item.Checked)
            label.Children.Add(new TextBlock { Text = "✓", VerticalAlignment = VerticalAlignment.Center });
        if (item.Children is not null)
        {
            var chevron = new TextBlock { Text = "›", HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(chevron, 2);
            label.Children.Add(chevron);
        }

        var button = new Button
        {
            Content = label, IsEnabled = item.Enabled, Background = Brushes.Transparent, Foreground = text,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, Template = rowTemplate, Height = 28,
            Padding = new(7, 0, 7, 0), FocusVisualStyle = null, FontFamily = FontFamily, FontSize = FontSize
        };
        AutomationProperties.SetName(button, item.Title);
        if (item.Prepare is { } prepare)
        {
            button.MouseEnter += (_, _) => prepare();
            button.GotKeyboardFocus += (_, _) => prepare();
        }
        button.MouseEnter += (_, _) =>
        {
            if (!rows.Children.Contains(button))
                return;
            if (item.Children is { } children)
                OpenSubmenu(button, children, focus: false);
            else
                CloseSubmenu();
        };
        button.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Right || item.Children is not { } children)
                return;
            e.Handled = true;
            OpenSubmenu(button, children, focus: true);
        };
        button.Click += (_, _) =>
        {
            if (item.Children is { } children)
            {
                OpenSubmenu(button, children, focus: true);
                return;
            }
            if (item.CloseBeforeClick)
                Dismiss();
            item.Click?.Invoke();
        };
        return button;
    }

    private ControlTemplate CreateRowTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border), "Row");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(4));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(BackgroundProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter), "Label");
        presenter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        var template = new ControlTemplate(typeof(Button)) { VisualTree = border };
        foreach (DependencyProperty property in new[] { IsMouseOverProperty, IsKeyboardFocusedProperty })
        {
            var highlight = new Trigger { Property = property, Value = true };
            highlight.Setters.Add(new Setter(Border.BackgroundProperty, selection, "Row"));
            highlight.Setters.Add(new Setter(TextElement.ForegroundProperty, selectionText, "Label"));
            template.Triggers.Add(highlight);
        }
        var disabled = new Trigger { Property = IsEnabledProperty, Value = false };
        disabled.Setters.Add(new Setter(OpacityProperty, 0.42));
        template.Triggers.Add(disabled);
        return template;
    }

    private void OpenSubmenu(Button owner, IReadOnlyList<DockMenuItem> children, bool focus)
    {
        if (!IsOpen)
            return;
        if (submenuOwner != owner)
        {
            CloseSubmenu();
            submenuOwner = owner;
            submenu.PlacementTarget = owner;
            var card = MenuCard(children, out _);
            card.PreviewKeyDown += MenuKeyDown;
            submenu.Child = card;
            submenu.IsOpen = true;
        }
        if (focus)
            submenu.Child?.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void CloseSubmenu()
    {
        submenu.IsOpen = false;
        submenu.Child = null;
        submenuOwner = null;
    }

    private void MenuKeyDown(object sender, KeyEventArgs e)
    {
        if (submenuOwner is { } owner && e.Key is Key.Left or Key.Escape)
        {
            e.Handled = true;
            CloseSubmenu();
            owner.Focus();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Dismiss();
        }
        else if (e.Key is Key.Up or Key.Down && ReferenceEquals(Keyboard.FocusedElement, this))
        {
            e.Handled = true;
            rows.MoveFocus(new TraversalRequest(e.Key == Key.Up ? FocusNavigationDirection.Last : FocusNavigationDirection.First));
        }
    }

    private static bool ContainsPoint(nint handle, ScreenPixelPoint point) => GetWindowRect(handle, out var rect) &&
        point.X >= rect.Left && point.X < rect.Right && point.Y >= rect.Top && point.Y < rect.Bottom;

    private void Dismiss()
    {
        if (IsOpen)
            Close();
    }

    private static SolidColorBrush Solid(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(nint window, out NativeRect bounds);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeRect(int Left, int Top, int Right, int Bottom);
}
