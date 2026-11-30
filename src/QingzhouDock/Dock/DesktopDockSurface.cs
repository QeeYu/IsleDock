using System.Windows.Threading;
using Microsoft.Win32;
using QingzhouDock.Services;

namespace QingzhouDock.Dock;

internal sealed class DesktopDockSurface : IDockSurface
{
    private readonly DockSurfaceContext context;
    private readonly DispatcherTimer desktopMonitor;
    private bool disposed;

    internal DesktopDockSurface(DockSurfaceContext context)
    {
        this.context = context;
        Window = new DockWindow(context);
        desktopMonitor = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(850)
        };
        desktopMonitor.Tick += CheckDesktop;
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
    }

    internal DockWindow Window { get; private set; }

    public void Show()
    {
        if (disposed)
            return;

        RestoreDestroyedWindow();
        ((IDockSurface)Window).Show();
        desktopMonitor.Start();
    }

    public bool TryActivate(Guid itemId)
    {
        if (disposed)
            return false;

        RestoreDestroyedWindow();
        bool activated = Window.TryActivate(itemId);
        if (Window.WantsDesktopDisplay)
            desktopMonitor.Start();
        return activated;
    }

    public bool TryGetAnchor(Guid itemId, out DockAnchor? anchor) => Window.TryGetAnchor(itemId, out anchor);
    public ScreenPixelRect? CurrentBounds => Window.CurrentBounds;

    private void CheckDesktop(object? sender, EventArgs e)
    {
        if (!Window.WantsDesktopDisplay)
        {
            desktopMonitor.Stop();
            return;
        }

        RestoreDestroyedWindow();
        Window.RefreshDesktopPlacement();
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        Window.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (!disposed)
                Window.RefreshDesktopPlacement(force: true);
        });

    private void RestoreDestroyedWindow()
    {
        if (!Window.NativeWindowWasDestroyed)
            return;

        var visible = Window.WantsDesktopDisplay;
        Window.Dispose();
        Window = new DockWindow(context);
        if (visible)
            ((IDockSurface)Window).Show();
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        desktopMonitor.Stop();
        Window.Dispose();
    }
}
