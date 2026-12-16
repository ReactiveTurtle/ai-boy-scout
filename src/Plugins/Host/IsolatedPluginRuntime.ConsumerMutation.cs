using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

public sealed partial class IsolatedPluginRuntime
{
    private readonly CancellationTokenSource mutationStopping = new();

    internal async Task ExecuteConsumerWorktreeMutationAsync(string consumerId, Guid generationId, WorktreeMutationContext expected,
        Func<CancellationToken, Task> mutation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(expected); ArgumentNullException.ThrowIfNull(mutation);
        if (generationId == Guid.Empty || expected.ProjectId == Guid.Empty || expected.RequestId == Guid.Empty ||
            !ValidMutationPath(expected.Repository) || !ValidMutationPath(expected.Directory))
            throw new ArgumentException("Требуются поколение вызывающего import, исходный UUID, проект и абсолютные пути.");
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(token, mutationStopping.Token);
        var ct = operation.Token; ct.ThrowIfCancellationRequested();
        if (!await mutationScopes.WaitAsync(0, ct))
            throw new InvalidOperationException("Достигнут предел4 защищённых операций; очередь не создавалась. Исходный UUID сохраните, автоматического повтора mutation нет.");
        IsolatedGuardOutcome outcome;
        try { outcome = await RunConsumerMutationAsync(consumerId, generationId, expected with { }, mutation, ct); }
        finally { mutation = null!; mutationScopes.Release(); }
        outcome.DemandSuccess(ct);
    }

    private async Task<IsolatedGuardOutcome> RunConsumerMutationAsync(string consumerId, Guid generationId, WorktreeMutationContext expected,
        Func<CancellationToken, Task> mutation, CancellationToken token)
    {
        IsolatedExportLease? consumer = null, ownerLease = null;
        AsyncServiceScope? hostScope = null;
        IWorktreeMutationAdmissionScope? admission = null;
        IPluginWorktreeMutationGuard? owner = null;
        IAsyncDisposable? guard = null;
        IsolatedGuardOutcome? outcome = null;
        try
        {
            if (!slots.TryGetValue(consumerId, out var caller)) throw new InvalidOperationException("Поколение вызывающего плагина недоступно; callback не вызван.");
            consumer = await caller.AcquireExportAsync(expected.ProjectId, token, generationId);
            hostScope = scopes.CreateAsyncScope();
            var policy = hostScope.Value.ServiceProvider.GetService<IWorktreeMutationAdmission>() ??
                throw new InvalidOperationException("Host policy mutation не подключена. Callback не вызван; требуется совместимое подключение host, не direct/shell fallback.");
            admission = await policy.EnterAsync(consumerId, expected, token) ?? throw new InvalidOperationException("Host policy не подтвердила admission.");
            var context = admission.Context;
            if (context is null || context.ProjectId != expected.ProjectId || context.RequestId != expected.RequestId ||
                !SameMutationPath(context.Repository, expected.Repository) || !SameMutationPath(context.Directory, expected.Directory))
                throw new InvalidOperationException("Host admission изменил исходный адрес/UUID; callback не вызван.");
            var selected = admission.SelectedOwnerId;
            var required = admission.RequiredGuardContract;
            if (required is not null && (required != IPluginWorktreeMutationGuard.ContractId || string.IsNullOrWhiteSpace(selected)))
                throw new InvalidOperationException("Обязательная защита повреждена/неподдержана; callback не вызван.");
            IsolatedPluginSlot? ownerSlot = null;
            if (selected is not null)
            {
                if (!slots.TryGetValue(selected, out ownerSlot)) throw new InvalidOperationException("Выбранный владелец недоступен. Восстановите исходный пакет; отсутствие guard не подтверждено.");
                ownerLease = await ownerSlot.AcquireExportAsync(context.ProjectId, token);
                var declares = ownerSlot.Manifest.Exports.Contains(IsolatedExports.WorktreeMutationGuard, StringComparer.Ordinal);
                if (required is not null && !declares) throw new InvalidOperationException("Выбранный владелец больше не объявляет обязательный guard. Восстановите совместимый пакет; требование не снято.");
                // Selected guarded owners protect mutation even BEFORE their first Start/durable pin.
                if (declares)
                {
                    owner = ownerLease.Resolve<IPluginWorktreeMutationGuard>();
                    IsolatedExports.DemandMutationGuard(owner, selected);
                    await DemandMutationRepositoryAsync(context, token);
                    guard = await owner.EnterAsync(context with { }, token) ?? throw new InvalidOperationException("Владелец не вернул удерживаемый guard; callback не вызван.");
                }
            }
            await admission.RevalidateAsync(token);
            await caller.DemandExportProjectAsync(context.ProjectId, token);
            if (ownerSlot is not null) await ownerSlot.DemandExportProjectAsync(context.ProjectId, token);
            await DemandMutationRepositoryAsync(context, token);
            token.ThrowIfCancellationRequested();
            // Await the REAL callback/finally, not WaitAsync(token). No replay or Stop on disposal.
            await mutation(token);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { outcome = IsolatedGuardOutcome.Failure(error); }
        finally
        {
            mutation = null!;
            outcome = await DisposeMutationAsync(guard, outcome); guard = null; owner = null;
            outcome = await DisposeMutationAsync(admission, outcome); admission = null;
            if (hostScope is { } owned) outcome = await DisposeMutationAsync(owned, outcome);
            hostScope = null;
            outcome = await DisposeMutationAsync(ownerLease, outcome); ownerLease = null;
            outcome = await DisposeMutationAsync(consumer, outcome); consumer = null;
        }
        return outcome ?? new();
    }

    private static async Task<IsolatedGuardOutcome?> DisposeMutationAsync(IAsyncDisposable? resource, IsolatedGuardOutcome? outcome)
    {
        try { if (resource is not null) await resource.DisposeAsync(); }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { outcome = IsolatedGuardOutcome.Failure(error); }
        finally { resource = null; }
        return outcome;
    }
    private static bool SameMutationPath(string left, string right) => ValidMutationPath(left) && ValidMutationPath(right) &&
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
