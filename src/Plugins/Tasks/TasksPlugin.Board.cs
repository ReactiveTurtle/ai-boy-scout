using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace TodoGraph.TasksPlugin;

public sealed partial class TasksPlugin
{
    private static void MapBoard(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/board");
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                await context.HttpContext.RequestServices.GetRequiredService<BoardLifecycle>().Guard(context.HttpContext.RequestAborted);
                var path = context.HttpContext.Request.Path.Value ?? "";
                if (!context.HttpContext.RequestServices.GetRequiredService<TaskStore>().HasBoard && !path.EndsWith("/board/status", StringComparison.Ordinal) && !path.EndsWith("/board/initialize", StringComparison.Ordinal))
                    throw new JiraReadFailure("BoardPreparing", "Общая доска подготавливается. Дождитесь окончания переноса.", 503);
                return await next(context);
            }
            catch (JiraReadFailure error) { return Results.Json(new JiraReadError(error.Code, error.Message), TaskJson.Default.JiraReadError, statusCode: error.Status); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or KeyNotFoundException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return Results.Json(new ErrorView(error is IOException ? "Не удалось прочитать или сохранить доску. Прежние данные сохранены." : error.Message), TaskJson.Default.ErrorView,
                    statusCode: error is ArgumentException or System.Text.Json.JsonException ? 400 : error is UnauthorizedAccessException ? 403 : error is KeyNotFoundException ? 404 : error is IOException ? 503 : 409);
            }
        });
        group.MapGet("/status", async ([FromServices] BoardLifecycle board, CancellationToken token) => Results.Json(await board.Status(token), TaskJson.Default.BoardStatus));
        group.MapPost("/initialize", async (HttpContext http, [FromServices] BoardLifecycle board, CancellationToken token) => Results.Json(await board.Initialize(await Input(http, TaskJson.Default.InitializeBoard, token), token), TaskJson.Default.BoardStatus));
        group.MapGet("/receipts/{requestId:guid}", (Guid requestId, [FromServices] TaskStore store) =>
            store.Read(null, state => state.Receipts.SingleOrDefault(row => row.RequestId == requestId)) is { } receipt
                ? Results.Json(TaskStore.View(receipt), TaskJson.Default.TaskReceipt) : Results.Json(new ErrorView("Результат действия пока не подтверждён."), TaskJson.Default.ErrorView, statusCode: 404));
        group.MapGet("/jira", ([FromServices] JiraSettings jira) => Results.Json(jira.Read(null), TaskJson.Default.JiraView));
        group.MapPost("/jira", async (HttpContext http, [FromServices] JiraSettings jira, CancellationToken token) => Results.Json(jira.Save(null, await Input(http, TaskJson.Default.SaveJira, token)), TaskJson.Default.TaskReceipt));
        group.MapPost("/jira/check", async ([FromServices] JiraSettings jira, CancellationToken token) => Results.Json(await jira.Check(null, token), TaskJson.Default.JiraCheck));
        group.MapPost("/jira/setup", async (HttpContext http, [FromServices] JiraSettings jira, [FromServices] JiraSource source, CancellationToken token) => Results.Json(await jira.SaveSetup(null, await Input(http, TaskJson.Default.SaveJiraSetup, token), source, token), TaskJson.Default.TaskReceipt));
        group.MapGet("/jira/monitor", ([FromServices] JiraMonitoring monitor) => Results.Json(monitor.Read(null), TaskJson.Default.MonitorView));
        group.MapGet("/jira/monitor/page", (HttpContext http, [FromServices] JiraBoardPage board, string assignment = "mine", string query = "", string statusId = "", int page = 0, int size = 25) => Results.Json(board.Read(null, assignment, query, statusId, page, size, StatusFilter(http)), TaskJson.Default.MonitorPageView));
        group.MapPost("/jira/monitor", async (HttpContext http, [FromServices] JiraMonitoring monitor, CancellationToken token) => Results.Json(monitor.Command(null, await Input(http, TaskJson.Default.MonitorCommand, token)), TaskJson.Default.TaskReceipt));
        group.MapPost("/jira/monitor/reply", async (HttpContext http, [FromServices] JiraMonitoring monitor, CancellationToken token) => Results.Json(await monitor.Reply(null, await Input(http, TaskJson.Default.MonitorReply, token), token), TaskJson.Default.TaskReceipt));
        group.MapGet("/jira/statuses", ([FromServices] JiraStatuses statuses) => Results.Json(statuses.Read(null), TaskJson.Default.JiraStatusSettingsView));
        group.MapPost("/jira/statuses", async (HttpContext http, [FromServices] JiraStatuses statuses, CancellationToken token) => Results.Json(statuses.Save(null, await Input(http, TaskJson.Default.SaveJiraStatuses, token)), TaskJson.Default.TaskReceipt));
        group.MapGet("/jira/source/filter", async (string sourceUrl, [FromServices] JiraSource source, CancellationToken token) => Results.Json(await source.Filter(null, sourceUrl, token), TaskJson.Default.JiraFilterPreview));
        group.MapGet("/jira/source/sprints", async (string sourceUrl, int startAt, [FromServices] JiraSource source, CancellationToken token) => Results.Json(await source.Sprints(null, sourceUrl, startAt, token), TaskJson.Default.JiraSprintsPreview));
    }
    private static string[]? StatusFilter(HttpContext http) => http.Request.Query.TryGetValue("statusIds", out var values) ? values.Select(value => value ?? "").ToArray() : null;
}
