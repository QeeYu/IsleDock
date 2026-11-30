using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

public sealed class WindowsShellLaunchService : IShellLaunchService, IDisposable
{
    private readonly ShellApartment[] apartments = [new("Dock Shell Launch 1"), new("Dock Shell Launch 2")];
    private readonly WindowsApplicationWindows applicationWindows = new();
    private int nextApartment;

    public async Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default)
    {
        try
        {
            var index = request.Mode == ShellLaunchMode.Open
                ? (int)((uint)Interlocked.Increment(ref nextApartment) % (uint)apartments.Length)
                : 0;
            return await apartments[index].RunAsync(() => Launch(request, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return new(request.Generation, ShellLaunchStatus.Canceled);
        }
        catch (Exception exception) when (exception is COMException or IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException)
        {
            return new(request.Generation, ShellErrors.LaunchStatus(ShellErrors.Win32Code(exception.HResult)),
                ShellErrors.Win32Code(exception.HResult));
        }
    }

    private LaunchResult Launch(LaunchRequest request, CancellationToken cancellationToken)
    {
        const uint noErrorUi = 0x00000400;
        const uint invokeIdList = 0x0000000c;
        const int showNormal = 1;
        var launch = request.Launch;
        var sourcePath = request.Source.FileSystemPath;
        var extension = Path.GetExtension(sourcePath);
        var isFileShortcut = string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase);
        var isInternetShortcut = string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase);
        var isShortcut = isFileShortcut || isInternetShortcut;
        var useShellIdentity = launch.Kind == DockLaunchKind.KnownLocation ||
            (launch.Kind == DockLaunchKind.ShellItem && launch.Target is null && sourcePath is null);
        var file = isShortcut ? sourcePath : launch.Target ?? sourcePath;
        var workingDirectory = isShortcut ? null : Expand(launch.WorkingDirectory);
        var parameters = isShortcut ? null : launch.Arguments;
        nint pidl = 0;
        try
        {
            if (useShellIdentity)
            {
                if (!request.Source.AbsolutePidl.IsEmpty)
                    pidl = ShellNative.CopyPidl(request.Source.AbsolutePidl);
                else if (ShellIdentity.ParsingName(launch.KnownLocation ?? request.Source.KnownLocation) is { } name)
                    pidl = ShellNative.ParsePath(name);
                else
                    return new(request.Generation, ShellLaunchStatus.Unavailable);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(file))
                    return new(request.Generation, ShellLaunchStatus.Missing);

                file = launch.Kind == DockLaunchKind.Url && !isShortcut ? file : Expand(file);
                ConfirmLocalFile(file!);
                if (isInternetShortcut)
                    return OpenInternetShortcut(file!, request, cancellationToken);

                var link = isFileShortcut ? WindowsShellLink.Read(file!, request.Mode != ShellLaunchMode.Open) : null;
                var target = isFileShortcut ? Expand(link?.Target) : file;
                if (isFileShortcut && target is not null)
                    ConfirmLocalFile(target);

                if (request.Mode != ShellLaunchMode.Open && launch.Kind is DockLaunchKind.Program or DockLaunchKind.ShellItem &&
                    target is not null &&
                    Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var browser = WindowsApplicationWindows.IsChromiumBrowser(target);
                    var existingArguments = isFileShortcut ? link?.Arguments : launch.Arguments;
                    var separateBrowserTarget = browser && WindowsApplicationWindows.HasBrowserTarget(existingArguments);
                    if (request.Mode == ShellLaunchMode.ToggleApplication && Path.IsPathFullyQualified(target) && !separateBrowserTarget &&
                        !WindowsApplicationWindows.IsCommandLauncher(target, existingArguments) &&
                        applicationWindows.TryToggle(request.Source.StableId, target, browser))
                        return new(request.Generation, ShellLaunchStatus.Dispatched);

                    if (request.Mode == ShellLaunchMode.NewWindow)
                    {
                        var extraArguments = launch.NewWindowArguments;
                        if (string.IsNullOrWhiteSpace(extraArguments) && browser && !WindowsApplicationWindows.HasBrowserApp(existingArguments) &&
                            !WindowsApplicationWindows.HasNewWindowSwitch(existingArguments))
                            extraArguments = "--new-window";

                        if (!string.IsNullOrWhiteSpace(extraArguments))
                            parameters = isFileShortcut || string.IsNullOrWhiteSpace(parameters)
                                ? extraArguments : parameters + " " + extraArguments;
                    }
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            var execute = new ShellExecuteInfo
            {
                Size = (uint)Marshal.SizeOf<ShellExecuteInfo>(),
                Mask = noErrorUi | (pidl != 0 ? invokeIdList : 0),
                Owner = request.OwnerHwnd,
                File = pidl == 0 ? file : null,
                Parameters = parameters,
                Directory = workingDirectory,
                Show = showNormal,
                IdList = pidl
            };
            if (ShellExecuteExW(ref execute))
                return new(request.Generation, ShellLaunchStatus.Dispatched);

            int code = Marshal.GetLastPInvokeError();
            return new(request.Generation, ShellErrors.LaunchStatus(code), code);
        }
        finally
        {
            Marshal.FreeCoTaskMem(pidl);
        }
    }

    private static string? Expand(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Environment.ExpandEnvironmentVariables(value);

    private static void ConfirmLocalFile(string path)
    {
        if (Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\", StringComparison.Ordinal) &&
            path.Length >= 3 && path[1] == ':')
        {
            _ = File.GetAttributes(path);
        }
    }

    private static LaunchResult OpenInternetShortcut(string file, LaunchRequest request, CancellationToken cancellationToken)
    {
        var type = Type.GetTypeFromCLSID(new Guid("FBF23B40-E3F0-101B-8488-00AA003E56F8"), throwOnError: true)!;
        var shortcut = Activator.CreateInstance(type)!;
        try
        {
            ((IPersistFile)shortcut).Load(file, 0);
            cancellationToken.ThrowIfCancellationRequested();
            var command = new UrlCommand
            {
                Size = (uint)Marshal.SizeOf<UrlCommand>(),
                Flags = 0x0001 | 0x0002, // Allow Shell UI and invoke the URI's default handler.
                Owner = request.OwnerHwnd
            };
            var result = ((IUniformResourceLocator)shortcut).InvokeCommand(in command);
            if (result >= 0)
                return new(request.Generation, ShellLaunchStatus.Dispatched);

            var error = ShellErrors.Win32Code(result);
            return new(request.Generation, ShellErrors.LaunchStatus(error), error);
        }
        finally
        {
            Marshal.ReleaseComObject(shortcut);
        }
    }

    public void Dispose()
    {
        foreach (var apartment in apartments)
            apartment.Dispose();
    }

    [ComImport, Guid("CABB0DA0-DA57-11CF-9974-0020AFD79762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IUniformResourceLocator
    {
        [PreserveSig]
        int SetUrl([MarshalAs(UnmanagedType.LPWStr)] string url, uint flags);

        [PreserveSig]
        int GetUrl(out nint url);

        [PreserveSig]
        int InvokeCommand(in UrlCommand command);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UrlCommand
    {
        public uint Size;
        public uint Flags;
        public nint Owner;
        public nint Verb;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public uint Size;
        public uint Mask;
        public nint Owner;
        public string? Verb;
        public string? File;
        public string? Parameters;
        public string? Directory;
        public int Show;
        public nint Instance;
        public nint IdList;
        public string? Class;
        public nint ClassKey;
        public uint Hotkey;
        public nint IconOrMonitor;
        public nint Process;
    }

    [DllImport("shell32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo execute);
}
