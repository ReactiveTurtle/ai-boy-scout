namespace PluginReloadProbe;

// Test-only host bridge, not a proposed production SDK or direct session-provider access.
public interface IProbeHost
{
    string CoreId { get; }
    string DataDirectory { get; }
    void Record(string action, string version);
    Task WaitAsync(string key, CancellationToken token);
}

public interface IProbeCapability
{
    ProbeReply Read();
    Task<ProbeReply> HoldAsync(CancellationToken token);
}

public sealed record ProbeReply(string Version, string SingletonId, string ScopeId, string CoreId, string DurableState);
