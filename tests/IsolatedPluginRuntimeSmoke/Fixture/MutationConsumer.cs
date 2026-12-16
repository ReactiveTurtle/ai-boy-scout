using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;

namespace IsolatedRuntimeFixture;

internal static class MutationConsumerCallbacks
{
    internal static void Map(IEndpointRouteBuilder routes)
    {
        if (LocalState.PluginId != "mutation-consumer") return;
        routes.MapPost("/projects/{projectId:guid}/mutation/{id:guid}", async (Guid projectId, Guid id,
            [FromServices] IPluginWorktreeMutations mutations, [FromServices] IPluginProjectContext projects,
            [FromServices] IServiceProvider services, CancellationToken token) =>
        {
            if (services.GetService<IWorktreeMutationAdmission>() is not null || services.GetService<IPluginWorktreeMutationGuard>() is not null)
                throw new Exception("Host-only admission/private guard leaked to consumer DI");
            var directory = await projects.RepositoryAsync(projectId, token);
            return Results.Text(await Execute(mutations, new(projectId, id, directory, directory), token));
        });
    }
    internal static async Task<string> Execute(IPluginWorktreeMutations mutations, WorktreeMutationContext request, CancellationToken token)
    {
        var path = Path.Combine(request.Directory, request.RequestId.ToString("N"));
        try
        {
            await mutations.ExecuteAsync(request, async ct =>
            {
                var mode = await File.ReadAllTextAsync(path + ".consumer-mode", ct);
                await File.WriteAllTextAsync(path + ".effect", LocalState.Version, ct);
                try
                {
                    if (mode == "throw") throw new FixtureGuardException("Owned consumer callback failure");
                    if (mode == "hold-finally") await Task.Delay(Timeout.Infinite, ct);
                    if (mode == "hold") while (!File.Exists(path + ".callback-release")) await Task.Delay(20, ct);
                }
                finally
                {
                    if (mode == "hold-finally")
                    {
                        await File.WriteAllTextAsync(path + ".callback-cleanup", "workerTokenCancelled=" + token.IsCancellationRequested);
                        while (!File.Exists(path + ".callback-release")) await Task.Delay(20);
                    }
                    await File.WriteAllTextAsync(path + ".callback-done", LocalState.Version);
                }
            }, token);
            return "ok";
        }
        catch (Exception error) { return error.GetType().FullName + "|" + error.Message + "|inner=" + (error.InnerException?.GetType().FullName ?? "none"); }
    }
}

internal sealed class MutationConsumerWorker(IServiceScopeFactory scopes) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using var lifetime = scopes.CreateAsyncScope();
        var root = await lifetime.ServiceProvider.GetRequiredService<IPluginProjectContext>().RepositoryAsync(LocalState.ProjectId, stoppingToken);
        var next = Path.Combine(root, "worker-next");
        try
        {
            while (true)
            {
                stoppingToken.ThrowIfCancellationRequested();
                if (!File.Exists(next)) { await Task.Delay(20, stoppingToken); continue; }
                var id = Guid.Parse(await File.ReadAllTextAsync(next, stoppingToken)); File.Delete(next);
                await using var operation = scopes.CreateAsyncScope();
                var mutations = operation.ServiceProvider.GetRequiredService<IPluginWorktreeMutations>();
                var result = await MutationConsumerCallbacks.Execute(mutations, new(LocalState.ProjectId, id, root, root), stoppingToken);
                await File.WriteAllTextAsync(Path.Combine(root, id.ToString("N") + ".worker-result"), result);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}
