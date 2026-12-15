using System.Runtime.InteropServices;

internal static class DirectoryWindowFixture
{
    // Own helper process only: WM_CLOSE destroys its visible native window and
    // exits cooperatively. stdin is a separate cleanup path, never a kill command.
    internal static void Run(string path)
    {
        Environment.CurrentDirectory = Path.GetFullPath(path);
        using var ready = new ManualResetEventSlim(); nint window = 0;
        var thread = new Thread(() =>
        {
            window = CreateWindowExW(0, "STATIC", "TodoGraph — owned stop fixture", 0x10CF0000, 20, 20, 400, 140, 0, 0, 0, 0);
            ready.Set();
            if (window == 0) return;
            while (IsWindow(window) && GetMessageW(out var message, 0, 0, 0) > 0) { TranslateMessage(ref message); DispatchMessageW(ref message); }
            Environment.Exit(0); // Normal exit of THIS disposable helper after WM_CLOSE.
        });
        thread.Start();
        if (!ready.Wait(TimeSpan.FromSeconds(15)) || window == 0) throw new IOException("Owned window fixture did not start");
        Console.WriteLine("READY"); Console.ReadLine();
        PostMessageW(window, 0x0010, 0, 0);
        if (!thread.Join(TimeSpan.FromSeconds(15))) throw new IOException("Owned window fixture did not close");
    }
    [StructLayout(LayoutKind.Sequential)] private struct Message { public nint Window; public uint Id; public nuint WParam; public nint LParam; public uint Time; public int X, Y; public uint Private; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowExW(uint extended, string className, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] private static extern int GetMessageW(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessageW(ref Message message);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessageW(nint window, uint message, nuint wparam, nint lparam);
}
