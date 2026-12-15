namespace TodoGraph.Plugins.Host;

/// <summary>AppHost infrastructure, not a plugin capability or an installation permission.</summary>
public static class HostDeploymentActivity
{
    public static async Task<IDisposable> EnterAsync(string verificationWrapper, string sessionId, string description,
        Action<string> waiting, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(verificationWrapper) || !Path.IsPathFullyQualified(verificationWrapper) ||
            Path.GetFileName(verificationWrapper) != "invoke-verify.ps1")
            throw new InvalidOperationException("Host activity requires the authoritative absolute Recovery:VerificationWrapper.");
        PluginCatalog.DemandPlain(verificationWrapper);
        if (!File.Exists(verificationWrapper)) throw new FileNotFoundException("Workspace verification wrapper is missing.", verificationWrapper);
        var scripts = Path.GetDirectoryName(verificationWrapper)!;
        if (!File.Exists(Path.Combine(scripts, "workspace-lock.ps1"))) throw new FileNotFoundException("Compatible workspace FIFO protocol is missing.");
        var path = Path.Combine(Path.GetDirectoryName(scripts)!, "artifacts", "todograph-update.lock");
        return await WorkspaceQueueLease.AcquireAsync(path, sessionId, description, shared: true,
            wait => waiting($"Host activity waits for deployment admission: position {wait.Position}/{wait.Total}. {wait.Owner}"), token);
    }
}
