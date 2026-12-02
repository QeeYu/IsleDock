using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace QingzhouDock.Infrastructure;

internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activateSignal;
    private readonly Mutex? legacyMutex;
    private readonly EventWaitHandle? legacySignal;
    private bool ownsMutex;
    private bool ownsLegacyMutex;
    private bool notifyLegacy;
    private RegisteredWaitHandle? activateRegistration;
    private RegisteredWaitHandle? legacyRegistration;

    public SingleInstance(string profileDirectory, string defaultProfile, bool isolated)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var process = Process.GetCurrentProcess();
        var userSession = $"{identity.User!.Value}|{process.SessionId}";
        var name = isolated ? ProfileName(userSession, profileDirectory) : $@"Local\QingzhouDock.Session.{Hash(userSession)}";
        mutex = new Mutex(false, name + ".Instance");
        activateSignal = new EventWaitHandle(false, EventResetMode.AutoReset, name + ".Activate");
        if (!isolated)
        {
            // Older binaries still use the default profile address when users launch them directly.
            var legacy = ProfileName(userSession, defaultProfile);
            legacyMutex = new Mutex(false, legacy + ".Instance");
            legacySignal = new EventWaitHandle(false, EventResetMode.AutoReset, legacy + ".Activate");
        }
    }

    public bool TryAcquire()
    {
        ownsMutex = TryAcquire(mutex);
        if (!ownsMutex || legacyMutex is null)
            return ownsMutex;
        ownsLegacyMutex = TryAcquire(legacyMutex);
        if (ownsLegacyMutex)
            return true;
        notifyLegacy = true;
        mutex.ReleaseMutex();
        ownsMutex = false;
        return false;
    }

    private static bool TryAcquire(Mutex gate)
    {
        try { return gate.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    public void Listen(Action activate)
    {
        activateRegistration = ThreadPool.RegisterWaitForSingleObject(activateSignal,
            (_, _) => activate(), null, Timeout.InfiniteTimeSpan, executeOnlyOnce: false);
        if (legacySignal is not null)
            legacyRegistration = ThreadPool.RegisterWaitForSingleObject(legacySignal,
                (_, _) => activate(), null, Timeout.InfiniteTimeSpan, executeOnlyOnce: false);
    }

    public void NotifyPrimary() => (notifyLegacy ? legacySignal! : activateSignal).Set();

    public void Dispose()
    {
        activateRegistration?.Unregister(null);
        legacyRegistration?.Unregister(null);
        activateSignal.Dispose();
        legacySignal?.Dispose();
        if (ownsLegacyMutex)
            legacyMutex!.ReleaseMutex();
        legacyMutex?.Dispose();
        if (ownsMutex)
            mutex.ReleaseMutex();
        mutex.Dispose();
    }

    private static string ProfileName(string userSession, string path) => $@"Local\QingzhouDock.{Hash(userSession + "|" + path.ToUpperInvariant())}";

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
