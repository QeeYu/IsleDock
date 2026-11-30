using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace QingzhouDock.Infrastructure;

internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activateSignal;
    private bool ownsMutex;
    private RegisteredWaitHandle? activateRegistration;

    public SingleInstance(string profileDirectory)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var scope = $"{identity.User!.Value}|{process.SessionId}|{profileDirectory.ToUpperInvariant()}";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)));
        var name = $@"Local\QingzhouDock.{key}";
        mutex = new Mutex(false, name + ".Instance");
        activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
    }

    public bool TryAcquire()
    {
        try
        {
            ownsMutex = mutex.WaitOne(0);
        }
        catch (AbandonedMutexException)
        {
            ownsMutex = true;
        }

        return ownsMutex;
    }

    public void Listen(Action activate)
    {
        activateRegistration = ThreadPool.RegisterWaitForSingleObject(activateSignal,
            (_, _) => activate(), null, Timeout.InfiniteTimeSpan, executeOnlyOnce: false);
    }

    public void NotifyPrimary() => activateSignal.Set();

    public void Dispose()
    {
        activateRegistration?.Unregister(null);
        activateSignal.Dispose();
        if (ownsMutex)
            mutex.ReleaseMutex();
        mutex.Dispose();
    }
}
