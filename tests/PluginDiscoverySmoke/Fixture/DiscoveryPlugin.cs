using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

public sealed class DiscoveryPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) { }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/global", () => Results.Text("{\"global\":true}", "application/json"));
        endpoints.MapGet("/projects/{projectId:guid}/data", (Guid projectId, string? directory) => Data(projectId, directory, "original"));
        endpoints.MapGet("/projects/{projectId:guid}/data-new", (Guid projectId, string? directory) => Data(projectId, directory, "updated"));
        endpoints.MapPost("/projects/{projectId:guid}/data", () => Results.Text("{\"unexpectedMutation\":true}", "application/json"));
        endpoints.MapGet("/projects/{projectId:guid}/failure", () => Results.Text("{\"error\":\"owned failure\"}", "application/json", statusCode: 409));
        endpoints.MapGet("/projects/{projectId:guid}/redirect", () => Results.Redirect("http://example.invalid/never-follow"));
        endpoints.MapGet("/projects/{projectId:guid}/large", () => Results.Text("{\"text\":\"" + new string('x', 1048577) + "\"}", "application/json"));
        endpoints.MapGet("/projects/{projectId:guid}/slow", async (CancellationToken token) => { await Task.Delay(TimeSpan.FromSeconds(30), token); return Results.Text("{}", "application/json"); });
        endpoints.MapGet("/projects/{projectId:guid}/read", async (HttpContext http, [FromServices] IPluginPublicApi api, CancellationToken token) =>
        {
            try
            {
                var query = http.Request.Query;
                Guid? context = Guid.TryParse(query["contextProjectId"], out var project) ? project : null;
                var arguments = query.TryGetValue("arguments", out var raw) ? JsonNode.Parse(raw.ToString())!.AsObject() : new JsonObject();
                var result = await api.ReadAsync(query["pluginId"].ToString(), query["operationId"].ToString(), query["contractVersion"].ToString(), context, arguments, token);
                return Results.Text(result.ToJsonString(), "application/json");
            }
            catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or InvalidOperationException or KeyNotFoundException)
            { return Results.Text(new JsonObject { ["error"] = error.Message }.ToJsonString(), "application/json", statusCode: error is UnauthorizedAccessException ? 403 : error is ArgumentException ? 400 : error is KeyNotFoundException ? 404 : 409); }
        });
    }
    private static IResult Data(Guid projectId, string? directory, string tag) => Results.Text(new JsonObject
    { ["projectId"] = projectId.ToString(), ["directory"] = directory, ["tag"] = tag }.ToJsonString(), "application/json");
}
