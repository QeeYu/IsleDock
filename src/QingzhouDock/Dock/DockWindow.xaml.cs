using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Dock;

internal sealed partial class DockWindow : Window, IDockSurface
{
    private const double FrameSize = 14;
    private readonly DockSurfaceContext context;
    private readonly Dictionary<Guid, DockTile> tiles = [];
    private readonly DispatcherTimer hover;
    private readonly DispatcherTimer leave;
    private readonly DispatcherTimer noticeTimer;
    private readonly CancellationTokenSource lifetime = new();
    private readonly DockWindows.WindowEvent windowEvent;
    private readonly DispatcherTimer labelTimer;
    private DockDesktopNote? notice;
    private Button? labelTarget;
    private string? labelText;
    private bool noticeIsLabel;
    private HwndSource? source;
    private nint nativeWindow;
    private nint foregroundHook;
    private nint locationHook;
    private uint taskbarCreated;
    private DockConfiguration effective;
    private DockFolderRequest? folderRequest;
    private long nextFolderGeneration;
    private long nextLaunchGeneration;
    private long iconGeneration;
    private CancellationTokenSource? iconRequests;
    private DockTile? hoverTile;
    private ScreenPixelRect? lastPlacement;
    private bool wantsVisible;
    private bool expanded = true;
    private bool displayUpdateQueued;
    private bool disposed;
    private bool closed;
    private int loadedIconPixels;
    private double iconSize;
    private double slotSize;
    private double spacing;
    private double iconClearance;
    private double liftClearance;

    internal DockWindow(DockSurfaceContext context)
    {
        this.context = context;
        effective = context.Configuration.Effective;
        windowEvent = OnNativeWindowEvent;
        InitializeComponent();
        Title = App.String("AppName");
        hover = NewTimer(OnHoverElapsed);
        leave = NewTimer(OnLeaveElapsed);
        noticeTimer = NewTimer(HideNotice);
        labelTimer = NewTimer(ShowHoverLabel);

        Bar.MouseEnter += (_, _) => leave.Stop();
        Bar.MouseLeave += (_, _) => { ClearPointerMotion(); ScheduleLeave(); };
        Bar.PreviewMouseMove += (_, e) => UpdatePointerMotion(e.GetPosition(Slots));
        RegisterDockEditing();
        EdgeSensor.MouseEnter += (_, _) => RevealFromEdge();
        Viewport.PreviewMouseWheel += ScrollDock;
        Viewport.ScrollChanged += (_, _) =>
        {
            if (Bar.IsMouseOver)
                UpdatePointerMotion(Mouse.GetPosition(Slots));
            UpdateFolderAnchor();
        };
        DpiChanged += (_, _) => QueueDisplayUpdate();
        Loaded += (_, _) => QueueDisplayUpdate();
        context.Configuration.EffectiveChanged += OnConfigurationChanged;
        context.FolderPanel.StateChanged += OnPanelStateChanged;

        RebuildTiles();
        ApplyLayout();
        ApplyPalette();
    }

    void IDockSurface.Show()
    {
        if (disposed)
            return;

        wantsVisible = true;
        new WindowInteropHelper(this).EnsureHandle();
        SetExpanded(true);
        RefreshDisplay();
        ScheduleLeave(minimumDelay: 1400);
    }

    public bool TryGetAnchor(Guid itemId, out DockAnchor? anchor)
    {
        anchor = null;
        if (!IsVisible || !DockWindows.IsWindowVisible(nativeWindow) || !DesktopWindowLayer.IsAttached(nativeWindow) ||
            !expanded || !tiles.TryGetValue(itemId, out DockTile? tile) ||
            tile.Button.ActualWidth <= 0 || tile.Button.ActualHeight <= 0)
            return false;

        var tileRect = SlotBounds(tile.Button);
        var clip = ScreenBounds(Viewport);
        var visible = new ScreenPixelRect(Math.Max(tileRect.Left, clip.Left), Math.Max(tileRect.Top, clip.Top),
            Math.Min(tileRect.Right, clip.Right), Math.Min(tileRect.Bottom, clip.Bottom));
        if (visible.Right <= visible.Left || visible.Bottom <= visible.Top)
            return false;

        var plate = ScreenBounds(Backplate);
        visible = effective.Layout.Edge switch
        {
            DockEdge.Top => visible with { Bottom = plate.Bottom },
            DockEdge.Bottom => visible with { Top = plate.Top },
            DockEdge.Left => visible with { Right = plate.Right },
            _ => visible with { Left = plate.Left }
        };
        anchor = new DockAnchor(itemId, visible, effective.Layout.Edge);
        return true;
    }

    private ScreenPixelRect SlotBounds(Button button)
    {
        int position = Slots.Children.IndexOf(button);
        if (position < 0)
            return ScreenBounds(button);
        var offset = VisualTreeHelper.GetOffset(button);
        return ScreenBounds(Slots, new Rect(new Point(offset.X, offset.Y), new Size(button.ActualWidth, button.ActualHeight)));
    }

    private static ScreenPixelRect ScreenBounds(FrameworkElement element, Rect? area = null)
    {
        Rect bounds = area ?? new Rect(0, 0, element.ActualWidth, element.ActualHeight);
        Point start = element.PointToScreen(bounds.TopLeft);
        Point end = element.PointToScreen(bounds.BottomRight);
        return new((int)Math.Round(start.X), (int)Math.Round(start.Y), (int)Math.Round(end.X), (int)Math.Round(end.Y));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        source = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        if (source is null)
            return;

        nativeWindow = source.Handle;
        DockWindows.StayInactive(nativeWindow);
        source.AddHook(WindowMessage);
        taskbarCreated = DockWindows.RegisterWindowMessage("TaskbarCreated");
        foregroundHook = DockWindows.Listen(DockWindows.ForegroundEvent, windowEvent);
        locationHook = DockWindows.Listen(DockWindows.LocationEvent, windowEvent);
    }

    private nint WindowMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == DockWindows.MouseActivate)
        {
            handled = true;
            return DockWindows.NoActivate;
        }

        if (message is DockWindows.DisplayChange or DockWindows.SettingChange or DockWindows.DpiChange ||
            taskbarCreated != 0 && message == taskbarCreated)
            QueueDisplayUpdate();

        if (message is DockWindows.SettingChange or DockWindows.ThemeChange or DockWindows.AccentChange)
            Dispatcher.BeginInvoke(DispatcherPriority.Background, ApplyPalette);

        return 0;
    }

    private void OnNativeWindowEvent(nint hook, uint eventType, nint hwnd, int objectId,
        int childId, uint eventThread, uint eventTime)
    {
        if (!wantsVisible || objectId != 0 || childId != 0)
            return;

        if (eventType == DockWindows.ForegroundEvent || effective.Behavior.SuppressInFullscreen &&
            hwnd == DockWindows.GetForegroundWindow())
            QueueDisplayUpdate();
    }

    private void QueueDisplayUpdate()
    {
        if (displayUpdateQueued || disposed)
            return;

        displayUpdateQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            displayUpdateQueued = false;
            RefreshDisplay();
        });
    }

    private void RefreshDisplay()
    {
        if (disposed || !wantsVisible || !DesktopWindowLayer.IsAlive(nativeWindow) ||
            DockDisplay.Find(effective.Layout.MonitorId) is not { } display)
            return;

        bool alreadyHosted = DesktopWindowLayer.IsAttached(nativeWindow);
        if (!alreadyHosted && !DesktopWindowLayer.TryAttach(nativeWindow))
        {
            if (IsVisible)
                Hide();
            lastPlacement = null;
            return;
        }

        if (effective.Behavior.SuppressInFullscreen && DockWindows.IsForegroundFullscreen(display.Bounds) && !MenuOpen)
        {
            hover.Stop();
            leave.Stop();
            CancelPositionDrag();
            CloseFolder();
            HideNotice();
            ClearPointerMotion(animate: false);
            Hide();
            lastPlacement = null;
            return;
        }

        uint dpi = DockWindows.ReadDpi(nativeWindow);
        ScreenPixelRect area = effective.Layout.RespectWorkArea ? display.WorkArea : display.Bounds;
        double runLength = FrameSize + 2 * iconClearance + slotSize * Slots.Children.Count +
            spacing * Math.Max(0, Slots.Children.Count - 1) + (effective.Layout.PositionLocked ? 0 : GripSize);
        double thickness = slotSize + FrameSize + liftClearance;
        var position = positionDraft ?? (effective.Layout.AnchorFraction, effective.Layout.EdgeOffset);
        var placement = DockGeometry.Place(area, effective.Layout.Edge, dpi, runLength, thickness, !expanded,
            position.AnchorFraction, position.EdgeOffset);

        if (!IsVisible)
        {
            if (!DesktopWindowLayer.TryPosition(nativeWindow, placement, show: false))
                return;
            base.Show();
            lastPlacement = null;
        }

        if (!alreadyHosted || lastPlacement != placement || !DockWindows.IsWindowVisible(nativeWindow) ||
            !DesktopWindowLayer.IsAtDesktopOrder(nativeWindow))
        {
            if (!DesktopWindowLayer.TryPosition(nativeWindow, placement))
            {
                Hide();
                lastPlacement = null;
                return;
            }
            lastPlacement = placement;
            UpdateLayout();
        }

        if (dpi != DockWindows.ReadDpi(nativeWindow))
        {
            QueueDisplayUpdate();
            return;
        }

        if (expanded)
        {
            UpdateFolderAnchor();
            RequestIcons(dpi);
        }
    }

    internal bool WantsDesktopDisplay => wantsVisible;
    internal ScreenPixelRect? CurrentBounds => IsVisible ? lastPlacement : null;

    internal bool NativeWindowWasDestroyed => closed || nativeWindow != 0 && !DesktopWindowLayer.IsAlive(nativeWindow);

    internal void RefreshDesktopPlacement(bool force = false)
    {
        if (wantsVisible && (force || !IsVisible || !DesktopWindowLayer.IsAttached(nativeWindow) ||
            !DockWindows.IsWindowVisible(nativeWindow) || !DesktopWindowLayer.IsAtDesktopOrder(nativeWindow)))
            RefreshDisplay();
    }

    private void OnConfigurationChanged(object? sender, EventArgs e)
    {
        DockConfiguration previous = effective;
        effective = context.Configuration.Effective;
        if (positionDrag is not null && previous.Layout != effective.Layout)
            CancelPositionDrag();
        bool itemsChanged = !previous.Items.SequenceEqual(effective.Items);
        if (itemsChanged)
        {
            if (folderRequest is { } current && !effective.Items.Contains(current.Item) && !MenuOpen)
                CloseFolder();
            RebuildTiles();
        }

        if (itemsChanged || previous.Layout != effective.Layout || previous.Behavior.ReduceMotion != effective.Behavior.ReduceMotion)
            ApplyLayout();
        if (previous.Layout.Theme != effective.Layout.Theme || previous.Layout.BackgroundOpacity != effective.Layout.BackgroundOpacity)
            ApplyPalette();
        if (previous.Behavior != effective.Behavior)
        {
            hover.Stop();
            if (effective.Behavior.AutoHide == DockAutoHide.Never)
                SetExpanded(true);
            if (!effective.Behavior.HoverFolderPreview && !MenuOpen && folderRequest?.Activity == DockFolderActivity.Preview)
                CloseFolder();
            ScheduleLeave();
        }

        QueueDisplayUpdate();
    }

    private void ApplyLayout()
    {
        iconSize = Math.Clamp(effective.Layout.IconSize, 12, 256);
        spacing = Math.Clamp(effective.Layout.IconSpacing, 0, 64);
        slotSize = iconSize + 10;
        double extra = slotSize * (MotionMagnification - 1);
        iconClearance = MotionEnabled ? DockPointerMotion.RunClearance(extra) : 0;
        liftClearance = MotionEnabled ? DockPointerMotion.EdgeClearance(extra) : 0;
        bool horizontal = DockGeometry.Horizontal(effective.Layout.Edge);
        DragGrip.Visibility = effective.Layout.PositionLocked ? Visibility.Collapsed : Visibility.Visible;
        DragGrip.Width = horizontal ? GripSize : double.NaN;
        DragGrip.Height = horizontal ? double.NaN : GripSize;
        DockPanel.SetDock(DragGrip, horizontal ? System.Windows.Controls.Dock.Left : System.Windows.Controls.Dock.Top);
        Slots.Orientation = horizontal ? Orientation.Horizontal : Orientation.Vertical;
        Slots.Margin = effective.Layout.Edge switch
        {
            DockEdge.Top => new(iconClearance, 0, iconClearance, liftClearance),
            DockEdge.Bottom => new(iconClearance, liftClearance, iconClearance, 0),
            DockEdge.Left => new(0, iconClearance, liftClearance, iconClearance),
            _ => new(liftClearance, iconClearance, 0, iconClearance)
        };
        Backplate.Margin = Slots.Margin;
        Viewport.HorizontalScrollBarVisibility = horizontal ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Disabled;
        Viewport.VerticalScrollBarVisibility = horizontal ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Hidden;

        for (int index = 0; index < Slots.Children.Count; index++)
        {
            var button = (Button)Slots.Children[index];
            button.Width = slotSize;
            button.Height = slotSize;
            double gap = index + 1 == Slots.Children.Count ? 0 : spacing;
            button.Margin = horizontal ? new Thickness(0, 0, gap, 0) : new Thickness(0, 0, 0, gap);
            if (button.Content is FrameworkElement icon)
                icon.Width = icon.Height = iconSize;
            if (button.Content is Grid iconGrid && iconGrid.Children[0] is TextBlock glyph)
                glyph.FontSize = iconSize * 0.72;
        }
        ClearPointerMotion(animate: false);
        if (Bar.IsMouseOver && IsVisible)
            UpdatePointerMotion(Mouse.GetPosition(Slots));
    }

    private void ApplyPalette()
    {
        if (disposed)
            return;

        if (SystemParameters.HighContrast)
        {
            Resources["DockBackground"] = SystemColors.WindowBrush;
            Resources["DockForeground"] = SystemColors.WindowTextBrush;
            Resources["DockBorder"] = SystemColors.WindowTextBrush;
            Resources["DockHover"] = SystemColors.WindowBrush;
            Resources["DockHoverOutline"] = SystemColors.HighlightBrush;
            Resources["DockPressed"] = SystemColors.ControlBrush;
            Resources["DockFocus"] = SystemColors.HighlightBrush;
            EdgeSensor.Background = SystemColors.WindowTextBrush;
            return;
        }

        bool dark = effective.Layout.Theme == DockTheme.Dark ||
            effective.Layout.Theme == DockTheme.System && SystemPrefersDark();
        byte opacity = (byte)Math.Round(effective.Layout.BackgroundOpacity * 255);
        // A layered HWND dispatches mouse input only to nonzero-alpha pixels.
        Resources["DockBackground"] = Brush(dark ? 0x2C2C2C : 0xF9F9F9, Math.Max((byte)1, opacity));
        Resources["DockForeground"] = Brush(dark ? 0xFFFFFF : 0x1B1B1B);
        Resources["DockBorder"] = Brush(dark ? 0x484848 : 0xD6D6D6, opacity);
        Resources["DockHover"] = Brush(dark ? 0x3E3E3E : 0xEDEDED, opacity);
        Resources["DockHoverOutline"] = Brushes.Transparent;
        Resources["DockPressed"] = Brush(dark ? 0x373737 : 0xE5E5E5, opacity);
        Resources["DockFocus"] = SystemColors.AccentColorBrush;
        EdgeSensor.Background = new SolidColorBrush(Color.FromArgb(24, 174, 181, 192));
    }

    private static SolidColorBrush Brush(int rgb, byte opacity = 255)
    {
        var brush = new SolidColorBrush(Color.FromArgb(opacity, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static bool SystemPrefersDark()
    {
        const string personalization = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
        try
        {
            return Registry.GetValue(personalization, "AppsUseLightTheme", 1) is 0;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return SystemColors.WindowColor.R < 128;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (disposed)
            return;

        e.Cancel = true;
        if (MenuOpen)
            return;

        wantsVisible = false;
        hover.Stop();
        leave.Stop();
        CloseFolder();
        HideNotice();
        Hide();
    }

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        base.OnClosed(e);
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        CloseDockEditing();
        context.Configuration.EffectiveChanged -= OnConfigurationChanged;
        context.FolderPanel.StateChanged -= OnPanelStateChanged;
        hover.Stop();
        leave.Stop();
        noticeTimer.Stop();
        labelTimer.Stop();
        if (notice is { ClosedByDesktop: false })
            notice.Close();
        if (folderRequest is { } request)
            context.FolderPanel.Close(request.Generation);

        iconRequests?.Cancel();
        iconRequests?.Dispose();
        lifetime.Cancel();
        lifetime.Dispose();

        if (foregroundHook != 0)
            DockWindows.UnhookWinEvent(foregroundHook);
        if (locationHook != 0)
            DockWindows.UnhookWinEvent(locationHook);
        if (source is { IsDisposed: false })
            source.RemoveHook(WindowMessage);
        if (!closed)
            Close();
    }
}
