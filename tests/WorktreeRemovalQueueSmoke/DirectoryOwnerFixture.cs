using System.Diagnostics;

internal sealed class DirectoryOwnerFixture(Process process) : IAsyncDisposable
{
    internal int Id { get; } = process.Id;
    internal DateTime StartedAt { get; } = process.StartTime.ToUniversalTime();
    internal bool Alive => !process.HasExited;
    internal static async Task<DirectoryOwnerFixture> Start(string directory, string output, CancellationToken token, bool window = false)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!) { WorkingDirectory = output, UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        if (string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase)) start.ArgumentList.Add(typeof(DirectoryOwnerFixture).Assembly.Location);
        start.ArgumentList.Add(window ? "--hold-directory-window" : "--hold-directory-users"); start.ArgumentList.Add(directory);
        var result = new DirectoryOwnerFixture(Process.Start(start)!);
        try
        {
            if (await result.process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(15), token) != "READY") throw new IOException("CWD helper failed to start");
            return result;
        }
        catch { await result.DisposeAsync(); throw; }
    }
    private readonly Process process = process;
    internal async Task Release()
    {
        if (process.HasExited) return;
        await process.StandardInput.WriteLineAsync("exit"); process.StandardInput.Close();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
    }
    public async ValueTask DisposeAsync() { await Release(); process.Dispose(); }
}
