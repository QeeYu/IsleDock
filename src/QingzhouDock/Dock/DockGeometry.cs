using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Dock;

internal static class DockGeometry
{
    internal static bool Horizontal(DockEdge edge) => edge is DockEdge.Top or DockEdge.Bottom;

    internal static ScreenPixelRect Place(ScreenPixelRect area, DockEdge edge, uint dpi,
        double runLength, double thickness, bool collapsed, double anchorFraction = 0.5, double edgeOffset = 0)
    {
        bool horizontal = Horizontal(edge);
        int availableLength = horizontal ? area.Right - area.Left : area.Bottom - area.Top;
        int availableThickness = horizontal ? area.Bottom - area.Top : area.Right - area.Left;
        int padding = Pixels(8, dpi);
        int length = Math.Clamp(Pixels(runLength, dpi), 1, Math.Max(1, availableLength - 2 * padding));
        int depth = Math.Clamp(Pixels(collapsed ? 3 : thickness, dpi), 1, Math.Max(1, availableThickness));
        int inset = collapsed ? 0 : Math.Min(padding + Pixels(edgeOffset, dpi), Math.Max(0, availableThickness - depth));

        int runPadding = Math.Min(padding, Math.Max(0, (availableLength - length) / 2));
        int travel = Math.Max(0, availableLength - length - 2 * runPadding);
        int runStart = (horizontal ? area.Left : area.Top) + runPadding +
            (int)Math.Floor(travel * anchorFraction + 1e-8);
        return edge switch
        {
            DockEdge.Top => new(runStart, area.Top + inset, runStart + length, area.Top + inset + depth),
            DockEdge.Bottom => new(runStart, area.Bottom - inset - depth, runStart + length, area.Bottom - inset),
            DockEdge.Left => new(area.Left + inset, runStart, area.Left + inset + depth, runStart + length),
            _ => new(area.Right - inset - depth, runStart, area.Right - inset, runStart + length)
        };
    }

    internal static (double AnchorFraction, double EdgeOffset) DragPosition(ScreenPixelRect area, DockEdge edge,
        uint dpi, ScreenPixelRect start, ScreenPixelPoint delta, double currentAnchor)
    {
        bool horizontal = Horizontal(edge);
        int availableLength = horizontal ? area.Right - area.Left : area.Bottom - area.Top;
        int length = horizontal ? start.Right - start.Left : start.Bottom - start.Top;
        int runPadding = Math.Min(Pixels(8, dpi), Math.Max(0, (availableLength - length) / 2));
        int travel = Math.Max(0, availableLength - length - 2 * runPadding);
        int run = horizontal ? start.Left + delta.X - area.Left : start.Top + delta.Y - area.Top;
        int inset = edge switch
        {
            DockEdge.Top => start.Top + delta.Y - area.Top,
            DockEdge.Bottom => area.Bottom - start.Bottom - delta.Y,
            DockEdge.Left => start.Left + delta.X - area.Left,
            _ => area.Right - start.Right - delta.X
        };
        double fraction = travel == 0 ? currentAnchor : Math.Clamp((run - runPadding) / (double)travel, 0, 1);
        double offset = Math.Clamp((inset - Pixels(8, dpi)) * 96.0 / dpi, 0, 200);
        return (fraction, offset);
    }

    internal static bool Covers(ScreenPixelRect window, ScreenPixelRect screen, int tolerance = 2) =>
        window.Left <= screen.Left + tolerance && window.Top <= screen.Top + tolerance &&
        window.Right >= screen.Right - tolerance && window.Bottom >= screen.Bottom - tolerance;

    private static int Pixels(double dip, uint dpi) => (int)Math.Round(dip * dpi / 96, MidpointRounding.AwayFromZero);
}
