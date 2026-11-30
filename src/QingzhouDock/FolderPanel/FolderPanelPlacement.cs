using System.Runtime.InteropServices;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.FolderPanel;

internal readonly record struct FolderPanelPlacement(
    ScreenPixelRect Bounds, double Width, double Height, double Scale, int Columns, double RowHeight,
    double TileWidth, double IconSize, double ItemSpacing)
{
    internal const double ChromeHeight = 106;
    internal const double HorizontalChrome = 54;

    internal static FolderPanelPlacement Calculate(DockAnchor anchor, ScreenPixelRect workArea, double scale,
        int itemCount, bool list, double preferredIconSize = 32, bool sidePane = false, bool searchVisible = true,
        double preferredSpacing = 8)
    {
        var chromeHeight = searchVisible ? ChromeHeight : ChromeHeight - 32;
        var anchorBounds = anchor.Bounds;
        var workWidth = Math.Max(1, (workArea.Right - workArea.Left) / scale);
        var workHeight = Math.Max(1, (workArea.Bottom - workArea.Top) / scale);
        var gap = Math.Max(1, (int)Math.Round(8 * scale));
        var edge = anchor.Edge;
        if (sidePane)
        {
            var leftRoom = (anchorBounds.Left - workArea.Left - gap) / scale;
            var rightRoom = (workArea.Right - anchorBounds.Right - gap) / scale;
            var lateralRoom = Math.Max(leftRoom, rightRoom);
            if (lateralRoom >= 150)
            {
                workWidth = Math.Min(workWidth, lateralRoom);
                edge = DockEdge.Left;
            }
            else
            {
                var above = (anchorBounds.Top - workArea.Top - gap) / scale;
                var below = (workArea.Bottom - anchorBounds.Bottom - gap) / scale;
                edge = below >= above ? DockEdge.Top : DockEdge.Bottom;
                workHeight = Math.Min(workHeight, Math.Max(chromeHeight + 40, Math.Max(above, below)));
            }
        }
        var configuredIconSize = double.IsFinite(preferredIconSize) ? Math.Clamp(preferredIconSize, 12, 96) : 32;
        var spacing = double.IsFinite(preferredSpacing) ? Math.Clamp(preferredSpacing, 0, 24) : 8;
        var iconSize = Math.Min(Math.Max(12, workWidth - HorizontalChrome - 10), configuredIconSize);
        var gridCell = Math.Max(60, iconSize + 48) + spacing;
        var columns = list ? 1 : Math.Clamp((int)((workWidth - HorizontalChrome) / gridCell), 1, 6);
        columns = Math.Min(columns, Math.Max(1, itemCount));
        var width = Math.Min(workWidth, list && itemCount > 0
            ? (itemCount <= 4 ? 296 : 418)
            : Math.Max(224, HorizontalChrome + columns * gridCell));
        var rowHeight = list ? Math.Max(38, iconSize + 12) + spacing : gridCell;
        var heightLimit = Math.Min(workHeight, Math.Max(chromeHeight + rowHeight, Math.Floor(workHeight * 0.55)));
        var rowCount = (int)Math.Ceiling(itemCount / (double)columns);
        var rowsPerScreen = Math.Max(1, (int)((heightLimit - chromeHeight) / rowHeight));
        var height = Math.Min(workHeight, chromeHeight + (rowCount == 0 ? 52 : Math.Min(rowCount, rowsPerScreen) * rowHeight));

        var pixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * scale));
        var left = (anchorBounds.Left + anchorBounds.Right - pixelWidth) / 2;
        var top = sidePane ? anchorBounds.Top : (anchorBounds.Top + anchorBounds.Bottom - pixelHeight) / 2;
        if (edge is DockEdge.Top or DockEdge.Bottom)
        {
            top = PlaceAlongAxis(anchorBounds.Top, anchorBounds.Bottom, workArea.Top, workArea.Bottom,
                pixelHeight, gap, preferAfter: edge == DockEdge.Top);
        }
        else
        {
            left = PlaceAlongAxis(anchorBounds.Left, anchorBounds.Right, workArea.Left, workArea.Right,
                pixelWidth, gap, preferAfter: edge == DockEdge.Left);
        }
        left = Math.Clamp(left, workArea.Left, Math.Max(workArea.Left, workArea.Right - pixelWidth));
        top = Math.Clamp(top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - pixelHeight));
        return new(new(left, top, left + pixelWidth, top + pixelHeight), width, height, scale, columns, rowHeight, gridCell, iconSize, spacing);
    }

    internal static bool CanOpenBeside(ScreenPixelRect parent, ScreenPixelRect workArea, double scale)
    {
        var available = Math.Max(parent.Left - workArea.Left, workArea.Right - parent.Right);
        return available >= (150 + 8) * scale;
    }

    private static int PlaceAlongAxis(int anchorStart, int anchorEnd, int areaStart, int areaEnd, int size, int gap, bool preferAfter)
    {
        var roomBefore = anchorStart - gap - areaStart;
        var roomAfter = areaEnd - (anchorEnd + gap);
        var after = preferAfter
            ? roomAfter >= size || roomBefore < size && roomAfter >= roomBefore
            : roomBefore < size && (roomAfter >= size || roomAfter > roomBefore);
        return after ? anchorEnd + gap : anchorStart - gap - size;
    }
}

internal static class PanelNative
{
    internal static (ScreenPixelRect WorkArea, double Scale) GetMonitor(DockAnchor anchor, nint ownerHwnd)
    {
        var rectangle = new NativeRect { Left = anchor.Bounds.Left, Top = anchor.Bounds.Top, Right = anchor.Bounds.Right, Bottom = anchor.Bounds.Bottom };
        var monitor = MonitorFromRect(ref rectangle, 2);
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(monitor, ref info))
            info.Work = new() { Left = 0, Top = 0, Right = 1280, Bottom = 720 };
        var dpi = ownerHwnd == 0 ? 0 : GetDpiForWindow(ownerHwnd);
        if (dpi == 0 && GetDpiForMonitor(monitor, 0, out var monitorDpi, out _) == 0)
            dpi = monitorDpi;
        return (new(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom), (dpi == 0 ? 96 : dpi) / 96d);
    }

    internal static void Place(nint hwnd, ScreenPixelRect bounds) =>
        SetWindowPos(hwnd, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, 0x0214);

    internal static void SetNoActivate(nint hwnd, bool enabled)
    {
        const int extendedStyle = -20;
        const int noActivate = 0x08000000;
        var style = GetWindowLong(hwnd, extendedStyle);
        SetWindowLong(hwnd, extendedStyle, enabled ? style | noActivate : style & ~noActivate);
    }

    internal static bool Focus(nint window)
    {
        _ = SetFocus(window);
        return GetFocus() == window;
    }

    internal static bool Contains(ScreenPixelRect bounds, ScreenPixelPoint point) =>
        point.X >= bounds.Left && point.X < bounds.Right && point.Y >= bounds.Top && point.Y < bounds.Bottom;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromRect(ref NativeRect rect, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint x, out uint y);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint hwnd, int index, int value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetFocus(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetFocus();
}
