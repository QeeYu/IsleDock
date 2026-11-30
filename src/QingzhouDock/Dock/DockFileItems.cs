using QingzhouDock.Configuration;

namespace QingzhouDock.Dock;

internal static class DockFileItems
{
    internal static DockItem? FromPath(string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            return null;
        }

        DockItemKind kind = Directory.Exists(fullPath) ? DockItemKind.Folder : Path.GetExtension(fullPath).ToLowerInvariant() switch
        {
            ".lnk" => DockItemKind.Shortcut,
            ".url" => DockItemKind.InternetShortcut,
            ".exe" => DockItemKind.Application,
            _ => DockItemKind.Document
        };
        string name = kind is DockItemKind.Shortcut or DockItemKind.InternetShortcut or DockItemKind.Application
            ? Path.GetFileNameWithoutExtension(fullPath)
            : Path.GetFileName(fullPath);
        return new DockItem(Guid.NewGuid(), string.IsNullOrWhiteSpace(name) ? fullPath : name, kind,
            new DockItemSource(DockSourceKind.FileSystem, fullPath), new DockLaunchTarget(DockLaunchKind.ShellItem));
    }
}
