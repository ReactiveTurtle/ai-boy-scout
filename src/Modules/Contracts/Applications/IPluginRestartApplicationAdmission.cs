namespace ModuleContracts.Applications;

/// <summary>Mandatory host-composition policy for full-host restart. Not a plugin SDK import,
/// installation permission, process owner or alternate application registry.</summary>
public interface IPluginRestartApplicationAdmission
{
    Task<IDisposable> EnterAsync(Guid operationId, CancellationToken token);
}
