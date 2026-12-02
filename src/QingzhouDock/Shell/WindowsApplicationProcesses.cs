using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace QingzhouDock.Shell;

internal sealed class WindowsApplicationProcesses : IDisposable
{
    private const uint QueryLimitedInformation = 0x1000;
    private readonly Dictionary<string, Queue<Launch>> launches = new(StringComparer.OrdinalIgnoreCase);

    internal void Remember(string sourceId, string executable, string? arguments, SafeProcessHandle process)
    {
        var pid = GetProcessId(process);
        if (pid == 0 || !GetProcessTimes(process, out var started, out _, out _, out _) ||
            ReadImage(process, new StringBuilder(32768)) is not { } image ||
            !string.Equals(executable, CanonicalExecutable(image), StringComparison.OrdinalIgnoreCase))
        {
            process.Dispose();
            return;
        }

        if (!launches.TryGetValue(sourceId, out var history))
        {
            if (launches.Count >= 64)
                Dispose();
            launches.Add(sourceId, history = new Queue<Launch>());
        }
        if (history.Count >= 4)
            history.Dequeue().Process.Dispose();
        history.Enqueue(new(executable, arguments, process, pid, started));
    }

    internal Func<string, uint, long, bool>? MatchChildren(string sourceId, string executable, string? arguments)
    {
        if (!launches.TryGetValue(sourceId, out var history) || Path.GetDirectoryName(executable) is not { } directory ||
            directory.Equals(Path.GetPathRoot(directory), StringComparison.OrdinalIgnoreCase))
            return null;

        var related = history.Where(launch => string.Equals(launch.Executable, executable, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(launch.Arguments, arguments, StringComparison.Ordinal)).ToArray();
        if (related.Length == 0)
            return null;

        var directoryPrefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        Dictionary<uint, uint>? parents = null;
        return (image, processId, started) =>
        {
            // A launcher can own other applications later. Use only its early children under the same installation directory.
            const long startupWindow = 15 * TimeSpan.TicksPerSecond;
            if (!image.StartsWith(directoryPrefix, StringComparison.OrdinalIgnoreCase) ||
                !related.Any(launch => started >= launch.Started && started - launch.Started <= startupWindow))
                return false;

            parents ??= ReadParents();
            if (!parents.TryGetValue(processId, out var parent))
                return false;

            return related.Any(launch => launch.Pid == parent && started >= launch.Started && started - launch.Started <= startupWindow &&
                GetProcessTimes(launch.Process, out _, out var stopped, out _, out _) && (stopped == 0 || started <= stopped));
        };
    }

    public void Dispose()
    {
        foreach (var history in launches.Values)
            foreach (var launch in history)
                launch.Process.Dispose();
        launches.Clear();
    }

    internal static Details Read(uint process, StringBuilder buffer, bool withAppId)
    {
        using var handle = OpenProcess(QueryLimitedInformation, false, process);
        if (handle.IsInvalid)
            return default;
        _ = GetProcessTimes(handle, out var started, out _, out _, out _);
        var image = ReadImage(handle, buffer);
        uint length = (uint)buffer.Capacity;
        var appId = withAppId && GetApplicationUserModelId(handle, ref length, buffer) == 0 ? buffer.ToString() : null;
        return new(image, appId, started);
    }

    internal static HashSet<uint> FindRunning(string executable)
    {
        var candidates = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(executable));
        try
        {
            var buffer = new StringBuilder(32768);
            var matching = new HashSet<uint>();
            foreach (var candidate in candidates)
            {
                var pid = (uint)candidate.Id;
                if (Read(pid, buffer, withAppId: false).Image is { } image && MatchesExecutable(image, executable))
                    matching.Add(pid);
            }
            return matching;
        }
        finally
        {
            foreach (var candidate in candidates)
                candidate.Dispose();
        }
    }

    internal static bool MatchesExecutable(string image, string executable) =>
        string.Equals(image, executable, StringComparison.OrdinalIgnoreCase) ||
        (string.Equals(Path.GetFileName(image), Path.GetFileName(executable), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(CanonicalExecutable(image), executable, StringComparison.OrdinalIgnoreCase));

    private static string? ReadImage(SafeProcessHandle process, StringBuilder buffer)
    {
        uint length = (uint)buffer.Capacity;
        return QueryFullProcessImageNameW(process, 0, buffer, ref length) ? buffer.ToString() : null;
    }

    internal static string CanonicalExecutable(string file)
    {
        var fullPath = WithoutDevicePrefix(Path.GetFullPath(file));
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return fullPath;

        // Resolve a local junction, symbolic link or short path without opening the executable for data access.
        using var handle = CreateFileW(fullPath, 0, 7, 0, 3, 0, 0);
        if (handle.IsInvalid)
            return fullPath;
        var path = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandleW(handle, path, (uint)path.Capacity, 0);
        return length > 0 && length < path.Capacity ? WithoutDevicePrefix(path.ToString()) : fullPath;
    }

    private static string WithoutDevicePrefix(string file)
    {
        if (file.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            return @"\\" + file[8..];
        return file.StartsWith(@"\\?\", StringComparison.Ordinal) && file.Length > 5 && file[5] == ':' ? file[4..] : file;
    }

    private static Dictionary<uint, uint> ReadParents()
    {
        const uint processSnapshot = 2;
        using var snapshot = CreateToolhelp32Snapshot(processSnapshot, 0);
        var result = new Dictionary<uint, uint>();
        var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
        if (!snapshot.IsInvalid && Process32FirstW(snapshot, ref entry))
        {
            do
            {
                result[entry.Pid] = entry.ParentPid;
            } while (Process32NextW(snapshot, ref entry));
        }
        return result;
    }

    internal readonly record struct Details(string? Image, string? ApplicationId, long Started);
    private sealed record Launch(string Executable, string? Arguments, SafeProcessHandle Process, uint Pid, long Started);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size;
        public uint Usage;
        public uint Pid;
        public nuint DefaultHeap;
        public uint ModuleId;
        public uint ThreadCount;
        public uint ParentPid;
        public int BasePriority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Executable;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint process);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint GetProcessId(SafeProcessHandle process);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder image, ref uint size);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern int GetApplicationUserModelId(SafeProcessHandle process, ref uint length, StringBuilder applicationId);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint capacity, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeFileHandle CreateToolhelp32Snapshot(uint flags, uint process);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32FirstW(SafeFileHandle snapshot, ref ProcessEntry entry);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32NextW(SafeFileHandle snapshot, ref ProcessEntry entry);
}
