using System.ComponentModel;
using System.Runtime.InteropServices;
using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

internal sealed class WindowsDockShellCommands : IDockShellCommands, IDisposable
{
    private static readonly TimeSpan MenuHandlerTimeout = TimeSpan.FromSeconds(5);
    private readonly ShellApartment apartment = new("Dock Shell Commands");
    private readonly ShellApartment menuApartment = new("Dock Shell Menu");

    public bool CanLocate(ShellSourceIdentity source) =>
        ExpandedPath(source.FileSystemPath) is { } path && Path.GetDirectoryName(path) is not null;

    public bool CanRunAs(ShellSourceIdentity source, DockItemKind kind) =>
        kind is DockItemKind.Application or DockItemKind.Shortcut &&
        ExpandedPath(source.FileSystemPath) is { } path && IsExecutableOrShortcut(path);

    public bool CanShowMoreOptions(ShellSourceIdentity source) =>
        !source.AbsolutePidl.IsEmpty || source.KnownLocation is not null || ExpandedPath(source.FileSystemPath) is not null;

    public Task<LaunchResult> LocateAsync(LaunchRequest request, CancellationToken cancellationToken = default) =>
        DispatchAsync(request, () => Locate(request.Source, cancellationToken), cancellationToken);

    public Task<LaunchResult> RunAsAsync(LaunchRequest request, CancellationToken cancellationToken = default) =>
        DispatchAsync(request, () => RunAs(request, cancellationToken), cancellationToken);

    public async Task<ShellMenuResult> ShowMoreOptionsAsync(
        ShellMenuRequest request, CancellationToken cancellationToken = default)
    {
        if (!CanShowMoreOptions(request.Source))
            return new(request.Generation, ShellMenuStatus.Unavailable);

        using var menuCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var tracking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var invoking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var menu = OpenExtendedMenuAsync(request, menuCancellation.Token, tracking, invoking);
        try
        {
            // Bound the wait for Shell extension code. An open menu can remain interactive indefinitely.
            if (await Task.WhenAny(menu, tracking.Task).WaitAsync(MenuHandlerTimeout, cancellationToken)
                .ConfigureAwait(false) == menu ||
                await Task.WhenAny(menu, invoking.Task).WaitAsync(cancellationToken).ConfigureAwait(false) == menu)
                return await menu.ConfigureAwait(false);

            return await menu.WaitAsync(MenuHandlerTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(request.Generation, ShellMenuStatus.Canceled);
        }
        catch (TimeoutException)
        {
            // A verb can already be handling the command in its own modal dialog.
            return invoking.Task.IsCompleted ? new(request.Generation, ShellMenuStatus.CommandDispatched) :
                new(request.Generation, ShellMenuStatus.Failed, 1460);
        }
        finally
        {
            menuCancellation.Cancel();
        }
    }

    private async Task<ShellMenuResult> OpenExtendedMenuAsync(ShellMenuRequest request, CancellationToken cancellationToken,
        TaskCompletionSource tracking, TaskCompletionSource invoking)
    {
        try
        {
            return await menuApartment.RunAsync(() => WindowsExtendedMenu.Show(request, cancellationToken,
                () => tracking.TrySetResult(), () => invoking.TrySetResult()), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(request.Generation, ShellMenuStatus.Canceled);
        }
        catch (Exception error) when (IsShellError(error))
        {
            return new(request.Generation, ShellMenuStatus.Failed, ErrorCode(error));
        }
    }

    private async Task<LaunchResult> DispatchAsync(LaunchRequest request, Func<ShellLaunchStatus> action,
        CancellationToken cancellationToken)
    {
        try
        {
            var status = await apartment.RunAsync(action, cancellationToken).ConfigureAwait(false);
            return new(request.Generation, status);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return new(request.Generation, ShellLaunchStatus.Canceled);
        }
        catch (Exception error) when (IsShellError(error))
        {
            int code = ErrorCode(error);
            var status = ShellErrors.IsMissing(code) ? ShellLaunchStatus.Missing :
                ShellErrors.IsCanceled(code) ? ShellLaunchStatus.Canceled :
                ShellErrors.IsDenied(code) ? ShellLaunchStatus.AccessDenied :
                ShellErrors.IsUnavailable(code) ? ShellLaunchStatus.Unavailable : ShellLaunchStatus.Failed;
            return new(request.Generation, status, code);
        }
    }

    private static ShellLaunchStatus Locate(ShellSourceIdentity source, CancellationToken cancellationToken)
    {
        var path = ExpandedPath(source.FileSystemPath);
        if (path is null || Path.GetDirectoryName(path) is null)
            return ShellLaunchStatus.Unavailable;

        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.Directory) == 0 && IsShortcut(path))
        {
            try
            {
                var target = ExpandedPath(WindowsShellLink.Read(path, readArguments: false).Target);
                if (target is not null && (File.Exists(target) || Directory.Exists(target)))
                    path = target;
            }
            catch (Exception error) when (IsShellError(error))
            {
                // If a shortcut cannot resolve, reveal the shortcut itself.
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var id = ShellNative.ParsePath(path);
        try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(id, 0, 0, 0)); }
        finally { Marshal.FreeCoTaskMem(id); }
        return ShellLaunchStatus.Dispatched;
    }

    private static ShellLaunchStatus RunAs(LaunchRequest request, CancellationToken cancellationToken)
    {
        var source = ExpandedPath(request.Source.FileSystemPath);
        var target = request.Launch.Kind == DockLaunchKind.Program ? ExpandedPath(request.Launch.Target) : source;
        if (source is null || target is null || !IsExecutableOrShortcut(target))
            return ShellLaunchStatus.Unavailable;

        if ((File.GetAttributes(target) & FileAttributes.Directory) != 0)
            return ShellLaunchStatus.Unavailable;
        bool isShortcut = IsShortcut(target);
        if (isShortcut)
        {
            var linkTarget = ExpandedPath(WindowsShellLink.Read(target, readArguments: false).Target);
            if (linkTarget is null || !IsExecutable(linkTarget))
                return ShellLaunchStatus.Unavailable;
            if ((File.GetAttributes(linkTarget) & FileAttributes.Directory) != 0)
                return ShellLaunchStatus.Unavailable;
        }

        var execute = new ExecuteInfo
        {
            Size = (uint)Marshal.SizeOf<ExecuteInfo>(),
            Mask = 0x100,
            Owner = request.OwnerHwnd,
            Verb = "runas",
            File = target,
            Parameters = isShortcut ? null : request.Launch.Arguments,
            Directory = isShortcut ? null : ExpandedPath(request.Launch.WorkingDirectory) ?? Path.GetDirectoryName(target),
            Show = 1
        };
        cancellationToken.ThrowIfCancellationRequested();
        if (!ShellExecuteExW(ref execute))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return ShellLaunchStatus.Dispatched;
    }

    private static bool IsExecutable(string path) =>
        string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase);

    private static bool IsShortcut(string path) =>
        string.Equals(Path.GetExtension(path), ".lnk", StringComparison.OrdinalIgnoreCase);

    private static bool IsExecutableOrShortcut(string path) => IsExecutable(path) || IsShortcut(path);

    private static string? ExpandedPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        string path = Environment.ExpandEnvironmentVariables(value);
        return Path.IsPathFullyQualified(path) ? path : null;
    }

    private static bool IsShellError(Exception error) => error is Win32Exception or COMException or
        IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException or NotSupportedException;

    private static int ErrorCode(Exception error) => error is Win32Exception native
        ? native.NativeErrorCode
        : ShellErrors.Win32Code(error.HResult);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ExecuteInfo
    {
        public uint Size, Mask;
        public nint Owner;
        public string? Verb, File, Parameters, Directory;
        public int Show;
        public nint Instance, IdList;
        public string? ClassName;
        public nint ClassKey;
        public uint HotKey;
        public nint IconOrMonitor, Process;
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHOpenFolderAndSelectItems(nint folder, uint count, nint children, uint flags);

    [DllImport("shell32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShellExecuteExW(ref ExecuteInfo execute);

    public void Dispose()
    {
        menuApartment.Dispose();
        apartment.Dispose();
    }
}
