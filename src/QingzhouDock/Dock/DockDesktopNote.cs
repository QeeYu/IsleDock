using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Dock;

internal sealed class DockDesktopNote : Window
{
    internal DockDesktopNote()
    {
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowActivated = false;
        ShowInTaskbar = false;
        IsEnabled = false;
    }

    internal bool ClosedByDesktop { get; private set; }

    internal bool Present(Border content, ScreenPixelRect anchor, ScreenPixelRect area, DockEdge edge, uint dpi)
    {
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (!DesktopWindowLayer.TryAttach(hwnd))
            return false;

        Content = content;
        content.Measure(new Size(310, double.PositiveInfinity));
        var scale = dpi / 96d;
        int width = Math.Min(Math.Max(1, (int)Math.Ceiling(content.DesiredSize.Width * scale)), area.Right - area.Left);
        int height = Math.Min(Math.Max(1, (int)Math.Ceiling(content.DesiredSize.Height * scale)), area.Bottom - area.Top);
        int gap = (int)Math.Ceiling(5 * scale);
        bool horizontal = DockGeometry.Horizontal(edge);
        int x = horizontal ? (anchor.Left + anchor.Right - width) / 2 :
            edge == DockEdge.Left ? anchor.Right + gap : anchor.Left - width - gap;
        int y = !horizontal ? (anchor.Top + anchor.Bottom - height) / 2 :
            edge == DockEdge.Top ? anchor.Bottom + gap : anchor.Top - height - gap;
        x = Math.Clamp(x, area.Left, area.Right - width);
        y = Math.Clamp(y, area.Top, area.Bottom - height);
        var placement = new ScreenPixelRect(x, y, x + width, y + height);
        if (!DesktopWindowLayer.TryPosition(hwnd, placement, show: false))
            return false;
        if (!IsVisible)
            Show();
        if (DesktopWindowLayer.TryPosition(hwnd, placement))
            return true;

        Hide();
        return false;
    }

    protected override void OnClosed(EventArgs e)
    {
        ClosedByDesktop = true;
        base.OnClosed(e);
    }
}
