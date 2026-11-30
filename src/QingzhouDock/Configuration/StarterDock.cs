using System.Runtime.InteropServices;

namespace QingzhouDock.Configuration;

internal static class StarterDock
{
    internal static readonly DockItem ThisPc = Known("dba62e19-b64f-4ddc-ae9f-718f445be5d5", "此电脑", DockKnownLocation.ThisPc);
    internal static readonly DockItem RecycleBin = Known("ba8b36d6-3015-430b-9059-6b8eefcd146b", "回收站", DockKnownLocation.RecycleBin);

    internal static DockConfiguration Create()
    {
        string? downloads = DownloadsPath();
        return new()
        {
            Layout = new(BackgroundOpacity: 0, IconSpacing: 8, Magnification: 1.25),
            Items = downloads is null ? [ThisPc, RecycleBin] :
                [ThisPc, new(new Guid("26dc48bb-d2f7-4d27-bd03-8291a566c56a"), "下载", DockItemKind.Folder,
                    new(DockSourceKind.FileSystem, downloads), new(DockLaunchKind.ShellItem, downloads),
                    FolderOpenMode: FolderOpenMode.Grid), RecycleBin]
        };
    }

    private static DockItem Known(string id, string name, DockKnownLocation location) =>
        new(new Guid(id), name, DockItemKind.SystemLocation, new(DockSourceKind.KnownLocation, KnownLocation: location),
            new(DockLaunchKind.KnownLocation, KnownLocation: location));

    private static string? DownloadsPath()
    {
        var folder = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        int result = SHGetKnownFolderPath(in folder, 0, 0, out nint buffer);
        try { return result >= 0 ? Marshal.PtrToStringUni(buffer) : null; }
        finally { Marshal.FreeCoTaskMem(buffer); }
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetKnownFolderPath(in Guid folder, uint flags, nint token, out nint path);
}
