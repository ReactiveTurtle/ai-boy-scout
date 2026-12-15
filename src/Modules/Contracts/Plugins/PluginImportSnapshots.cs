namespace ModuleContracts.Plugins;

/// <summary>Read only an immutable import explicitly assigned by the trusted updater to this
/// installed plugin. Caller identity is supplied by the private host, never by plugin arguments.
/// No assignment means null Describe, not an empty archive. No export, filesystem or grant API.</summary>
public interface IPluginImportSnapshots
{
    Task<PluginImportSnapshotInfo?> DescribeAsync(string importId, CancellationToken token);
    Task<PluginImportSnapshot> ReadAsync(string importId, CancellationToken token);
}

public sealed record PluginImportSnapshotInfo(string ImportId, string SourceId, string Sha256, long Bytes);
public sealed record PluginImportSnapshot(string ImportId, string SourceId, string Sha256, string Json);
