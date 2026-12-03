using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace QingzhouDock.Settings;

internal sealed class TaskbarRenderer : IDisposable
{
    private const string ExpectedSha256 = "EE4051D9E1805DC9B940CAA77816423F9CBA31A9F9B5EA51DB840405D365D19C";
    private static AttachShellRenderer? connect;
    private readonly ITaskbarAppearanceService service;
    private readonly Dictionary<nint, TaskbarAppearancePolicy.Appearance> applied = [];
    private bool changed;

    internal static string ComponentPath => Path.Combine(AppContext.BaseDirectory, "taskbar-native", "ExplorerTAP.dll");
    internal static bool IsAvailable => RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22621) && File.Exists(ComponentPath);

    private TaskbarRenderer(ITaskbarAppearanceService service) => this.service = service;

    internal static void ValidateComponent()
    {
        if (!IsAvailable)
            throw new InvalidOperationException("此版本没有适用于当前 Windows 的任务栏渲染组件。");
        if (connect is not null)
            return;
        string path = ComponentPath;
        // Keep the verified file open through loading so the file cannot be exchanged after hashing.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(file)), ExpectedSha256, StringComparison.Ordinal))
            throw new InvalidOperationException("任务栏渲染组件校验失败，请重新解压泊屿 Dock。");
        var library = LoadLibraryExW(path, 0, 0x00000800);
        if (library == 0)
            throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            connect = Marshal.GetDelegateForFunctionPointer<AttachShellRenderer>(NativeLibrary.GetExport(library, "InjectExplorerTAP"));
        }
        catch
        {
            NativeLibrary.Free(library);
            throw;
        }
        // The pinned upstream renderer registers COM proxy code for this process.
    }

    internal static TaskbarRenderer Attach(TaskbarShell.Taskbar primary)
    {
        ValidateComponent();
        if (!TaskbarShell.IsCurrentSystemTaskbar(primary))
            throw new InvalidOperationException("系统任务栏正在重建。请稍后重试。");

        var iid = typeof(ITaskbarAppearanceService).GUID;
        Marshal.ThrowExceptionForHR(connect!(primary.Handle, in iid, out var reference));
        if (reference == 0)
            throw new InvalidOperationException("系统任务栏没有返回渲染服务。");
        ITaskbarAppearanceService service;
        try { service = (ITaskbarAppearanceService)Marshal.GetObjectForIUnknown(reference); }
        finally { Marshal.Release(reference); }

        try
        {
            Marshal.ThrowExceptionForHR(service.RestoreAllTaskbarsToDefaultWhenProcessDies((uint)Environment.ProcessId));
            return new(service);
        }
        catch
        {
            Marshal.ReleaseComObject(service);
            throw;
        }
    }

    internal void Apply(nint bar, TaskbarAppearancePolicy.Appearance appearance, bool force)
    {
        if (!force && applied.TryGetValue(bar, out var previous) && previous == appearance)
            return;
        changed = true;
        int result = appearance.Effect switch
        {
            "normal" => service.ReturnTaskbarToDefaultAppearance(bar),
            "blur" => service.SetTaskbarBlur(bar, appearance.Abgr, (float)(appearance.Blur / 3)),
            "acrylic" => service.SetTaskbarAppearance(bar, 0, appearance.Abgr),
            "opaque" => service.SetTaskbarAppearance(bar, 1, appearance.Abgr | 0xFF000000),
            _ => service.SetTaskbarAppearance(bar, 1, appearance.Abgr)
        };
        Marshal.ThrowExceptionForHR(result);
        Marshal.ThrowExceptionForHR(service.SetTaskbarBorderVisibility(bar, appearance.ShowLine ? 1 : 0));
        applied[bar] = appearance;
    }

    internal void ForgetMissing(IEnumerable<nint> bars)
    {
        var current = bars.ToHashSet();
        foreach (var missing in applied.Keys.Where(bar => !current.Contains(bar)).ToArray())
            applied.Remove(missing);
    }

    internal void Restore()
    {
        if (!changed)
            return;
        Marshal.ThrowExceptionForHR(service.RestoreAllTaskbarsToDefault());
        changed = false;
        applied.Clear();
    }

    public void Dispose() => Marshal.ReleaseComObject(service);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate int AttachShellRenderer(nint taskbar, in Guid iid, out nint service);

    [ComImport, Guid("5bcf9150-c28a-4ef2-913c-4c3ea2f5ead0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITaskbarAppearanceService
    {
        [PreserveSig] int SetTaskbarAppearance(nint taskbar, int brush, uint abgr);
        [PreserveSig] int SetTaskbarBlur(nint taskbar, uint abgr, float radius);
        [PreserveSig] int ReturnTaskbarToDefaultAppearance(nint taskbar);
        [PreserveSig] int SetTaskbarBorderVisibility(nint taskbar, int visible);
        [PreserveSig] int RestoreAllTaskbarsToDefault();
        [PreserveSig] int RestoreAllTaskbarsToDefaultWhenProcessDies(uint processId);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);
}
