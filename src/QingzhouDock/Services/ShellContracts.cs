using System.Collections.Immutable;
using System.Windows.Media;
using QingzhouDock.Configuration;

namespace QingzhouDock.Services;

public sealed record ShellSourceIdentity(
    string StableId,
    string? FileSystemPath = null,
    DockKnownLocation? KnownLocation = null,
    ReadOnlyMemory<byte> AbsolutePidl = default);

public enum ShellLaunchMode { Open, ToggleApplication, NewWindow }

public sealed record LaunchRequest(
    ShellSourceIdentity Source, DockLaunchTarget Launch, long Generation = 0, nint OwnerHwnd = 0,
    ShellLaunchMode Mode = ShellLaunchMode.Open);

public enum ShellLaunchStatus { Dispatched, Missing, AccessDenied, Canceled, Unavailable, Failed, RestoreUnavailable }
public sealed record LaunchResult(long Generation, ShellLaunchStatus Status, int? NativeError = null);

public interface IShellLaunchService
{
    Task<LaunchResult> LaunchAsync(LaunchRequest request, CancellationToken cancellationToken = default);
}

public sealed record DirectoryRequest(ShellSourceIdentity Directory, long Generation, int BatchSize = 64)
{
    internal bool BypassCache { get; init; }
}

public sealed record DirectoryEntry(
    ShellSourceIdentity Source, string DisplayName, DockItemKind Kind, DockLaunchTarget Launch)
{
    internal long LayoutCreationStamp { get; init; }
}

public enum DirectoryBatchStatus { Items, Completed, Missing, AccessDenied, Canceled, Unavailable, Failed }
public sealed record DirectoryBatch(
    long Generation, DirectoryBatchStatus Status, ImmutableArray<DirectoryEntry> Entries, int? NativeError = null)
{
    // Optional resolved directory identity for checking ancestors. Entry.Source still identifies the source itself.
    public string? DirectoryIdentity { get; init; }
}

public interface IDirectoryService
{
    // A stream emits zero or more Items batches, then a terminal status, or observes caller cancellation.
    IAsyncEnumerable<DirectoryBatch> ReadAsync(DirectoryRequest request, CancellationToken cancellationToken = default);
}

public sealed record ShellIconRequest(
    ShellSourceIdentity Source, int PixelSize, long Generation, DockIcon? Override = null)
{
    internal bool IsPrefetch { get; init; }
}

public enum ShellIconStatus { Loaded, Missing, Canceled, Unavailable, Failed }
public sealed record ShellIconResult(
    long Generation, string StableId, ShellIconStatus Status, ImageSource? Image = null);

public interface IShellIconService
{
    // Loaded images must be frozen before crossing threads.
    Task<ShellIconResult> GetIconAsync(ShellIconRequest request, CancellationToken cancellationToken = default);
}

public readonly record struct ScreenPixelPoint(int X, int Y);
public readonly record struct ScreenPixelRect(int Left, int Top, int Right, int Bottom);

public sealed record ShellMenuRequest(
    nint OwnerHwnd, ShellSourceIdentity Source, ScreenPixelPoint Position, long Generation);

public enum ShellMenuStatus { Canceled, CommandDispatched, Unavailable, Failed }
public sealed record ShellMenuResult(long Generation, ShellMenuStatus Status, int? NativeError = null);

public interface IShellMenuService
{
    // Complete when the menu closes, including Esc, failure and cancellation.
    Task<ShellMenuResult> OpenAsync(ShellMenuRequest request, CancellationToken cancellationToken = default);

    // Request closure of this session only. A late close must not affect a newer menu.
    Task CloseAsync(long generation);
}

public interface IShellMenuPreparation : IDisposable
{
    // The caller transfers the preparation into this menu request and can cancel it with the request token.
    Task<ShellMenuResult> ShowAsync(ShellMenuRequest request, CancellationToken cancellationToken = default);
}

public interface IDockShellCommands
{
    bool CanLocate(ShellSourceIdentity source);
    bool CanRunAs(ShellSourceIdentity source, DockItemKind kind);
    bool CanShowMoreOptions(ShellSourceIdentity source);
    Task<LaunchResult> LocateAsync(LaunchRequest request, CancellationToken cancellationToken = default);
    Task<LaunchResult> RunAsAsync(LaunchRequest request, CancellationToken cancellationToken = default);
    IShellMenuPreparation? PrepareMoreOptions(ShellSourceIdentity source) => null;
    Task<ShellMenuResult> ShowMoreOptionsAsync(ShellMenuRequest request, CancellationToken cancellationToken = default);
}
