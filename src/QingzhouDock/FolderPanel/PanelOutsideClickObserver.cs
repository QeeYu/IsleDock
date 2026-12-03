using System.Windows.Threading;
using QingzhouDock.Infrastructure;

namespace QingzhouDock.FolderPanel;

internal sealed class PanelOutsideClickObserver : IDisposable
{
    private readonly WindowsMouseDownWatch watch;
    private bool disposed;

    internal PanelOutsideClickObserver(Func<nint, bool> isInside, Action<nint> onClick)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        watch = new WindowsMouseDownWatch(point =>
        {
            // A Back click may replace or hide the hit window before the queued callback runs.
            var target = PanelNative.HitWindow(point);
            if (isInside(target))
                return;
            dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
            {
                if (!disposed)
                    onClick(target);
            });
        });
    }

    public void Dispose()
    {
        disposed = true;
        watch.Dispose();
    }
}
