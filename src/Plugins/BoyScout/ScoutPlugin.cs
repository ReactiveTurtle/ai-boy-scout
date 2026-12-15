using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace TodoGraph.BoyScoutPlugin;

public sealed class ScoutPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<ScoutStore>(); services.AddSingleton<ScoutResources>(); services.AddScoped<ScoutService>(); services.AddScoped<ScoutRunner>();
        services.AddHostedService<ScoutWorker>();
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/projects/{projectId:guid}");
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                var project = Guid.Parse(context.HttpContext.Request.RouteValues["projectId"]!.ToString()!);
                await context.HttpContext.RequestServices.GetRequiredService<IPluginProjectContext>().RepositoryAsync(project, context.HttpContext.RequestAborted);
                return await next(context);
            }
            catch (Exception error) when (error is ArgumentException or JsonException or InvalidOperationException or IOException or KeyNotFoundException or UnauthorizedAccessException)
            {
                var message = error is JsonException ? "Некорректный JSON запроса." : error is IOException ? "Не удалось прочитать или сохранить Boy Scout. Данные не заменены пустым результатом. Повторите чтение исходного запроса." : error.Message;
                return Json(new JsonObject { ["error"] = message }, error is ArgumentException or JsonException ? 400 : error is KeyNotFoundException ? 404 : error is UnauthorizedAccessException ? 403 : error is IOException ? 503 : 409);
            }
        });
        group.MapGet("/reports", (Guid projectId, string? status, string? query, long? before, int? limit, [FromServices] ScoutService service) => Json(service.List(projectId, status, query, before, limit ?? 40)));
        group.MapGet("/context", async (Guid projectId, string directory, [FromServices] ScoutService service, CancellationToken token) => Json(new JsonObject { ["directory"] = await service.DirectoryFor(projectId, directory, token) }));
        group.MapGet("/reports/{id}", (Guid projectId, string id, [FromServices] ScoutService service) => Json(service.Detail(projectId, id)));
        group.MapPost("/reports", async (Guid projectId, HttpContext http, [FromServices] ScoutService service, CancellationToken token) => Json(await service.Add(projectId, await Input(http, ScoutJson.Default.AddObservation, token), token)));
        group.MapPost("/reports/{id}/status", async (Guid projectId, string id, HttpContext http, [FromServices] ScoutService service, CancellationToken token) => Json(service.Status(projectId, id, await Input(http, ScoutJson.Default.ChangeStatus, token))));
        group.MapPost("/reports/{id}/review", async (Guid projectId, string id, HttpContext http, [FromServices] ScoutService service, CancellationToken token) => Json(service.Retry(projectId, id, await Input(http, ScoutJson.Default.RetryReview, token))));
        group.MapGet("/processing", (Guid projectId, [FromServices] ScoutService service) => Json(service.Processing(projectId)));
        group.MapPost("/processing", async (Guid projectId, HttpContext http, [FromServices] ScoutService service, CancellationToken token) => Json(service.Configure(projectId, await Input(http, ScoutJson.Default.ChangeProcessing, token))));
        group.MapPost("/processing/decision", async (Guid projectId, HttpContext http, [FromServices] ScoutRunner runner, CancellationToken token) => Json(await runner.Reply(projectId, await Input(http, ScoutJson.Default.DecisionReply, token), token)));
        group.MapGet("/receipts/{requestId:guid}", (Guid projectId, Guid requestId, [FromServices] ScoutStore store) => store.Receipt(projectId, requestId) is { } receipt ? Json(receipt) : Json(new JsonObject { ["error"] = "Квитанция пока не найдена. Не создавайте другой requestId." }, 404));
        group.MapPost("/import", async (Guid projectId, HttpContext http, [FromServices] ScoutService service, CancellationToken token) => Json(await service.Import(projectId, await Input(http, ScoutJson.Default.ImportRequest, token, 16 * 1024 * 1024), token)));
        group.MapGet("/archive", (Guid projectId, [FromServices] ScoutStore store) => Json(store.Read(projectId, state => new JsonObject { ["imports"] = new JsonArray(state.Imports.Select(row => (JsonNode)new JsonObject { ["sourceId"] = row.SourceId, ["sourcePath"] = row.SourcePath, ["tables"] = row.Tables.DeepClone() }).ToArray()) })));
    }
    internal static IResult Json(JsonObject value, int status = 200) => Results.Text(value.ToJsonString(), "application/json", statusCode: status);
    private static async Task<T> Input<T>(HttpContext http, JsonTypeInfo<T> type, CancellationToken token, int maximum = 65536)
    {
        if (!http.Request.HasJsonContentType()) throw new ArgumentException("Ожидается application/json.");
        if (http.Request.ContentLength > maximum) throw new ArgumentException("Запрос слишком большой; частичная запись запрещена.");
        using var buffer = new MemoryStream(); var bytes = new byte[8192]; int read;
        while ((read = await http.Request.Body.ReadAsync(bytes, token)) > 0) { if (buffer.Length + read > maximum) throw new ArgumentException("Запрос слишком большой."); buffer.Write(bytes, 0, read); }
        return JsonSerializer.Deserialize(buffer.ToArray(), type) ?? throw new ArgumentException("Нужно тело запроса.");
    }
}
