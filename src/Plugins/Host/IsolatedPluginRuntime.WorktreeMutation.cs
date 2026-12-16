using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

public sealed partial class IsolatedPluginRuntime
{
    // Общий предел владельца ресурса: API/worker не создают собственные семафоры/очереди.
    private readonly SemaphoreSlim mutationScopes = new(4, 4);

    // Host-only шов. Не import/HTTP, не выбор guard потребителем и не доказательство policy.
    // Выбор обязательного owner/binding/Git/consent/repository lock делает будущий coordinator.
    internal async Task ExecuteWorktreeMutationAsync(string ownerId, WorktreeMutationContext request,
        Func<CancellationToken, Task> mutation, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request); ArgumentNullException.ThrowIfNull(mutation);
        if (request.ProjectId == Guid.Empty || request.RequestId == Guid.Empty ||
            !ValidMutationPath(request.Repository) || !ValidMutationPath(request.Directory))
            throw new ArgumentException("Требуются исходный UUID, проект и абсолютные repository/worktree пути.");
        token.ThrowIfCancellationRequested();
        if (!await mutationScopes.WaitAsync(0, token))
            throw new InvalidOperationException("Достигнут предел4 защищённых операций; очередь не создавалась. Повторите только проверку после завершения текущей работы.");
        IsolatedGuardOutcome outcome;
        try { outcome = await RunWorktreeMutationAsync(ownerId, request, mutation, token); }
        finally { mutation = null!; mutationScopes.Release(); }
        outcome.DemandSuccess(token);
    }

    private async Task<IsolatedGuardOutcome> RunWorktreeMutationAsync(string id, WorktreeMutationContext request,
        Func<CancellationToken, Task> mutation, CancellationToken token)
    {
        IsolatedExportLease? generationLease = null;
        IPluginWorktreeMutationGuard? owner = null;
        IAsyncDisposable? guard = null;
        IsolatedGuardOutcome? outcome = null;
        try
        {
            if (!slots.TryGetValue(id, out var slot) || !slot.Manifest.Exports.Contains(IsolatedExports.WorktreeMutationGuard, StringComparer.Ordinal))
                throw new InvalidOperationException("Обязательный guard владельца отсутствует; callback не вызван. Восстановите совместимый пакет/host без прямого fallback.");
            generationLease = await slot.AcquireExportAsync(request.ProjectId, token);
            owner = generationLease.Resolve<IPluginWorktreeMutationGuard>();
            IsolatedExports.DemandMutationGuard(owner, id);
            await DemandMutationRepositoryAsync(request, token);
            guard = await owner.EnterAsync(request with { }, token)
                ?? throw new InvalidOperationException("Владелец не подтвердил удерживаемый guard; callback не вызван.");
            await slot.DemandExportProjectAsync(request.ProjectId, token);
            await DemandMutationRepositoryAsync(request, token);
            token.ThrowIfCancellationRequested();
            // Не использовать WaitAsync(token): отмена не доказывает окончания callback/его finally.
            await mutation(token);
        }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { outcome = IsolatedGuardOutcome.Failure(error); }
        finally
        {
            mutation = null!;
            try { if (guard is not null) await guard.DisposeAsync(); }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            { outcome = IsolatedGuardOutcome.Failure(error); }
            finally
            {
                guard = null; owner = null;
                try { if (generationLease is not null) await generationLease.DisposeAsync(); }
                catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
                { outcome = IsolatedGuardOutcome.Failure(error); }
                finally { generationLease = null; }
            }
        }
        return outcome ?? new();
    }

    private async Task DemandMutationRepositoryAsync(WorktreeMutationContext request, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var actual = await scope.ServiceProvider.GetRequiredService<IPluginProjectContext>().RepositoryAsync(request.ProjectId, token);
        if (!string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(actual)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Repository)), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidOperationException("Корень проекта изменился; защищённая операция не началась. Перечитайте контекст.");
    }

    private static bool ValidMutationPath(string path) => !string.IsNullOrWhiteSpace(path) && path.Length <= 4096 &&
        !path.Any(char.IsControl) && Path.IsPathFullyQualified(path);
}
