using System;
using System.ComponentModel;
using System.Runtime.InteropServices;

// Test-only, non-inheritable handles. No termination API and no limit-setting API.
public static class SpikeJob
{
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern IntPtr OpenJobObjectW(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError=true)]
    static extern bool QueryInformationJobObject(IntPtr job, int kind, IntPtr data, uint length, out uint returned);
    [DllImport("kernel32.dll")]
    public static extern bool CloseHandle(IntPtr handle);

    public static IntPtr Create(string name)
    {
        IntPtr h = CreateJobObjectW(IntPtr.Zero, name);
        int error = Marshal.GetLastWin32Error();
        if (h == IntPtr.Zero) throw new Win32Exception(error);
        if (error == 183) { CloseHandle(h); throw new Exception("Unexpected named Job collision"); }
        return h;
    }
    public static int Collision(string name)
    {
        IntPtr h = CreateJobObjectW(IntPtr.Zero, name);
        int error = Marshal.GetLastWin32Error();
        if (h == IntPtr.Zero) throw new Win32Exception(error);
        CloseHandle(h);
        return error;
    }
    public static void AssignSelf(IntPtr h)
    {
        using (var p = System.Diagnostics.Process.GetCurrentProcess())
            if (!AssignProcessToJobObject(h, p.Handle)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public static uint Flags(IntPtr h)
    {
        // This fixed-layout information class requires the exact native structure size.
        uint length = IntPtr.Size == 8 ? 144u : 112u;
        IntPtr b = Marshal.AllocHGlobal((int)length);
        try {
            uint size;
            if (!QueryInformationJobObject(h, 9, b, length, out size)) throw new Win32Exception(Marshal.GetLastWin32Error());
            return unchecked((uint)Marshal.ReadInt32(b, 16));
        } finally { Marshal.FreeHGlobal(b); }
    }
    public static object Observe(string name)
    {
        IntPtr h = OpenJobObjectW(4, false, name); // JOB_OBJECT_QUERY
        if (h == IntPtr.Zero) {
            int error = Marshal.GetLastWin32Error();
            if (error == 2) return new { state = "missing", pids = new long[0], error };
            throw new Win32Exception(error); // Never equate denied/error with missing.
        }
        try {
            const int capacity = 64;
            IntPtr b = Marshal.AllocHGlobal(8 + capacity * IntPtr.Size);
            try {
                uint size;
                if (!QueryInformationJobObject(h, 3, b, (uint)(8 + capacity * IntPtr.Size), out size))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                int assigned = Marshal.ReadInt32(b), count = Marshal.ReadInt32(b, 4);
                if (assigned != count || count > capacity) throw new Exception("Truncated Job membership");
                long[] ids = new long[count];
                for (int i=0; i<count; i++) ids[i] = Marshal.ReadIntPtr(b, 8+i*IntPtr.Size).ToInt64();
                return new { state = count == 0 ? "empty" : "members", pids = ids, flags = Flags(h) };
            } finally { Marshal.FreeHGlobal(b); }
        } finally { CloseHandle(h); }
    }
    // Test custodian acquires its own explicit, non-inheritable QUERY handle.
    // Never create/recreate an object when recovering a name.
    public static IntPtr OpenQuery(string name)
    {
        IntPtr h = OpenJobObjectW(4, false, name);
        if (h == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        return h;
    }
}
