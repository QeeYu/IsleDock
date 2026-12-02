using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using Microsoft.Win32.SafeHandles;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

public sealed class WindowsShellLaunchService : IShellLaunchService, IDisposable
{
    private readonly ShellApartment[] apartments;
    private readonly WindowsApplicationWindows applicationWindows = new();
    private readonly WindowsApplicationProcesses applicationProcesses = new();
    private int nextApartment;

    public WindowsShellLaunchService() =>
        apartments = [new("Dock Shell Launch 1", applicationProcesses.Dispose), new("Dock Shell Launch 2")];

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
        const uint keepProcessHandle = 0x00000040;
        const int showNormal = 1;
        var launch = request.Launch;
        var sourcePath = request.Source.FileSystemPath;
        var extension = Path.GetExtension(sourcePath);
        var isFileShortcut = string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase);
        var isInternetShortcut = string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase);
        var isShortcut = isFileShortcut || isInternetShortcut;
        var appsFolderTarget = launch.Kind == DockLaunchKind.ShellItem && !isShortcut
            ? WindowsApplicationProperties.AppsFolderId(launch.Target) : null;
        var useShellIdentity = launch.Kind == DockLaunchKind.KnownLocation ||
            (launch.Kind == DockLaunchKind.ShellItem && launch.Target is null && sourcePath is null) || appsFolderTarget is not null;
        var file = isShortcut ? sourcePath : launch.Target ?? sourcePath;
        var workingDirectory = isShortcut ? null : Expand(launch.WorkingDirectory);
        var parameters = isShortcut ? null : launch.Arguments;
        string? trackedExecutable = null;
        string? trackedArguments = null;
        nint pidl = 0;
        try
        {
            if (useShellIdentity)
            {
                if (!request.Source.AbsolutePidl.IsEmpty)
                    pidl = ShellNative.CopyPidl(request.Source.AbsolutePidl);
                else if (appsFolderTarget is not null)
                    pidl = ShellNative.ParsePath(launch.Target!);
                else if (ShellIdentity.ParsingName(launch.KnownLocation ?? request.Source.KnownLocation) is { } name)
                    pidl = ShellNative.ParsePath(name);
                else
                    return new(request.Generation, ShellLaunchStatus.Unavailable);

                if (request.Mode == ShellLaunchMode.ToggleApplication && launch.Kind == DockLaunchKind.ShellItem &&
                    (appsFolderTarget ?? WindowsApplicationProperties.ReadAppsFolderId(pidl)) is { } applicationId)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (applicationWindows.Toggle(request.Source.StableId, null, applicationId, chromiumBrowser: false,
                        cancellationToken) is { } status)
                        return new(request.Generation, status);
                }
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

                if (request.Mode != ShellLaunchMode.Open && launch.Kind is DockLaunchKind.Program or DockLaunchKind.ShellItem)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var existingArguments = isFileShortcut ? link?.Arguments : launch.Arguments;
                    var isExecutable = target is not null && Path.GetExtension(target).Equals(".exe", StringComparison.OrdinalIgnoreCase);
                    var browser = isExecutable && WindowsApplicationWindows.IsChromiumBrowser(target!);
                    var commandLauncher = isExecutable && WindowsApplicationWindows.IsCommandLauncher(target!);
                    var needsShellId = (browser && WindowsApplicationWindows.HasBrowserTarget(existingArguments)) ||
                        (commandLauncher && !string.IsNullOrWhiteSpace(existingArguments));
                    var applicationId = isExecutable || target is null ? link?.ApplicationId : null;
                    applicationId ??= WindowsApplicationProperties.AppsFolderId(target);
                    if (string.IsNullOrEmpty(applicationId) && string.Equals(Path.GetFileName(target), "explorer.exe", StringComparison.OrdinalIgnoreCase) &&
                        WindowsApplicationWindows.ReadArguments(existingArguments).ToArray() is [var argument])
                        applicationId = WindowsApplicationProperties.AppsFolderId(argument);
                    if (string.IsNullOrWhiteSpace(applicationId))
                        applicationId = null;

                    var executable = isExecutable && !needsShellId && Path.IsPathFullyQualified(target!)
                        ? WindowsApplicationProcesses.CanonicalExecutable(target!) : null;
                    if (executable is not null && !browser && !commandLauncher)
                    {
                        trackedExecutable = executable;
                        trackedArguments = existingArguments;
                    }
                    if (request.Mode == ShellLaunchMode.ToggleApplication && (executable is not null || applicationId is not null))
                    {
                        var matchChild = trackedExecutable is null ? null :
                            applicationProcesses.MatchChildren(request.Source.StableId, trackedExecutable, trackedArguments);
                        if (applicationWindows.Toggle(request.Source.StableId, executable, applicationId, browser,
                            cancellationToken, matchChild) is { } status)
                            return new(request.Generation, status);
                    }

                    if (request.Mode == ShellLaunchMode.NewWindow && (isExecutable || applicationId is not null))
                    {
                        var extraArguments = browser
                            ? WindowsApplicationWindows.BrowserNewWindowArguments(existingArguments, launch.NewWindowArguments)
                            : launch.NewWindowArguments;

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
                Mask = noErrorUi | (pidl != 0 ? invokeIdList : 0) | (trackedExecutable is not null ? keepProcessHandle : 0),
                Owner = request.OwnerHwnd,
                File = pidl == 0 ? file : null,
                Parameters = parameters,
                Directory = workingDirectory,
                Show = showNormal,
                IdList = pidl
            };
            if (ShellExecuteExW(ref execute))
            {
                if (execute.Process != 0 && trackedExecutable is not null)
                    applicationProcesses.Remember(request.Source.StableId, trackedExecutable, trackedArguments,
                        new SafeProcessHandle(execute.Process, ownsHandle: true));
                return new(request.Generation, ShellLaunchStatus.Dispatched);
            }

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
