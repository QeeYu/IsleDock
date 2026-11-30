using System.Runtime.InteropServices;

namespace QingzhouDock.ShellMenuProbe;

[StructLayout(LayoutKind.Sequential)]
internal record struct NativeRect(int Left, int Top, int Right, int Bottom);

[StructLayout(LayoutKind.Sequential)]
internal record struct FolderSettings(uint ViewMode, uint Flags);

[StructLayout(LayoutKind.Sequential)]
internal struct InvokeCommandInfo
{
    internal uint Size;
    internal uint Mask;
    internal nint Window;
    internal nint Verb;
    internal nint Parameters;
    internal nint Directory;
    internal int Show;
    internal uint HotKey;
    internal nint Icon;
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("DFD3B6B5-C10C-4BE9-85F6-A66969F402F6")]
internal interface IExplorerBrowser
{
    void Initialize(nint owner, in NativeRect area, in FolderSettings settings);
    void Destroy();
    void SetRect(nint defer, NativeRect area);
    void SetPropertyBag([MarshalAs(UnmanagedType.LPWStr)] string propertyBag);
    void SetEmptyText([MarshalAs(UnmanagedType.LPWStr)] string text);
    void SetFolderSettings(in FolderSettings settings);
    void Advise(nint events, out uint cookie);
    void Unadvise(uint cookie);
    void SetOptions(uint options);
    void GetOptions(out uint options);
    void BrowseToIDList(nint idList, uint flags);
    void BrowseToObject(nint shellObject, uint flags);
    void FillFromObject(nint shellObject, int flags);
    void RemoveAll();
    void GetCurrentView(in Guid interfaceId, out nint view);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("000214E6-0000-0000-C000-000000000046")]
internal interface IShellFolder
{
    void ParseDisplayName();
    void EnumObjects();
    void BindToObject();
    void BindToStorage();
    void CompareIDs();
    void CreateViewObject();
    void GetAttributesOf();
    void GetUIObjectOf(nint owner, uint count, in nint child, in Guid interfaceId,
        nint reserved, out nint result);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("000214E4-0000-0000-C000-000000000046")]
internal interface IContextMenu
{
    [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
    void InvokeCommand(in InvokeCommandInfo command);
    void GetCommandString(nint command, uint flags, nint reserved, nint text, uint capacity);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("000214F4-0000-0000-C000-000000000046")]
internal interface IContextMenu2
{
    [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
    void InvokeCommand(in InvokeCommandInfo command);
    void GetCommandString(nint command, uint flags, nint reserved, nint text, uint capacity);
    [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
}

[ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719")]
internal interface IContextMenu3
{
    [PreserveSig] int QueryContextMenu(nint menu, uint index, uint first, uint last, uint flags);
    void InvokeCommand(in InvokeCommandInfo command);
    void GetCommandString(nint command, uint flags, nint reserved, nint text, uint capacity);
    [PreserveSig] int HandleMenuMsg(uint message, nint wParam, nint lParam);
    [PreserveSig] int HandleMenuMsg2(uint message, nint wParam, nint lParam, out nint result);
}

internal static class ShellInterop
{
    internal static readonly Guid ExplorerBrowserClass = new("71F96385-DDD6-48D3-A0C1-AE06E8B055FB");
    internal static readonly Guid ShellViewInterface = new("000214E3-0000-0000-C000-000000000046");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHParseDisplayName(string name, nint binding, out nint pidl,
        uint attributes, out uint returnedAttributes);

    [DllImport("shell32.dll", ExactSpelling = true)]
    internal static extern int SHBindToParent(nint pidl, in Guid interfaceId, out nint parent, out nint child);

    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    internal static extern nint CreatePopupMenu();

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern bool DestroyMenu(nint menu);

    [DllImport("user32.dll", ExactSpelling = true)]
    internal static extern uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint owner, nint parameters);

    internal static nint ParseDisplayName(string name)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(name, 0, out nint pidl, 0, out _));
        return pidl;
    }

    internal static T FromOwnedPointer<T>(nint pointer) where T : class
    {
        try
        {
            return (T)Marshal.GetObjectForIUnknown(pointer);
        }
        finally
        {
            Marshal.Release(pointer);
        }
    }
}
