using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Common.Processes;

public static class TcpListenerReader
{
    public static Dictionary<int, TcpListenerOwner[]> Read(IEnumerable<int> ports)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Запуск приложений поддерживается в Windows.");
        var expectedPorts = ports.ToHashSet();
        if (expectedPorts.Count == 0) return [];
        return ReadFamily(2, 24, 8, 0, 20).Concat(ReadFamily(23, 56, 20, 48, 52))
            .Where(item => expectedPorts.Contains(item.Port))
            .GroupBy(item => item.Port).ToDictionary(group => group.Key,
                group => group.Select(item => item.Pid).Distinct().Select(pid => new TcpListenerOwner(pid, Name(pid))).ToArray());
    }

    private static string? Name(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return process.ProcessName; }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception) { return null; }
    }

    private static IEnumerable<(int Port, int Pid)> ReadFamily(int family, int rowSize, int portOffset, int stateOffset, int pidOffset)
    {
        var size = 0;
        var result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, family, 3, 0); // TCP_TABLE_OWNER_PID_LISTENER
        if (result != 122 && result != 0) throw new Win32Exception((int)result);
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            result = GetExtendedTcpTable(buffer, ref size, false, family, 3, 0);
            // The table can grow between calls.
            if (result == 122)
            {
                Marshal.FreeHGlobal(buffer);
                buffer = Marshal.AllocHGlobal(size);
                result = GetExtendedTcpTable(buffer, ref size, false, family, 3, 0);
            }
            if (result != 0) throw new Win32Exception((int)result);
            var count = Marshal.ReadInt32(buffer);
            var rows = new List<(int, int)>();
            for (var i = 0; i < count; i++)
            {
                var row = IntPtr.Add(buffer, 4 + i * rowSize);
                if (Marshal.ReadInt32(row, stateOffset) != 2) continue; // LISTEN
                rows.Add(((Marshal.ReadByte(row, portOffset) << 8) | Marshal.ReadByte(row, portOffset + 1), Marshal.ReadInt32(row, pidOffset)));
            }
            return rows;
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool sort,
        int family, int tableClass, uint reserved);
}
