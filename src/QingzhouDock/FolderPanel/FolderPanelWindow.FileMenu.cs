using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Effects;
using QingzhouDock.Services;

namespace QingzhouDock.FolderPanel;

internal enum FolderFileCommand { Open, Locate, RunAs, NewWindow, Properties, Cut, Copy, Recycle, MoreOptions }

internal sealed partial class FolderPanelWindow
{
    private readonly Popup fileMenu = new()
    {
        AllowsTransparency = true,
        Placement = PlacementMode.RelativePoint,
        PopupAnimation = PopupAnimation.None,
        StaysOpen = true
    };

    internal event Action? FileMenuDismissRequested;
    internal event Action<FolderFileCommand>? FileCommandRequested;

    private void AddFileMenuSurface(Grid grid)
    {
        fileMenu.PlacementTarget = surface;
        grid.Children.Add(fileMenu);
    }

    internal bool IsFileMenuInput(nint target) => IsPopupInput(fileMenu, target) || IsPopupInput(toolbarMenu, target);

    private static bool IsPopupInput(Popup popup, nint target) => popup.IsOpen && popup.Child is { } child &&
        PresentationSource.FromVisual(child) is HwndSource host && PanelNative.IsInputFor(target, host.Handle);
    internal bool IsPointerOverFileMenu => fileMenu.Child is { IsMouseOver: true };

    internal void ShowFileMenu(ScreenPixelPoint position, bool supportsFileActions, bool canLocate, bool canRunAs,
        bool canOpenNewWindow, bool canShowMore, Action? prepareMore = null)
    {
        CloseBreadcrumbMenu();
        ClearFileMenu();
        var card = CreateMenuCard(180);
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(card, KeyboardNavigationMode.Cycle);
        card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape)
                return;
            e.Handled = true;
            FileMenuDismissRequested?.Invoke();
        };
        var commands = new StackPanel();
        card.Child = commands;

        var open = TextCommand("\uE8E5", "打开", FolderFileCommand.Open);
        commands.Children.Add(open);
        if (canLocate)
            commands.Children.Add(TextCommand("\uE838", "打开文件所在位置", FolderFileCommand.Locate));
        if (canRunAs)
            commands.Children.Add(TextCommand("\uE72E", "以管理员身份打开", FolderFileCommand.RunAs));
        if (canOpenNewWindow)
            commands.Children.Add(TextCommand("\uE8A7", "打开新窗口", FolderFileCommand.NewWindow));
        var properties = TextCommand("\uE946", "属性", FolderFileCommand.Properties);
        properties.IsEnabled = supportsFileActions;
        commands.Children.Add(properties);

        AddSeparator(commands);
        var fileTools = new UniformGrid { Rows = 1 };
        var cut = IconCommand("\uE8C6", "剪切", "剪切", FolderFileCommand.Cut);
        cut.IsEnabled = supportsFileActions;
        fileTools.Children.Add(cut);
        var copy = IconCommand("\uE8C8", "复制", "复制", FolderFileCommand.Copy);
        copy.IsEnabled = supportsFileActions;
        fileTools.Children.Add(copy);
        var recycle = IconCommand("\uE74D", "回收", "移到回收站", FolderFileCommand.Recycle);
        recycle.IsEnabled = supportsFileActions;
        fileTools.Children.Add(recycle);
        commands.Children.Add(fileTools);
        if (canShowMore)
        {
            AddSeparator(commands);
            var more = TextCommand("\uE712", "显示更多选项", FolderFileCommand.MoreOptions);
            if (prepareMore is not null)
            {
                more.MouseEnter += (_, _) => prepareMore();
                more.GotKeyboardFocus += (_, _) => prepareMore();
            }
            commands.Children.Add(more);
        }

        var point = surface.PointFromScreen(new Point(position.X, position.Y));
        fileMenu.PlacementRectangle = new Rect(point, new Size());
        fileMenu.Child = card;
        fileMenu.IsOpen = true;
        open.Focus();
    }

    internal void ClearFileMenu()
    {
        fileMenu.IsOpen = false;
        fileMenu.Child = null;
    }

    private static Border CreateMenuCard(double minimumWidth)
    {
        var card = new Border { BorderThickness = new(1), CornerRadius = new(8), Padding = new(4), Margin = new(5), MinWidth = minimumWidth };
        card.SetResourceReference(Border.BackgroundProperty, ControlColor);
        card.SetResourceReference(Border.BorderBrushProperty, BorderColor);
        if (!SystemParameters.HighContrast)
            card.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = .22 };
        return card;
    }

    private static void AddSeparator(Panel commands)
    {
        var separator = new Border { Height = 1, Margin = new Thickness(4, 3, 4, 3) };
        separator.SetResourceReference(Border.BackgroundProperty, BorderColor);
        commands.Children.Add(separator);
    }

    private Button IconCommand(string glyph, string caption, string label, FolderFileCommand command)
    {
        var content = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        content.Children.Add(new TextBlock { Text = glyph, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
            FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center });
        content.Children.Add(new TextBlock { Text = caption, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
        var button = PlainButton(content, label);
        button.Height = 39;
        button.Click += (_, _) => FileCommandRequested?.Invoke(command);
        return button;
    }

    private Button TextCommand(string glyph, string label, FolderFileCommand command)
    {
        var line = new DockPanel();
        var graphic = new TextBlock { Text = glyph, FontFamily = new("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Width = 23, VerticalAlignment = VerticalAlignment.Center };
        line.Children.Add(graphic);
        line.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
        var button = PlainButton(line, label);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Height = 28;
        button.Padding = new(9, 0, 9, 0);
        button.Click += (_, _) => FileCommandRequested?.Invoke(command);
        return button;
    }

}
