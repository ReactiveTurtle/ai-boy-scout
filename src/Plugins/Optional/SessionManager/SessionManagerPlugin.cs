using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace TodoGraph.SessionManagerPlugin;

public sealed class SessionManagerPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) => services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
        options.SerializerOptions.TypeInfoResolverChain.Insert(0, SessionJson.Default));
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/creation-projects", ([FromServices] IUserChatSessions sessions, CancellationToken token) => sessions.ProjectsAsync("session-manager", token));
        endpoints.MapGet("/projects/{projectId:guid}/creation-directories", (Guid projectId, [FromServices] IUserChatSessions sessions, CancellationToken token) => sessions.DirectoriesAsync("session-manager", projectId, token));
        endpoints.MapGet("/projects/{projectId:guid}/creation-models", async Task<IResult> (Guid projectId, string directory, [FromServices] IUserChatSessions sessions, CancellationToken token) =>
            await Invoke(async () => await sessions.ModelsAsync("session-manager", projectId, directory, token)));
        endpoints.MapPost("/projects/{projectId:guid}/creations", async Task<IResult> (Guid projectId, [FromBody] CreateUserChatRequest request, [FromServices] IUserChatSessions sessions, CancellationToken token) =>
            request.ProjectId != projectId ? Results.BadRequest(Error("Проект запроса не совпадает с адресом.")) : await Invoke(async () => await sessions.CreateAsync("session-manager", request, token)));
        endpoints.MapGet("/projects/{projectId:guid}/creations/{requestId:guid}", async Task<IResult> (Guid projectId, Guid requestId, [FromServices] IUserChatSessions sessions, CancellationToken token) =>
            await sessions.ReadAsync("session-manager", projectId, requestId, token) is { } row ? Results.Ok(row) : Results.NotFound());
        endpoints.MapPost("/projects/{projectId:guid}/creations/{requestId:guid}/check", async Task<IResult> (Guid projectId, Guid requestId, [FromServices] IUserChatSessions sessions, CancellationToken token) =>
            await Invoke(async () => await sessions.CheckAsync("session-manager", projectId, requestId, token)));
        endpoints.MapPost("/projects/{projectId:guid}/creations/{requestId:guid}/decision", async Task<IResult> (Guid projectId, Guid requestId, [FromBody] UserChatDecision request, [FromServices] IUserChatSessions sessions, CancellationToken token) =>
            await Invoke(async () => await sessions.DecideAsync("session-manager", projectId, requestId, request.DecisionId, request.Option, token)));
        endpoints.MapGet("/chats", async Task<IResult> (int? limit, int? offset, [FromServices] IChatSessionCatalog catalog, CancellationToken token) =>
        {
            try { return Results.Ok(await catalog.ListAsync(limit ?? 20, offset ?? 0, token)); }
            catch (ArgumentException error) { return Results.BadRequest(Error(error.Message)); }
        });
        endpoints.MapGet("/chats/{chatId:guid}/messages", async Task<IResult> (Guid chatId, int? limit, string? cursor,
            [FromServices] IChatSessions sessions, CancellationToken token) =>
        {
            try { return await sessions.ReadMessagesAsync(chatId, limit ?? 30, cursor, token) is { } page ? Results.Ok(page) : Results.NotFound(); }
            catch (ArgumentException error) { return Results.BadRequest(Error(error.Message)); }
            catch (HttpRequestException) { return Results.Problem("OpenCode недоступен. Проверьте подключение и повторите чтение.", statusCode: 503); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            { return Results.Problem("Истекло время чтения OpenCode. Повторите чтение.", statusCode: 503); }
        });
    }
    private static async Task<IResult> Invoke<T>(Func<Task<T>> action)
    {
        try { return Results.Ok(await action()); }
        catch (ArgumentException error) { return Results.BadRequest(Error(error.Message)); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (InvalidOperationException error) { return Results.Conflict(Error(error.Message)); }
        catch (HttpRequestException) { return Results.Problem("OpenCode или AInbox недоступны. Ввод и исходный RequestId сохранены; повторите проверку исходного запроса.", statusCode: 503); }
    }
    private static JsonObject Error(string message) => new() { ["error"] = message };
}

public sealed record UserChatDecision(long DecisionId, string Option);
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(UserChatDecision))]
internal partial class SessionJson : JsonSerializerContext;
