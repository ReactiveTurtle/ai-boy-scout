using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;

namespace TodoGraph.Wishes;

public sealed class WishesPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) { services.AddSingleton<QueueReader>(); services.AddSingleton<SessionBudget>(); }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/projects/{projectId:guid}/queue", async (Guid projectId, int? limit, int? offset, string? status, [FromServices] IPluginProjectContext projects, [FromServices] QueueReader reader, CancellationToken token) =>
            await Read(async () => await reader.ReadAsync(await projects.RepositoryAsync(projectId, token), limit ?? 20, offset ?? 0, status, 0, token)));
        endpoints.MapGet("/projects/{projectId:guid}/queue/{id:int}/session", async (Guid projectId, int id, [FromServices] IPluginProjectContext projects, [FromServices] QueueReader reader, [FromServices] IExternalChatSessions sessions, [FromServices] SessionBudget budget, CancellationToken token) =>
            await Read(async () =>
            {
                if (id <= 0) throw new ArgumentException("Укажите положительный номер пожелания.");
                using var admitted = await budget.Limiter.AcquireAsync(1, token);
                if (!admitted.IsAcquired) throw new InvalidOperationException("Очередь чтения сессий заполнена. Повторите чтение этой строки.");
                var view = await reader.ReadAsync(await projects.RepositoryAsync(projectId, token), 1, 0, null, id, token);
                var row = view["tasks"]!.AsArray().SingleOrDefault()?.AsObject() ?? throw new KeyNotFoundException("Пожелание не найдено.");
                var session = row["session"]?.GetValue<string>(); var directory = row["worktree"]?.GetValue<string>();
                if (string.IsNullOrEmpty(session) || !session.StartsWith("ses_", StringComparison.Ordinal) || string.IsNullOrEmpty(directory))
                    return new JsonObject { ["state"] = "NotAssigned", ["observedAt"] = DateTimeOffset.UtcNow };
                // Existing native sessions are previewed through the host's public SessionManagement bridge.
                var preview = await sessions.PreviewAsync("wishes", projectId, directory, session, token);
                return new JsonObject { ["state"] = preview.State, ["sessionId"] = preview.SessionId, ["model"] = preview.Model, ["observedAt"] = DateTimeOffset.UtcNow };
            }));
    }
    private static async Task<IResult> Read(Func<Task<JsonObject>> action)
    {
        try { return Results.Text((await action()).ToJsonString(), "application/json"); }
        catch (KeyNotFoundException error) { return Results.Problem(error.Message, statusCode: 404); }
        catch (ArgumentException error) { return Results.Problem(error.Message, statusCode: 400); }
        catch (Exception error) when (error is IOException or InvalidOperationException or HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        { return Results.Problem(error is OperationCanceledException ? "Время чтения истекло. Повторите чтение этой области." : error.Message, statusCode: 503); }
    }
}

public sealed class SessionBudget : IDisposable
{
    public ConcurrencyLimiter Limiter { get; } = new(new() { PermitLimit = 4, QueueLimit = 16, QueueProcessingOrder = QueueProcessingOrder.OldestFirst });
    public void Dispose() => Limiter.Dispose();
}
