using QingzhouDock.Services;

namespace QingzhouDock.Shell;

internal static class ShellErrors
{
    internal static int Win32Code(int hresult) =>
        (hresult & unchecked((int)0xffff0000)) == unchecked((int)0x80070000)
            ? hresult & 0xffff : hresult;

    internal static bool IsMissing(int code) => code is 2 or 3;
    internal static bool IsDenied(int code) => code is 5 or 65 or 740 or 1314 or unchecked((int)0x80270002);
    internal static bool IsCanceled(int code) => code is 995 or 1223 or unchecked((int)0x80004004) or unchecked((int)0x80270000);
    internal static bool IsUnavailable(int code) => code is 21 or 51 or 53 or 64 or 67 or 1155 or 1231 or 1460
        or unchecked((int)0x80270036) or unchecked((int)0x80270037)
        or unchecked((int)0x80270038) or unchecked((int)0x8027003a);

    internal static ShellLaunchStatus LaunchStatus(int code)
    {
        if (IsMissing(code))
            return ShellLaunchStatus.Missing;
        if (IsDenied(code))
            return ShellLaunchStatus.AccessDenied;
        if (IsCanceled(code))
            return ShellLaunchStatus.Canceled;
        if (IsUnavailable(code))
            return ShellLaunchStatus.Unavailable;
        return ShellLaunchStatus.Failed;
    }
}
