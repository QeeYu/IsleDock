using System.Windows.Threading;
using QingzhouDock.Infrastructure;

namespace QingzhouDock.FolderPanel;

internal sealed class PanelOutsideClickObserver : IDisposable
{
    private readonly WindowsMouseDownWatch watch;
    private bool disposed;

    internal PanelOutsideClickObserver(Action<nint> onClick)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        watch = new WindowsMouseDownWatch(point => dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (!disposed)
                onClick(PanelNative.HitWindow(point));
        }));
    }

    public void Dispose()
    {
        disposed = true;
        watch.Dispose();
    }
}
