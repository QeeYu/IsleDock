using System.Runtime.CompilerServices;
using QingzhouDock.Configuration;

namespace QingzhouDock.Services;

internal sealed class UnavailableServices :
    IShellLaunchService, IDirectoryService, IShellIconService, IShellMenuService
{
    public static UnavailableServices Instance { get; } = new();

    public Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new LaunchResult(request.Generation, cancellationToken.IsCancellationRequested
            ? ShellLaunchStatus.Canceled : ShellLaunchStatus.Unavailable));

    public async IAsyncEnumerable<DirectoryBatch> ReadAsync(
        DirectoryRequest request, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await Task.CompletedTask;
        yield return new(request.Generation, cancellationToken.IsCancellationRequested
            ? DirectoryBatchStatus.Canceled : DirectoryBatchStatus.Unavailable, []);
    }

    public Task<ShellIconResult> GetIconAsync(ShellIconRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ShellIconResult(request.Generation, request.Source.StableId,
            cancellationToken.IsCancellationRequested ? ShellIconStatus.Canceled : ShellIconStatus.Unavailable));

    public Task<ShellMenuResult> OpenAsync(ShellMenuRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ShellMenuResult(request.Generation, cancellationToken.IsCancellationRequested
            ? ShellMenuStatus.Canceled : ShellMenuStatus.Unavailable));

    public Task CloseAsync(long generation) => Task.CompletedTask;
}

internal sealed class UnavailableFolderPanel : IFolderPanel
{
    public FolderPanelState State { get; private set; } = new(0, false, false, false);
    public event EventHandler? StateChanged;

    public void Open(DockFolderRequest request)
    {
        State = new(request.Generation, false, false, false);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void UpdateAnchor(long generation, DockAnchor anchor) { }
    public void Close(long generation) { }
    public void Dispose() { }
}
