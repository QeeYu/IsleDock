using System.Runtime.InteropServices;

namespace QingzhouDock.Shell;

internal static class WindowsApplicationProperties
{
    private static readonly PropertyKey applicationId = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
    private static readonly Guid propertyStore = typeof(IPropertyStore).GUID;

    internal static string? ReadWindowId(nint window)
    {
        if (SHGetPropertyStoreForWindow(window, in propertyStore, out var properties) < 0)
            return null;

        try
        {
            return ReadId(properties);
        }
        finally
        {
            Marshal.ReleaseComObject(properties);
        }
    }

    internal static string? ReadId(object source)
    {
        if (source is not IPropertyStore properties || properties.GetValue(in applicationId, out var value) < 0)
            return null;

        try
        {
            const ushort wideString = 31;
            return value.Type == wideString && value.Value != 0 ? Marshal.PtrToStringUni(value.Value) : null;
        }
        finally
        {
            _ = PropVariantClear(ref value);
        }
    }

    internal static string? ReadAppsFolderId(nint pidl)
    {
        const uint desktopAbsoluteParsing = 0x80028000;
        if (pidl == 0 || SHGetNameFromIDList(pidl, desktopAbsoluteParsing, out var name) < 0)
            return null;

        try
        {
            return AppsFolderId(Marshal.PtrToStringUni(name));
        }
        finally
        {
            Marshal.FreeCoTaskMem(name);
        }
    }

    internal static string? AppsFolderId(string? target)
    {
        const string appsFolder = @"shell:AppsFolder\";
        const string parsingFolder = @"::{4234d49b-0245-4df3-b780-3893943456e1}\";
        const string shellParsingFolder = "shell:" + parsingFolder;
        var id = target switch
        {
            _ when target?.StartsWith(appsFolder, StringComparison.OrdinalIgnoreCase) == true => target[appsFolder.Length..],
            _ when target?.StartsWith(parsingFolder, StringComparison.OrdinalIgnoreCase) == true => target[parsingFolder.Length..],
            _ when target?.StartsWith(shellParsingFolder, StringComparison.OrdinalIgnoreCase) == true => target[shellParsingFolder.Length..],
            _ => null
        };
        return !string.IsNullOrWhiteSpace(id) && !id.Contains('\\') && !id.Contains('/') ? id : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropertyKey(Guid Format, uint PropertyId);

    // Windows x64 PROPVARIANT union starts at offset 8 and includes a 16-byte counted-array layout.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropertyValue
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Value;
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(in PropertyKey key, out PropertyValue value);
    }

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetPropertyStoreForWindow(nint window, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out object properties);

    [DllImport("shell32.dll", ExactSpelling = true)]
    private static extern int SHGetNameFromIDList(nint pidl, uint form, out nint name);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropertyValue value);
}
