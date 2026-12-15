namespace TodoGraph.PluginSupport;

/// <summary>Prepare a separate index, hold Git's real index.lock, then install only after precondition checks.</summary>
public sealed class IndexTransaction : IDisposable
{
    public string TemporaryIndex { get; }
    private readonly string index;
    private readonly string lockPath;
    private FileStream? held;
    private bool installed;
    public IndexTransaction(GitObservation state)
    {
        index = state.IndexPath; lockPath = index + ".lock"; PluginGit.DemandPlain(state.GitDirectory);
        try { held = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new InvalidOperationException("Git index занят другим процессом. Чужой index.lock не удаляется."); }
        TemporaryIndex = Path.Combine(state.GitDirectory, "todograph-index-" + Guid.NewGuid().ToString("N"));
        try { if (File.Exists(index)) File.Copy(index, TemporaryIndex); }
        catch { held.Dispose(); held = null; File.Delete(lockPath); if (File.Exists(TemporaryIndex)) File.Delete(TemporaryIndex); throw; }
    }
    public async Task Initialize(string directory, CancellationToken token)
    { if (!File.Exists(TemporaryIndex)) await PluginGit.Required(directory, ["read-tree", "--empty"], token, TemporaryIndex); }
    public void Install()
    {
        if (held is null) throw new InvalidOperationException("Index lease утрачен.");
        using (var input = File.OpenRead(TemporaryIndex)) input.CopyTo(held);
        held.SetLength(held.Position); held.Flush(true); held.Dispose(); held = null;
        File.Move(lockPath, index, true); installed = true;
    }
    public void Dispose()
    {
        held?.Dispose(); held = null;
        if (!installed && File.Exists(lockPath)) File.Delete(lockPath);
        if (File.Exists(TemporaryIndex)) File.Delete(TemporaryIndex);
        if (File.Exists(TemporaryIndex + ".lock")) File.Delete(TemporaryIndex + ".lock");
    }
}
