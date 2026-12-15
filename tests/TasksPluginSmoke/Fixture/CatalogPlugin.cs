using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

public sealed class CatalogPlugin : ITodoGraphPlugin
{
    private static int reads;
    public void ConfigureServices(IServiceCollection services) { }
    public void MapEndpoints(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/projects/{projectId:guid}/catalog", async (Guid projectId, IPluginProjectContext projects, CancellationToken token) =>
        Results.Text(System.Text.Json.JsonSerializer.Serialize(new { fixtureReads = Interlocked.Increment(ref reads), loaded = true, observedAt = DateTimeOffset.UtcNow, snapshot = new { worktrees = new[] { new { path = await projects.RepositoryAsync(projectId, token), branch = "feature/длинное-название-рабочей-ветки", exists = true, prunable = false } } } }), "application/json"));
}
