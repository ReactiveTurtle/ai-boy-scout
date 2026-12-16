using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(MrSearchView))]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(MrCandidate[]))]
[JsonSerializable(typeof(KnownMrView))]
internal partial class SearchJson : JsonSerializerContext;

public sealed class SearchPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddScoped<GitLabConnection>();
        services.AddScoped<GitLabReader>();
        services.AddScoped<WorktreeMrSearch>();
        services.AddScoped<KnownMrLookup>();
        services.AddSingleton<SearchCapacity>();
        services.AddSingleton<MrTagSnapshots>();
        services.AddSingleton<MrTagCache>();
        services.AddHostedService(provider => provider.GetRequiredService<MrTagCache>());
    }

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/projects/{projectId:guid}/merge-request", async (Guid projectId, string url,
            [FromServices] KnownMrLookup lookup, [FromServices] SearchCapacity capacity, CancellationToken token) =>
        {
            if (!await capacity.Slots.WaitAsync(0, token)) throw new InvalidOperationException("Поиск MR занят. Повторите через несколько секунд.");
            try { return Results.Json(await lookup.Read(projectId, url, token), SearchJson.Default.KnownMrView); }
            catch (KnownMrFailure error)
            {
                return Results.Json(new JsonObject { ["code"] = error.Code, ["error"] = error.Message, ["upstreamStatus"] = error.UpstreamStatus },
                    SearchJson.Default.JsonObject, statusCode: StatusCodes.Status502BadGateway);
            }
            finally { capacity.Slots.Release(); }
        });
        endpoints.MapGet("/projects/{projectId:guid}/tags", async (Guid projectId, [FromServices] IPluginProjectContext projects,
            [FromServices] MrTagCache cache, CancellationToken token) => Results.Json(cache.Read(projectId, await projects.RepositoryAsync(projectId, token)), SearchJson.Default.JsonObject));
        endpoints.MapPost("/projects/{projectId:guid}/tags/refresh", async (Guid projectId, string? directory, string? branch,
            [FromServices] IServiceProvider services, [FromServices] MrTagCache cache, CancellationToken token) =>
        {
            if (!MrTagCache.ValidAddress(directory, branch))
                return Results.Json(new JsonObject { ["error"] = "Укажите точный каталог worktree и локальную ветку." },
                    SearchJson.Default.JsonObject, statusCode: 400);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var repository = await MrTagCache.RepositoryAsync(services, projectId, deadline.Token);
                var (row, status) = cache.Enqueue(projectId, repository, directory!, branch!, deadline.Token);
                return Results.Json(row, SearchJson.Default.JsonObject, statusCode: status);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested && !token.IsCancellationRequested)
            {
                return Results.Json(new JsonObject { ["error"] = "Не удалось вовремя получить сведения о проекте. Повторите вручную." },
                    SearchJson.Default.JsonObject, statusCode: 409);
            }
        });
        endpoints.MapGet("/projects/{projectId:guid}/merge-requests",
        async (Guid projectId, string directory, [FromServices] WorktreeMrSearch search, [FromServices] SearchCapacity capacity, CancellationToken token) =>
        {
            if (!await capacity.Slots.WaitAsync(0, token)) throw new InvalidOperationException("Поиск MR занят. Повторите через несколько секунд.");
            try { return Results.Json(await search.FindAsync(projectId, directory, token), SearchJson.Default.MrSearchView); }
            finally { capacity.Slots.Release(); }
        });
    }
}

internal sealed class SearchCapacity : IDisposable
{
    internal SemaphoreSlim Slots { get; } = new(2, 2);
    public void Dispose() => Slots.Dispose();
}
