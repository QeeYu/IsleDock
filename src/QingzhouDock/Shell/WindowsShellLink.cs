using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace QingzhouDock.Shell;

internal sealed record WindowsShellLink(string? Target, string? Arguments, string? ApplicationId)
{
    internal static WindowsShellLink Read(string file, bool readArguments)
    {
        var type = Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"), throwOnError: true)!;
        var instance = Activator.CreateInstance(type)!;
        try
        {
            ((IPersistFile)instance).Load(file, 0);
            var link = (IShellLink)instance;
            var buffer = new StringBuilder(32768);
            const int rawPath = 4;
            Marshal.ThrowExceptionForHR(link.GetPath(buffer, buffer.Capacity, 0, rawPath));
            var target = buffer.Length == 0 ? null : buffer.ToString();
            string? arguments = null;
            if (readArguments)
            {
                buffer.Clear();
                if (link.GetArguments(buffer, buffer.Capacity) >= 0 && buffer.Length > 0)
                    arguments = buffer.ToString();
            }

            string? applicationId = null;
            if (readArguments)
            {
                applicationId = WindowsApplicationProperties.ReadId(instance);
                if (string.IsNullOrEmpty(applicationId) && target is null && link.GetIdList(out var pidl) >= 0)
                {
                    try
                    {
                        applicationId = WindowsApplicationProperties.ReadAppsFolderId(pidl);
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(pidl);
                    }
                }
            }

            return new(target, arguments, applicationId);
        }
        finally
        {
            Marshal.ReleaseComObject(instance);
        }
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        [PreserveSig] int GetPath([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int characters, nint fileData, uint flags);
        [PreserveSig] int GetIdList(out nint pidl);
        [PreserveSig] int SetIdList(nint pidl);
        [PreserveSig] int GetDescription([MarshalAs(UnmanagedType.LPWStr)] StringBuilder text, int characters);
        [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string text);
        [PreserveSig] int GetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int characters);
        [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string path);
        [PreserveSig] int GetArguments([MarshalAs(UnmanagedType.LPWStr)] StringBuilder arguments, int characters);
    }
}
