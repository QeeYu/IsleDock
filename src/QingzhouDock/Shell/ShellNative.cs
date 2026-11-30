using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace QingzhouDock.Shell;

internal static class ShellNative
{
    internal static readonly Guid ShellItemInterface = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    internal static nint ParsePath(string name)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(name, 0, out var pidl, 0, out _));
        return pidl;
    }

    internal static nint CopyPidl(ReadOnlyMemory<byte> bytes)
    {
        var data = bytes.Span;
        for (var offset = 0; offset <= data.Length - sizeof(ushort);)
        {
            int size = BinaryPrimitives.ReadUInt16LittleEndian(data[offset..]);
            if (size == 0 && offset == data.Length - sizeof(ushort))
            {
                var copy = Marshal.AllocCoTaskMem(data.Length);
                Marshal.Copy(bytes.ToArray(), 0, copy, data.Length);
                return copy;
            }

            if (size < sizeof(ushort) || size > data.Length - offset)
                break;
            offset += size;
        }

        throw new ArgumentException("Invalid absolute item identifier list.");
    }

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint bind, out nint pidl, uint flags, out uint attributes);

    [DllImport("shell32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern int SHCreateItemFromParsingName(
        string path, nint bind, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    internal static extern int SHCreateItemFromIDList(
        nint pidl, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out object item);

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig]
        int BindToHandler(nint bindContext, in Guid handler, in Guid iid,
            [MarshalAs(UnmanagedType.Interface)] out object result);
    }
}
