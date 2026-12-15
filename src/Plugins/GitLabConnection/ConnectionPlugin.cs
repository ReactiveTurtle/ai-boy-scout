using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using Microsoft.AspNetCore.Mvc;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed class ConnectionPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<GitLabConnection>();
        services.AddSingleton(_ => new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false }) { Timeout = TimeSpan.FromSeconds(30) });
        services.AddSingleton<ConnectionVerifier>();
        services.AddSingleton<GitLabTransport>();
        services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options => options.SerializerOptions.TypeInfoResolverChain.Insert(0, ConnectionJson.Default));
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/connection", ([FromServices] GitLabConnection connection) => Result(connection.View(null)));
        endpoints.MapGet("/projects/{projectId:guid}/connection", async (Guid projectId, [FromServices] IPluginProjectContext projects, [FromServices] GitLabConnection connection, CancellationToken token) =>
        { await projects.RepositoryAsync(projectId, token); return Result(connection.View(projectId)); });
        endpoints.MapPut("/projects/{projectId:guid}/connection", async (Guid projectId, [FromBody] SaveConnectionRequest request,
            [FromServices] IPluginProjectContext projects, [FromServices] GitLabConnection connection, [FromServices] ConnectionVerifier reader, CancellationToken token) =>
        { await projects.RepositoryAsync(projectId, token); return Result(await connection.SaveAsync(projectId, request, reader.VerifyConnectionAsync, token)); });
        endpoints.MapPost("/projects/{projectId:guid}/connection/disconnect", async (Guid projectId, [FromBody] DisconnectConnectionRequest request,
            [FromServices] IPluginProjectContext projects, [FromServices] GitLabConnection connection, CancellationToken token) =>
        { await projects.RepositoryAsync(projectId, token); return Result(await connection.DisconnectAsync(projectId, request.ExpectedRevision, token)); });
        endpoints.MapGet("/projects/{projectId:guid}/read", (Guid projectId, string revision, string resource, HttpContext context, [FromServices] GitLabTransport transport, CancellationToken token) => transport.Read(projectId, revision, resource, context, token));
        endpoints.MapPost("/projects/{projectId:guid}/send", (Guid projectId, [FromBody] SendRequest request, HttpContext context, [FromServices] GitLabTransport transport, CancellationToken token) => transport.Send(projectId, request, context, token));
    }
    private static IResult Result(ConnectionView view) => Results.Json(view, ConnectionJson.Default.ConnectionView);
}
