using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using QingzhouDock.Configuration;
using WpfDock = System.Windows.Controls.Dock;

namespace QingzhouDock.FolderPanel;

internal sealed partial class FolderPanelWindow
{
    private const string OrderGlyph = "\uE8CB";
    private readonly Popup toolbarMenu = new() { AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Custom };
    private readonly DockPanel orderingHeader = new() { LastChildFill = true, Visibility = Visibility.Collapsed };
    private readonly TextBlock orderingStatus = new() { FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(5, 0, 3, 0) };
    private DockPanel? normalHeader;
    private Button? finishOrder, cancelOrder;
    private DispatcherTimer? orderFeedbackTimer;

    private void AddOrderingControls(Grid grid, DockPanel toolbar)
    {
        normalHeader = toolbar;
        grid.Children.Add(toolbar);
        grid.Children.Add(toolbarMenu);

        finishOrder = PlainButton("完成", "完成排列并保存");
        finishOrder.FontSize = 12;
        finishOrder.MinWidth = 41;
        finishOrder.Margin = new(4, 2, 0, 2);
        finishOrder.SetResourceReference(BackgroundProperty, AccentColor);
        finishOrder.SetResourceReference(ForegroundProperty, AccentTextColor);
        finishOrder.Style = BuildButtonStyle(emphasized: true);
        finishOrder.Click += (_, _) => ArrangementFinished?.Invoke();

        cancelOrder = ToolbarButton("\uE711", "取消排列", 24);
        cancelOrder.Click += (_, _) => ArrangementCanceled?.Invoke();
        DockPanel.SetDock(finishOrder, WpfDock.Right);
        DockPanel.SetDock(cancelOrder, WpfDock.Right);
        orderingHeader.Children.Add(finishOrder);
        orderingHeader.Children.Add(cancelOrder);
        orderingHeader.Children.Add(orderingStatus);
        AutomationProperties.SetHelpText(orderingStatus, "拖动图标调整顺序。选择完成后保存。");
        AutomationProperties.SetLiveSetting(orderingStatus, AutomationLiveSetting.Polite);
        orderingStatus.SetResourceReference(TextBlock.ForegroundProperty, ForegroundColor);
        grid.Children.Add(orderingHeader);
    }

    private void ToggleOrdering()
    {
        if (toolbarMenu.IsOpen)
        {
            CloseBreadcrumbMenu();
            return;
        }
        CloseBreadcrumbMenu();
        ClearOrderFeedback();
        var choices = new StackPanel();
        foreach (var (mode, label) in new[] { (FolderSortMode.FoldersFirst, "文件夹优先"),
                     (FolderSortMode.Name, "按名称"), (FolderSortMode.Manual, "自定义顺序") })
        {
            var row = new DockPanel();
            var check = new TextBlock { Text = mode == SortMode ? "\uE73E" : "", Width = 20, FontSize = 11,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), VerticalAlignment = VerticalAlignment.Center };
            check.SetResourceReference(TextBlock.ForegroundProperty, AccentColor);
            DockPanel.SetDock(check, WpfDock.Right);
            row.Children.Add(check);
            row.Children.Add(new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center });
            var item = PlainButton(row, label);
            item.Height = 27;
            item.Padding = new(8, 0, 2, 0);
            item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            if (mode == SortMode)
                AutomationProperties.SetItemStatus(item, "当前排序方式");
            item.Click += (_, _) => { CloseBreadcrumbMenu(); OrderRequested?.Invoke(mode); };
            choices.Children.Add(item);
        }
        AddSeparator(choices);
        var edit = PlainButton("编辑顺序…", "编辑顺序");
        edit.HorizontalContentAlignment = HorizontalAlignment.Left;
        edit.Height = 27;
        edit.Padding = new(8, 0, 2, 0);
        edit.Click += (_, _) => { CloseBreadcrumbMenu(); EditOrderRequested?.Invoke(); };
        choices.Children.Add(edit);
        var card = CreateMenuCard(134);
        card.Child = choices;
        OpenToolbarMenu(order, card, choices.Children[(int)SortMode], preferBelow: false);
    }

    private void OpenToolbarMenu(Button anchor, Border card, UIElement focus, bool preferBelow)
    {
        toolbarMenu.PlacementTarget = anchor;
        toolbarMenu.CustomPopupPlacementCallback = (popup, button, _) =>
        {
            if (preferBelow)
                return
                [
                    new(new(-4, button.Height - 1), PopupPrimaryAxis.Horizontal),
                    new(new(-4, 2 - popup.Height), PopupPrimaryAxis.Horizontal)
                ];

            double buttonX = anchor.TranslatePoint(new Point(), surface).X;
            return
            [
                new(new(button.Width - popup.Width + 4, 1 - popup.Height), PopupPrimaryAxis.Horizontal),
                new(new(surface.ActualWidth - buttonX + 3, 0), PopupPrimaryAxis.Vertical),
                new(new(-popup.Width - buttonX - 3, 0), PopupPrimaryAxis.Vertical),
                new(new(button.Width - popup.Width + 4, button.Height - 1), PopupPrimaryAxis.Horizontal)
            ];
        };
        KeyboardNavigation.SetDirectionalNavigation(card, KeyboardNavigationMode.Cycle);
        KeyboardNavigation.SetTabNavigation(card, KeyboardNavigationMode.Cycle);
        card.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                CloseBreadcrumbMenu();
                anchor.Focus();
            }
        };
        toolbarMenu.Child = card;
        BreadcrumbMenuChanged?.Invoke(true);
        toolbarMenu.IsOpen = true;
        focus.Focus();
    }

    internal void SetArranging(bool arranging)
    {
        Viewport.Arranging = arranging;
        orderingHeader.Visibility = arranging ? Visibility.Visible : Visibility.Collapsed;
        normalHeader!.Visibility = arranging ? Visibility.Collapsed : Visibility.Visible;
        Search.IsEnabled = !arranging;
        SetOrderSaving(false);
    }

    internal void SetOrderSaving(bool saving)
    {
        orderingStatus.Text = saving ? "正在保存…" : "正在排列";
        order.IsEnabled = !saving;
        finishOrder!.IsEnabled = !saving;
        cancelOrder!.IsEnabled = !saving;
        Viewport.IsHitTestVisible = !saving;
    }

    internal void ShowOrderSaved()
    {
        if (orderFeedbackTimer is null)
        {
            orderFeedbackTimer = new(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(2.4) };
            orderFeedbackTimer.Tick += (_, _) => ClearOrderFeedback();
        }
        order.Content = new TextBlock { Text = "✓ 已保存", FontFamily = FontFamily, FontSize = 11 };
        order.Width = 59;
        AutomationProperties.SetItemStatus(order, "排序已保存");
        orderFeedbackTimer.Stop();
        orderFeedbackTimer.Start();
    }

    private void ClearOrderFeedback()
    {
        orderFeedbackTimer?.Stop();
        order.Content = OrderGlyph;
        order.Width = 25;
        AutomationProperties.SetItemStatus(order, "");
    }
}
