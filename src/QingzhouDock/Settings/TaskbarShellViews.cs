using System.Diagnostics;
using System.Runtime.InteropServices;

namespace QingzhouDock.Settings;

// Visibility-only bindings for the ShellViewCoordinator ABI used by TranslucentTB 2026.4.
internal sealed class TaskbarShellViews : IDisposable
{
    private const string RuntimeClass = "WindowsUdk.UI.Shell.ShellViewCoordinator";
    private static readonly Guid factoryId = new("bb8446e1-05d0-5510-80dd-96e9ebd9e006");
    private readonly View? search, findInStart, tasks;

    private TaskbarShellViews(nint factory, Action changed, bool watchSearch, bool watchTasks)
    {
        if (watchSearch)
        {
            search = View.TryCreate(factory, 1, changed);
            findInStart = View.TryCreate(factory, 25, changed);
        }
        if (watchTasks)
            tasks = View.TryCreate(factory, 3, changed);
    }

    internal bool? SearchVisible => findInStart?.Visible == true ? true : search?.Visible;
    internal bool? TaskViewVisible => tasks?.Visible;

    internal static TaskbarShellViews? TryCreate(Action changed, bool watchSearch, bool watchTasks)
    {
        if (RoInitialize(0) < 0)
            return null;
        nint name = 0, factory = 0;
        bool keepInitialized = false;
        try
        {
            Marshal.ThrowExceptionForHR(WindowsCreateString(RuntimeClass, RuntimeClass.Length, out name));
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, in factoryId, out factory));
            var views = new TaskbarShellViews(factory, changed, watchSearch, watchTasks);
            keepInitialized = true;
            return views;
        }
        catch (Exception exception) when (exception is COMException or ArgumentException)
        {
            Debug.WriteLine(exception);
            return null;
        }
        finally
        {
            if (factory != 0) _ = Marshal.Release(factory);
            if (name != 0) _ = WindowsDeleteString(name);
            if (!keepInitialized) RoUninitialize();
        }
    }

    private static T Slot<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    public void Dispose()
    {
        findInStart?.Dispose();
        tasks?.Dispose();
        search?.Dispose();
        RoUninitialize();
    }

    private sealed class View(nint pointer, Listener listener, long token) : IDisposable
    {
        internal static View? TryCreate(nint factory, int view, Action changed)
        {
            nint instance = 0, callback = 0;
            try
            {
                Marshal.ThrowExceptionForHR(Slot<Create>(factory, 6)(factory, view, out instance));
                if (instance == 0)
                    return null;
                var listener = new Listener(changed);
                callback = Marshal.GetComInterfaceForObject(listener, typeof(IShellViewVisibilityChanged));
                Marshal.ThrowExceptionForHR(Slot<Subscribe>(instance, 13)(instance, callback, out long token));
                var subscribed = new View(instance, listener, token);
                instance = 0;
                return subscribed;
            }
            catch (Exception exception) when (exception is COMException or ArgumentException)
            {
                Debug.WriteLine(exception);
                return null;
            }
            finally
            {
                if (instance != 0) _ = Marshal.Release(instance);
                if (callback != 0) _ = Marshal.Release(callback);
            }
        }

        internal bool? Visible => Slot<Read>(pointer, 15)(pointer, out int value) < 0 ? null : value == 0;

        public void Dispose()
        {
            _ = Slot<Unsubscribe>(pointer, 14)(pointer, token);
            _ = Marshal.Release(pointer);
            GC.KeepAlive(listener);
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Listener(Action changed) : IShellViewVisibilityChanged
    {
        public int Invoke(nint sender, nint args)
        {
            changed();
            return 0;
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Create(nint self, int view, out nint instance);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Read(nint self, out int value);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Subscribe(nint self, nint callback, out long token);
    [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Unsubscribe(nint self, long token);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int RoInitialize(uint mode);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern void RoUninitialize();
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    [DllImport("combase.dll", ExactSpelling = true, CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, int length, out nint handle);
    [DllImport("combase.dll", ExactSpelling = true)] private static extern int WindowsDeleteString(nint value);
}

// WinRT projects this TypedEventHandler<ShellViewCoordinator, IInspectable> as an IUnknown callback.
[ComVisible(true), Guid("fbb1c339-33c5-5b33-a6f2-d3564beaefe0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellViewVisibilityChanged
{
    [PreserveSig] int Invoke(nint sender, nint args);
}
