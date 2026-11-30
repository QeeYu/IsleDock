using QingzhouDock.Configuration;
using QingzhouDock.Services;

namespace QingzhouDock.Shell;

public static class ShellIdentity
{
    public static ShellSourceIdentity FromPath(string path)
    {
        try
        {
            path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.ExpandEnvironmentVariables(path)));
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or IOException)
        {
            // Preserve the source so the requested operation can return the appropriate diagnostic.
        }

        return new("file:" + path, path);
    }

    public static ShellSourceIdentity FromDockItem(DockItem item) =>
        item.Source.Kind switch
        {
            DockSourceKind.FileSystem when item.Source.Path is { } path => FromPath(path),
            DockSourceKind.KnownLocation when item.Source.KnownLocation is { } location =>
                new("known:" + location, KnownLocation: location),
            DockSourceKind.Url when item.Source.Path is { } url => new("url:" + url),
            _ => new("item:" + item.Id.ToString("N"))
        };

    internal static string? ParsingName(ShellSourceIdentity source) =>
        source.FileSystemPath ?? ParsingName(source.KnownLocation);

    internal static string? ParsingName(DockKnownLocation? location) => location switch
    {
        DockKnownLocation.ThisPc => "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}",
        DockKnownLocation.RecycleBin => "::{645FF040-5081-101B-9F08-00AA002F954E}",
        _ => null
    };
}
