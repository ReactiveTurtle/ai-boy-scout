using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

// Внешняя IPC-граница fixture: только собственный процесс и собственные записи.
internal sealed class ObservationOwner : IAsyncDisposable
{
    private readonly CancellationTokenSource stop = new();
    private readonly Task serving;
    private readonly string pipeName;
    private readonly object gate = new();
    private readonly JsonObject state;
    private readonly Func<CancellationToken, Task>? beforeResponse;
    private int requests;
    public int Requests => Volatile.Read(ref requests);
    public Guid Id { get; } = Guid.NewGuid();
    public string Manifest { get; }
    public ObservationOwner(string repository, string worktree, Guid project, Guid owner, string component = "ExtranetApi", Func<CancellationToken, Task>? beforeResponse = null)
    {
        this.beforeResponse = beforeResponse;
        var key = Key(worktree);
        pipeName = "sm-local-launch-" + key + Id.ToString("N");
        Manifest = Path.Combine(repository, "artifacts", "local-launch", key, "runs", Id.ToString("N"), "run.json");
        state = Record(Id, worktree, project, owner, component);
        Update("building"); serving = ServeAsync();
    }
    public void Update(string value)
    {
        lock (gate)
        {
            state["state"] = value; state["updatedAt"] = TimeProvider.System.GetUtcNow().ToString("O");
            Directory.CreateDirectory(Path.GetDirectoryName(Manifest)!);
            File.WriteAllText(Manifest + ".own-next", state.ToJsonString()); File.Move(Manifest + ".own-next", Manifest, true);
        }
    }
    public static string Key(string directory) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToLowerInvariant())));
    public static JsonObject Record(Guid id, string directory, Guid project, Guid owner, string component)
    {
        using var process = Process.GetCurrentProcess();
        return new JsonObject
        {
            ["schemaVersion"] = 1, ["runId"] = id.ToString(), ["component"] = component, ["worktree"] = directory,
            ["state"] = "ready", ["mode"] = "managed", ["managedContract"] = "sm-local-launch-managed-v1",
            ["projectId"] = project.ToString(), ["ownerId"] = owner.ToString(), ["profileVersion"] = "own-observation-v1",
            ["ownerPid"] = process.Id, ["ownerCreatedAt"] = new DateTimeOffset(process.StartTime.ToUniversalTime()).ToString("O"),
            ["ownerExecutable"] = Environment.ProcessPath,
        };
    }
    private async Task ServeAsync()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                await using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(stop.Token);
                try
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop.Token); deadline.CancelAfter(TimeSpan.FromSeconds(5));
                    using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, true);
                    using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 1024, true) { AutoFlush = true };
                    var command = await reader.ReadLineAsync(deadline.Token);
                    if (command != "status") throw new InvalidOperationException("Fixture must never receive Start/Stop.");
                    Interlocked.Increment(ref requests);
                    if (beforeResponse is not null) await beforeResponse(deadline.Token);
                    string json; lock (gate) json = state.ToJsonString();
                    await writer.WriteLineAsync(json.AsMemory(), deadline.Token);
                }
                catch (IOException) { }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
    public async ValueTask DisposeAsync() { stop.Cancel(); await serving; stop.Dispose(); }
}
