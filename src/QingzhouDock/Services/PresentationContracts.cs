using QingzhouDock.Configuration;

namespace QingzhouDock.Services;

public enum DockFolderActivity { Preview, Held }

public sealed record DockAnchor(Guid ItemId, ScreenPixelRect Bounds, DockEdge Edge);

public sealed record DockFolderRequest(
    DockItem Item, DockAnchor Anchor, DockFolderActivity Activity, long Generation, nint OwnerHwnd,
    bool ExplicitClick = false);

public sealed record FolderPanelState(
    long Generation, bool IsOpen, bool IsPointerInside, bool IsMenuOpen, DockFolderActivity? Activity = null);

public interface IFolderPanel : IDisposable
{
    FolderPanelState State { get; }
    event EventHandler? StateChanged;
    void Open(DockFolderRequest request);
    void UpdateAnchor(long generation, DockAnchor anchor);
    void Close(long generation);
    void NotifyDirectoryChanged(string directory) { }
}

public interface IDockSurface : IDisposable
{
    void Show();
    ScreenPixelRect? CurrentBounds => null;
    bool TryActivate(Guid itemId) => false;
    bool TryGetAnchor(Guid itemId, out DockAnchor? anchor);
}

public interface ISettingsSurface : IDisposable
{
    void Show();
    void ShowItem(Guid itemId) => Show();
    void ShowTaskbar(string? scene = null) => Show();
    bool TryCloseForExit() => true;
}
