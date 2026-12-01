using System.Runtime.InteropServices;
using System.Text;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.FolderPanel;

internal readonly record struct FolderPanelPlacement(
    ScreenPixelRect Bounds, double Width, double Height, double Scale, int Columns, double RowHeight,
    double TileWidth, double IconSize, double ItemSpacing, DockEdge RevealFrom)
{
    internal const double FrameMargin = 4;
    internal const double FrameBorder = 1;
    internal const double FramePadding = 4;
    internal const double ToolbarHeight = 30;
    internal const double SearchHeight = 32;
    internal const double StatusHeight = 19;
    internal const double DefaultDockGap = 4;
    private const double FrameThickness = 2 * (FrameMargin + FrameBorder + FramePadding);
    private const double IdleChromeHeight = FrameThickness + ToolbarHeight + 1;
    internal const double ChromeHeight = IdleChromeHeight + SearchHeight;
    private const double ScrollbarGutter = 18;
    private const double MinimumSideWidth = 150;
    private const double SideGap = 6;

    internal (double Width, double Height) InitialViewport(int itemCount, bool searchVisible, bool statusVisible)
    {
        var height = Height - (searchVisible ? ChromeHeight : IdleChromeHeight) - (statusVisible ? StatusHeight : 0);
        var scrolls = Math.Ceiling(itemCount / (double)Columns) * RowHeight > height;
        return (Math.Max(1, Width - FrameThickness - (scrolls ? ScrollbarGutter : 0)), Math.Max(1, height));
    }

    internal static FolderPanelPlacement Calculate(DockAnchor anchor, ScreenPixelRect workArea, double scale,
        int itemCount, bool list, double preferredIconSize = 32, bool sidePane = false, bool searchVisible = true,
        double preferredSpacing = 8, bool statusVisible = false, double dockGap = DefaultDockGap,
        double widthPercent = DockLayout.DefaultFolderPanelWidth, double maxHeightPercent = DockLayout.DefaultFolderPanelHeight)
    {
        var chromeHeight = (searchVisible ? ChromeHeight : IdleChromeHeight) + (statusVisible ? StatusHeight : 0);
        var anchorBounds = anchor.Bounds;
        var workWidth = Math.Max(1, (workArea.Right - workArea.Left) / scale);
        var workHeight = Math.Max(1, (workArea.Bottom - workArea.Top) / scale);
        var gap = PixelGap(sidePane ? SideGap : double.IsFinite(dockGap) ? Math.Clamp(dockGap, 0, 24) : DefaultDockGap, scale);
        var edge = anchor.Edge;
        if (sidePane)
        {
            var leftRoom = (anchorBounds.Left - workArea.Left - gap) / scale;
            var rightRoom = (workArea.Right - anchorBounds.Right - gap) / scale;
            var lateralRoom = Math.Max(leftRoom, rightRoom);
            if (lateralRoom >= MinimumSideWidth)
            {
                workWidth = Math.Min(workWidth, lateralRoom);
                edge = rightRoom >= leftRoom ? DockEdge.Left : DockEdge.Right;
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
        var widthRatio = Math.Clamp(widthPercent, DockLayout.MinimumFolderPanelWidth, DockLayout.MaximumFolderPanelWidth) / 100;
        var heightRatio = Math.Clamp(maxHeightPercent, DockLayout.MinimumFolderPanelHeight, DockLayout.MaximumFolderPanelHeight) / 100;
        var iconSize = Math.Min(Math.Max(12, workWidth - FrameThickness - ScrollbarGutter - 10), configuredIconSize);
        var gridCell = Math.Max(56, iconSize + 40) + spacing;
        var preferredColumns = (int)Math.Round(6 * widthRatio, MidpointRounding.AwayFromZero);
        var columns = list ? 1 : Math.Clamp((int)((workWidth - FrameThickness - ScrollbarGutter) / gridCell), 1, preferredColumns);
        columns = Math.Min(columns, Math.Max(1, itemCount));
        var rowHeight = list ? Math.Max(34, iconSize + 10) + spacing : Math.Max(60, iconSize + 48) + spacing;
        var heightLimit = Math.Min(workHeight, Math.Max(chromeHeight + rowHeight, Math.Floor(workHeight * heightRatio)));
        var rowCount = (int)Math.Ceiling(itemCount / (double)columns);
        var rowsPerScreen = Math.Max(1, (int)((heightLimit - chromeHeight) / rowHeight));
        var listWidth = itemCount switch { <= 2 => 238, <= 4 => 296, _ => 418 };
        var width = Math.Min(workWidth, list && itemCount > 0
            ? Math.Max(154, listWidth * widthRatio)
            : Math.Max(itemCount == 0 ? 184 : 154,
                FrameThickness + columns * gridCell + (rowCount > rowsPerScreen ? ScrollbarGutter : 0)));
        var height = Math.Min(workHeight, chromeHeight + (rowCount == 0 ? 54 : Math.Min(rowCount, rowsPerScreen) * rowHeight));

        var pixelWidth = Math.Max(1, (int)Math.Round(width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * scale));
        var left = (anchorBounds.Left + anchorBounds.Right - pixelWidth) / 2;
        var top = sidePane ? anchorBounds.Top : (anchorBounds.Top + anchorBounds.Bottom - pixelHeight) / 2;
        DockEdge revealFrom;
        if (edge is DockEdge.Top or DockEdge.Bottom)
        {
            var (position, after) = PlaceAlongAxis(anchorBounds.Top, anchorBounds.Bottom, workArea.Top, workArea.Bottom,
                pixelHeight, gap, preferAfter: edge == DockEdge.Top);
            top = position;
            revealFrom = after ? DockEdge.Top : DockEdge.Bottom;
        }
        else
        {
            var (position, after) = PlaceAlongAxis(anchorBounds.Left, anchorBounds.Right, workArea.Left, workArea.Right,
                pixelWidth, gap, preferAfter: edge == DockEdge.Left);
            left = position;
            revealFrom = after ? DockEdge.Left : DockEdge.Right;
        }
        left = Math.Clamp(left, workArea.Left, Math.Max(workArea.Left, workArea.Right - pixelWidth));
        top = Math.Clamp(top, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - pixelHeight));
        return new(new(left, top, left + pixelWidth, top + pixelHeight), width, height, scale, columns, rowHeight, gridCell, iconSize, spacing, revealFrom);
    }

    internal static bool CanOpenBeside(ScreenPixelRect parent, ScreenPixelRect workArea, double scale)
    {
        var available = Math.Max(parent.Left - workArea.Left, workArea.Right - parent.Right);
        return available - PixelGap(SideGap, scale) >= MinimumSideWidth * scale;
    }

    private static int PixelGap(double gap, double scale) => (int)Math.Round(gap * scale);

    private static (int Position, bool After) PlaceAlongAxis(int anchorStart, int anchorEnd, int areaStart, int areaEnd,
        int size, int gap, bool preferAfter)
    {
        var roomBefore = anchorStart - areaStart;
        var roomAfter = areaEnd - anchorEnd;
        var fitsBefore = roomBefore >= size + gap;
        var fitsAfter = roomAfter >= size + gap;
        var after = preferAfter
            ? fitsAfter || !fitsBefore && roomAfter >= roomBefore
            : !fitsBefore && (fitsAfter || roomAfter > roomBefore);
        var effectiveGap = Math.Clamp((after ? roomAfter : roomBefore) - size, 0, gap);
        return (after ? anchorEnd + effectiveGap : anchorStart - effectiveGap - size, after);
    }
}

internal static class PanelNative
{
    private const uint RootWindow = 2;
    private const uint OwnerWindow = 4;

    internal static bool IsAtBounds(nint window, ScreenPixelRect bounds) =>
        GetWindowRect(window, out var rect) && bounds == new ScreenPixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);

    internal static bool SetRevealRegion(nint window, ScreenPixelRect? clip)
    {
        if (clip is not { } rect)
            return SetWindowRgn(window, 0, false) != 0;

        var region = CreateRectRgn(rect.Left, rect.Top, rect.Right, rect.Bottom);
        if (region == 0)
            return false;
        if (SetWindowRgn(window, region, false) != 0)
            return true; // Windows owns the region after a successful call.
        _ = DeleteObject(region);
        return false;
    }

    internal static bool ClearHiddenLayeredSurface(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var bounds) || bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top)
            return false;

        // WPF retains the last submitted image when a layered window is hidden. Replace it with a transparent layer.
        var size = new NativeSize(bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        if ((long)size.Width * size.Height > 2048L * 2048)
            return false;
        try
        {
            using var bitmap = new System.Drawing.Bitmap(size.Width, size.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using var source = System.Drawing.Graphics.FromImage(bitmap);
            var dc = source.GetHdc();
            try { return UpdateLayeredWindow(hwnd, 0, 0, in size, dc, new NativePoint(0, 0), 0, default, 0x02); }
            finally { source.ReleaseHdc(dc); }
        }
        catch (Exception exception) when (exception is ArgumentException or ExternalException or OutOfMemoryException)
        {
            return false;
        }
    }

    internal static void DisableWindowTransitions(nint window)
    {
        const int transitionsForcedDisabled = 3;
        var disabled = 1;
        _ = DwmSetWindowAttribute(window, transitionsForcedDisabled, ref disabled, sizeof(int));
    }

    internal static bool SetWindowCloak(nint window, bool cloaked)
    {
        const int cloak = 13;
        var value = cloaked ? 1 : 0;
        return DwmSetWindowAttribute(window, cloak, ref value, sizeof(int)) >= 0;
    }

    internal static void FlushComposition() => _ = DwmFlush();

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

    internal static void SetNoActivate(nint hwnd, bool enabled)
    {
        const int extendedStyle = -20;
        const int noActivate = 0x08000000;
        var style = GetWindowLong(hwnd, extendedStyle);
        var updated = enabled ? style | noActivate : style & ~noActivate;
        if (style != updated)
            SetWindowLong(hwnd, extendedStyle, updated);
    }

    internal static bool Focus(nint window)
    {
        _ = SetFocus(window);
        return GetFocus() == window;
    }

    internal static bool IsInputFor(nint target, nint surface) => target != 0 && surface != 0 &&
        (target == surface || IsChild(surface, target));

    internal static bool IsOwnedBy(nint target, nint surface) => target != 0 &&
        IsInputFor(GetWindow(GetAncestor(target, RootWindow), OwnerWindow), surface);

    internal static nint HitWindow(ScreenPixelPoint point) => WindowFromPoint(new(point.X, point.Y));

    internal static bool IsNativeMenuInput(nint target)
    {
        if (target == 0)
            return false;

        var root = GetAncestor(target, RootWindow);
        _ = GetWindowThreadProcessId(root, out var processId);
        if (processId != (uint)Environment.ProcessId)
            return false;

        var name = new StringBuilder(8);
        return GetClassNameW(root, name, name.Capacity) > 0 && name.ToString() == "#32768";
    }

    internal static ScreenPixelPoint? CursorPosition() => GetCursorPos(out var point) ? new(point.X, point.Y) : null;

    internal static bool IsPointerButtonDown() =>
        GetAsyncKeyState(1) < 0 || GetAsyncKeyState(2) < 0 || GetAsyncKeyState(4) < 0 ||
        GetAsyncKeyState(5) < 0 || GetAsyncKeyState(6) < 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public NativeRect Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativePoint(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct NativeSize(int Width, int Height);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private readonly record struct NativeBlend(byte Operation, byte Flags, byte ConstantAlpha, byte AlphaFormat);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromRect(ref NativeRect rect, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int SetWindowRgn(nint window, nint region, [MarshalAs(UnmanagedType.Bool)] bool repaint);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    private static extern nint CreateRectRgn(int left, int top, int right, int bottom);

    [DllImport("gdi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(nint handle);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(nint window, out NativeRect rect);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UpdateLayeredWindow(nint window, nint destinationDc, nint destination,
        in NativeSize size, nint sourceDc, in NativePoint source, uint colorKey, in NativeBlend blend, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetDpiForWindow(nint hwnd);

    [DllImport("shcore.dll", ExactSpelling = true)]
    private static extern int GetDpiForMonitor(nint monitor, int dpiType, out uint x, out uint y);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(nint hwnd, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(nint hwnd, int index, int value);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SetFocus(nint hwnd);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetFocus();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint WindowFromPoint(NativePoint point);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsChild(nint parent, nint window);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetAncestor(nint window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(nint window, StringBuilder name, int capacity);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetWindow(nint window, uint command);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, ref int value, int size);

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmFlush();
}
