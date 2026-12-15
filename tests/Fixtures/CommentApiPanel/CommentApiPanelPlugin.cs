using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace CommentApiPanelFixture;

// Test-only real consumer. It is never automatically installed into the user's application.
// Diff is an OPTIONAL data source: no manifest dependency, duplicate store or DB access.
public sealed class CommentApiPanelPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) { }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/projects/{projectId:guid}/comments", async (Guid projectId, string directory,
            [FromServices] IPluginPublicApi api, CancellationToken token) =>
        {
            try
            {
                var description = await api.DescribeAsync("git-changes", projectId, token);
                if (description["available"]?.GetValue<bool>() != true)
                    return Unavailable(description["reason"]?.GetValue<string>() ?? "Источник Diff недоступен.");
                var reply = await api.ReadAsync("git-changes", "comments.list", "1.0", projectId,
                    new JsonObject { ["directory"] = directory }, token);
                if (reply["statusCode"]?.GetValue<int>() != 200)
                    return Unavailable("Источник Diff не подтвердил чтение (HTTP " + reply["statusCode"] + ").");
                return Results.Json(new JsonObject { ["sourceAvailable"] = true, ["source"] = "git-changes",
                    ["operationId"] = "comments.list", ["contractVersion"] = "1.0", ["comments"] = reply["body"]?.DeepClone() });
            }
            catch (Exception error) when (error is UnauthorizedAccessException or KeyNotFoundException or InvalidOperationException or HttpRequestException)
            { return Unavailable(error.Message); }
        });
    }
    private static IResult Unavailable(string reason) => Results.Json(new JsonObject
    { ["sourceAvailable"] = false, ["source"] = "git-changes", ["reason"] = reason });
}
