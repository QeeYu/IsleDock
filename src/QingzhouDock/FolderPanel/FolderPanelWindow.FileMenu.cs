using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using QingzhouDock.Services;

namespace QingzhouDock.FolderPanel;

internal enum FolderFileCommand { Open, Cut, Copy, Recycle, Properties }

internal sealed partial class FolderPanelWindow
{
    private readonly Canvas fileMenuSurface = new()
    {
        Visibility = Visibility.Collapsed,
        Background = Brushes.Transparent,
        ClipToBounds = true
    };

    internal event Action? FileMenuDismissRequested;
    internal event Action<FolderFileCommand>? FileCommandRequested;

    private void AddFileMenuSurface(Grid grid)
    {
        Grid.SetRowSpan(fileMenuSurface, grid.RowDefinitions.Count);
        grid.Children.Add(fileMenuSurface);
        fileMenuSurface.PreviewMouseDown += (_, e) =>
        {
            if (e.OriginalSource == fileMenuSurface)
            {
                e.Handled = true;
                FileMenuDismissRequested?.Invoke();
            }
        };
    }

    internal void ShowFileMenu(ScreenPixelPoint position, bool supportsFileActions)
    {
        CloseBreadcrumbMenu();
        ScheduleHint(null);
        ClearFileMenu();
        fileMenuSurface.Visibility = Visibility.Visible;
        UpdateLayout();

        var card = new Border { BorderThickness = new(1), CornerRadius = new(8), Padding = new(4) };
        card.SetResourceReference(Border.BackgroundProperty, ControlColor);
        card.SetResourceReference(Border.BorderBrushProperty, BorderColor);
        if (!SystemParameters.HighContrast)
            card.Effect = new DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Opacity = .22 };
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetDirectionalNavigation(card, KeyboardNavigationMode.Cycle);
        var commands = new StackPanel();
        card.Child = commands;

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
        var separator = new Border { Height = 1, Margin = new Thickness(4, 3, 4, 3) };
        separator.SetResourceReference(Border.BackgroundProperty, BorderColor);
        commands.Children.Add(separator);
        var open = TextCommand("\uE8E5", "打开", FolderFileCommand.Open);
        commands.Children.Add(open);
        var properties = TextCommand("\uE946", "属性", FolderFileCommand.Properties);
        properties.IsEnabled = supportsFileActions;
        commands.Children.Add(properties);

        var width = Math.Max(1, Math.Min(184, fileMenuSurface.ActualWidth - 8));
        card.Width = width;
        card.Measure(new(width, double.PositiveInfinity));
        if (card.DesiredSize.Height > fileMenuSurface.ActualHeight - 8)
        {
            card.Child = new ScrollViewer { Content = commands, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            card.Height = Math.Max(1, fileMenuSurface.ActualHeight - 8);
            card.Measure(new(width, card.Height));
        }
        var point = PresentationSource.FromVisual(fileMenuSurface) is not null
            ? fileMenuSurface.PointFromScreen(new Point(position.X, position.Y)) : new Point(4, 4);
        Canvas.SetLeft(card, Math.Clamp(point.X, 4, Math.Max(4, fileMenuSurface.ActualWidth - width - 4)));
        Canvas.SetTop(card, Math.Clamp(point.Y, 4, Math.Max(4, fileMenuSurface.ActualHeight - card.DesiredSize.Height - 4)));
        fileMenuSurface.Children.Add(card);
        open.Focus();
    }

    internal void ClearFileMenu()
    {
        fileMenuSurface.Children.Clear();
        fileMenuSurface.Visibility = Visibility.Collapsed;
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
