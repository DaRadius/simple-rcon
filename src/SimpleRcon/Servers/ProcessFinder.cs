using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SimpleRcon.Servers;

/// <summary>Finds server processes that the panel did not start, for example through start.bat.</summary>
public static partial class ProcessFinder
{
    public static Process? Find(string folder, int gamePort) =>
        OperatingSystem.IsWindows() ? ByPort(gamePort) : ByFolder(folder);

    public static bool PortInUse(int port) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Any(e => e.Port == port);

    /// <summary>Gets a process only if it is still the same one, because Windows reuses the numbers.</summary>
    public static Process? Reopen(int pid, DateTime startedUtc)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid);
            if (!process.HasExited && Math.Abs((process.StartTime.ToUniversalTime() - startedUtc).TotalSeconds) < 2) return process;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process?.Dispose();
        return null;
    }

    static Process? OpenJava(int pid)
    {
        Process? process = null;
        try
        {
            process = Process.GetProcessById(pid);
            if (process.ProcessName is "java" or "javaw" && !process.HasExited) return process;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        process?.Dispose();
        return null;
    }

    static Process? ByFolder(string folder)
    {
        if (!Directory.Exists("/proc")) return null;
        var want = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        foreach (var entry in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(entry), out var pid)) continue;
            try
            {
                if (new DirectoryInfo(Path.Combine(entry, "cwd")).LinkTarget != want) continue;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            if (OpenJava(pid) is { } process) return process;
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    static Process? ByPort(int port)
    {
        // Java listens on IPv6 and IPv4 together, which Windows lists under IPv6.
        var pid = ListenerPid(port, family: 23, rowSize: 56, portAt: 20, pidAt: 52)
               ?? ListenerPid(port, family: 2, rowSize: 24, portAt: 8, pidAt: 20);
        return pid is { } found ? OpenJava(found) : null;
    }

    [SupportedOSPlatform("windows")]
    static int? ListenerPid(int port, int family, int rowSize, int portAt, int pidAt)
    {
        const int ownerPidListener = 3, insufficientBuffer = 122;
        var size = 0;
        GetExtendedTcpTable(0, ref size, false, family, ownerPidListener, 0);
        for (var attempt = 0; attempt < 4; attempt++)
        {
            var table = Marshal.AllocHGlobal(size);
            try
            {
                var result = GetExtendedTcpTable(table, ref size, false, family, ownerPidListener, 0);
                if (result == insufficientBuffer) continue;
                if (result != 0) return null;
                var count = Marshal.ReadInt32(table);
                for (var i = 0; i < count; i++)
                {
                    var row = table + 4 + i * rowSize;
                    // The port is stored big-endian in the first two bytes.
                    var rowPort = Marshal.ReadByte(row, portAt) << 8 | Marshal.ReadByte(row, portAt + 1);
                    if (rowPort == port) return Marshal.ReadInt32(row, pidAt);
                }
                return null;
            }
            finally { Marshal.FreeHGlobal(table); }
        }
        return null;
    }

    [SupportedOSPlatform("windows")]
    [LibraryImport("iphlpapi.dll")]
    private static partial int GetExtendedTcpTable(nint table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, int reserved);
}
