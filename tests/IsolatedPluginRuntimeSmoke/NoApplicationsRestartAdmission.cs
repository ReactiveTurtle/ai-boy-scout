using ModuleContracts.Applications;

// Explicit controlled policy ONLY for the native-plugin harness: it has no TaskApplicationRuntime,
// profile store or application journal. Actual production application policy is tested separately.
internal sealed class NoApplicationsRestartAdmission : IPluginRestartApplicationAdmission
{
    public Task<IDisposable> EnterAsync(Guid operationId, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Task.FromResult<IDisposable>(new Lease());
    }
    private sealed class Lease : IDisposable { public void Dispose() { } }
}
