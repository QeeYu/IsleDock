using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QingzhouDock.Settings;

internal sealed class TaskbarLauncherVisibility : IDisposable
{
    private readonly IAppVisibility service;
    private readonly Listener listener;
    private readonly uint subscription;

    private TaskbarLauncherVisibility(IAppVisibility service, Action changed)
    {
        this.service = service;
        listener = new(changed);
        if (service.Advise(listener, out subscription) < 0)
            subscription = 0;
    }

    internal static TaskbarLauncherVisibility? TryCreate(Action changed)
    {
        try
        {
            var type = Type.GetTypeFromCLSID(new("7E5FE3D9-985F-4908-91F9-EE19F9FD1514"), throwOnError: false);
            return type is not null && Activator.CreateInstance(type) is IAppVisibility service ? new(service, changed) : null;
        }
        catch (COMException exception)
        {
            Debug.WriteLine(exception);
            return null;
        }
    }

    internal bool? Visible => service.IsLauncherVisible(out int visible) < 0 ? null : visible != 0;

    public void Dispose()
    {
        if (subscription != 0)
            _ = service.Unadvise(subscription);
        _ = Marshal.ReleaseComObject(service);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Listener(Action changed) : IAppVisibilityEvents
    {
        public int AppVisibilityOnMonitorChanged(nint monitor, int previous, int current) => 0;

        public int LauncherVisibilityChange(int visible)
        {
            changed();
            return 0;
        }
    }

    [ComImport, Guid("2246EA2D-CAEA-4444-A3C4-6DE827E44313"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAppVisibility
    {
        [PreserveSig] int GetAppVisibilityOnMonitor(nint monitor, out int mode);
        [PreserveSig] int IsLauncherVisible(out int visible);
        [PreserveSig] int Advise(IAppVisibilityEvents listener, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
    }

    [ComVisible(true), Guid("6584CE6B-7D82-49C2-89C9-C6BC02BA8C38"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAppVisibilityEvents
    {
        [PreserveSig] int AppVisibilityOnMonitorChanged(nint monitor, int previous, int current);
        [PreserveSig] int LauncherVisibilityChange(int visible);
    }
}
