using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace QingzhouDock.Shell;

// Each apartment has a Windows message loop for Shell COM objects and clipboard rendering.
internal sealed class ShellApartment(string name, Action? closing = null) : IDisposable
{
    private readonly object gate = new();
    private Task<Dispatcher>? dispatcher;
    private bool disposed;

    public async Task<T> RunAsync<T>(Func<T> work, CancellationToken cancellationToken,
        DispatcherPriority priority = DispatcherPriority.Normal)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<Dispatcher> startup;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            startup = dispatcher ??= Start();
        }

        var worker = await startup.WaitAsync(cancellationToken).ConfigureAwait(false);
        return await worker.InvokeAsync(work, priority, cancellationToken).Task.ConfigureAwait(false);
    }

    private Task<Dispatcher> Start()
    {
        var ready = new TaskCompletionSource<Dispatcher>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() => Run(ready)) { IsBackground = true, Name = name };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return ready.Task;
    }

    private void Run(TaskCompletionSource<Dispatcher> ready)
    {
        var result = OleInitialize(0);
        if (result < 0)
        {
            ready.SetException(Marshal.GetExceptionForHR(result)!);
            return;
        }

        try
        {
            var worker = Dispatcher.CurrentDispatcher;
            ready.SetResult(worker);
            Dispatcher.Run();
            closing?.Invoke();
        }
        finally
        {
            OleUninitialize();
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;

            disposed = true;
            if (dispatcher is { } startup)
                _ = RequestShutdownAsync(startup);
        }
    }

    private static async Task RequestShutdownAsync(Task<Dispatcher> started)
    {
        try
        {
            var worker = await started.ConfigureAwait(false);
            worker.BeginInvokeShutdown(DispatcherPriority.Send);
        }
        catch (COMException)
        {
            // An apartment whose initialization failed already exited.
        }
    }

    [DllImport("ole32.dll")]
    private static extern int OleInitialize(nint reserved);

    [DllImport("ole32.dll")]
    private static extern void OleUninitialize();
}
