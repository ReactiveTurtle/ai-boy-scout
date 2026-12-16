using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModuleContracts.Plugins;

namespace TodoGraph.TasksPlugin;

public sealed partial class TasksPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<TaskStore>(); services.AddScoped<TaskService>(); services.AddScoped<JiraRegistry>(); services.AddScoped<BoardLifecycle>();
        services.AddDataProtection().SetApplicationName("TodoGraph.Tasks");
        services.AddSingleton<IConfigureOptions<KeyManagementOptions>, TasksKeyOptions>();
        // The private generation owns/disposes the client and its handler. Factory expiry timers
        // outlive DI disposal and can retain the generation while the host measures collection.
        services.AddSingleton(_ => new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        }) { Timeout = TimeSpan.FromSeconds(10) });
        services.AddScoped<JiraSettings>();
        services.AddScoped<JiraStatuses>();
        services.AddSingleton<WorktreeAdmission>(); services.AddScoped<JiraWorktrees>();
        services.AddSingleton<JiraReadGate>(); services.AddScoped<JiraSource>();
        services.AddSingleton<MonitorWork>(); services.AddScoped<JiraMonitoring>(); services.AddHostedService<JiraMonitorWorker>();
        services.AddSingleton<SearchAdmission>(); services.AddScoped<WorktreeSearchService>(); services.AddHostedService<WorktreeSearchWorker>();
        services.AddScoped<JiraBoardPage>();
        services.AddScoped<JiraWorktreeTags>();
        services.AddSingleton<JiraMrAdmission>(); services.AddScoped<JiraMrWorktrees>();
        services.AddSingleton<JiraMrRecoveryAdmission>(); services.AddScoped<JiraMrRecoveryService>(); services.AddHostedService<JiraMrRecoveryWorker>();
    }
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        MapBoard(endpoints);
        var group = endpoints.MapGroup("/projects/{projectId:guid}");
        group.AddEndpointFilter(async (context, next) =>
        {
            try
            {
                context.HttpContext.Response.Headers.CacheControl = "no-store";
                var project = Guid.Parse(context.HttpContext.Request.RouteValues["projectId"]!.ToString()!);
                await context.HttpContext.RequestServices.GetRequiredService<IPluginProjectContext>().RepositoryAsync(project, context.HttpContext.RequestAborted);
                var store = context.HttpContext.RequestServices.GetRequiredService<TaskStore>();
                var path = context.HttpContext.Request.Path.Value ?? "";
                if (!store.HasBoard && (path.Contains("/jira/issues/", StringComparison.Ordinal) || path.EndsWith("/worktree-creation/track", StringComparison.Ordinal)))
                    throw new JiraReadFailure("BoardPreparing", "Сначала завершите перенос в общую доску Jira. Worktree-действие не запускалось.", 503);
                if (path.Contains("/jira", StringComparison.Ordinal) && !path.Contains("/jira/issues/", StringComparison.Ordinal) &&
                    (context.HttpContext.Request.Method != "GET" || path.Contains("/jira/source/", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Jira перенесена в общую доску. Обновите страницу «Доска Jira»; прежние данные и адреса операций сохранены.");
                return await next(context);
            }
            catch (JiraReadFailure error) { return Results.Json(new JiraReadError(error.Code, error.Message), TaskJson.Default.JiraReadError, statusCode: error.Status); }
            catch (Exception error) when (error is ArgumentException or JsonException or InvalidOperationException or IOException or KeyNotFoundException or UnauthorizedAccessException)
            {
                var message = error is JsonException ? "Некорректный формат запроса." : error is IOException ? "Не удалось прочитать или сохранить данные задач. Они не заменены пустым результатом; повторите чтение исходного запроса." : error.Message;
                return Results.Json(new ErrorView(message), TaskJson.Default.ErrorView, statusCode: error is ArgumentException or JsonException ? 400 : error is UnauthorizedAccessException ? 403 : error is KeyNotFoundException ? 404 : error is IOException ? 503 : 409);
            }
        });
        group.MapGet("/tasks", (Guid projectId, [FromServices] TaskService tasks) => Results.Json(tasks.List(projectId), TaskJson.Default.TaskList));
        group.MapPost("/tasks", async (Guid projectId, HttpContext http, [FromServices] TaskService tasks, CancellationToken token) =>
            Results.Json(await tasks.Create(projectId, await Input(http, TaskJson.Default.CreateTask, token), token), TaskJson.Default.TaskReceipt));
        group.MapPost("/tasks/{taskId:guid}/worktree", async (Guid projectId, Guid taskId, HttpContext http, [FromServices] TaskService tasks, CancellationToken token) =>
            Results.Json(await tasks.Link(projectId, taskId, await Input(http, TaskJson.Default.LinkTask, token), token), TaskJson.Default.TaskReceipt));
        group.MapGet("/receipts/{requestId:guid}", (Guid projectId, Guid requestId, [FromServices] TaskService tasks) =>
            tasks.Receipt(projectId, requestId) is { } receipt ? Results.Json(receipt, TaskJson.Default.TaskReceipt) : Results.Json(new ErrorView("Квитанция пока не найдена. Не создавайте другой RequestId для того же действия."), TaskJson.Default.ErrorView, statusCode: 404));
        group.MapGet("/worktrees", async (Guid projectId, [FromServices] TaskService tasks, CancellationToken token) => Results.Json(await tasks.Catalog(projectId, token), TaskJson.Default.WorktreeCatalog));
        group.MapGet("/jira", (Guid projectId, [FromServices] JiraSettings jira) => Results.Json(jira.Read(projectId), TaskJson.Default.JiraView));
        group.MapGet("/jira/monitor", (Guid projectId, [FromServices] JiraMonitoring monitor) => Results.Json(monitor.Read(projectId), TaskJson.Default.MonitorView));
        group.MapGet("/jira/worktree-tags", async (Guid projectId, [FromServices] JiraWorktreeTags tags, CancellationToken token) =>
            Results.Json(await tags.Read(projectId, token), TaskJson.Default.JiraWorktreeTagsView));
        group.MapGet("/jira/monitor/page", (Guid projectId, HttpContext http, [FromServices] JiraBoardPage board, string assignment = "mine", string query = "", string statusId = "", int page = 0, int size = 25) => Results.Json(board.Read(projectId, assignment, query, statusId, page, size, StatusFilter(http)), TaskJson.Default.MonitorPageView));
        group.MapPost("/jira/issues/{issueId}/worktree", async (Guid projectId, string issueId, HttpContext http, [FromServices] JiraWorktrees trees, CancellationToken token) => Results.Json(await trees.Link(projectId, issueId, await Input(http, TaskJson.Default.LinkTask, token), token), TaskJson.Default.TaskReceipt));
        group.MapGet("/jira/issues/{issueId}/mr-links", async (Guid projectId, string issueId, [FromServices] JiraMrWorktrees mr, CancellationToken token) => Results.Json(await mr.Links(projectId, issueId, token), JiraMrJson.Default.JiraMrLinks));
        group.MapGet("/jira/issues/{issueId}/mr-recovery", (Guid projectId, string issueId, [FromServices] JiraMrRecoveryService recovery) => Results.Json(recovery.Read(projectId, issueId), JiraMrJson.Default.JiraMrRecoveryView));
        group.MapPost("/jira/issues/{issueId}/mr-recovery", async (Guid projectId, string issueId, HttpContext http, [FromServices] JiraMrRecoveryService recovery, CancellationToken token) => Results.Json(await recovery.Start(projectId, issueId, await Input(http, JiraMrJson.Default.StartJiraMrRecovery, token), token), JiraMrJson.Default.JiraMrRecoveryView));
        group.MapPost("/jira/issues/{issueId}/mr-recovery/{original:guid}/command", async (Guid projectId, string issueId, Guid original, HttpContext http, [FromServices] JiraMrRecoveryService recovery, CancellationToken token) => Results.Json(await recovery.Command(projectId, issueId, original, await Input(http, TaskJson.Default.SearchCommand, token), token), JiraMrJson.Default.JiraMrRecoveryView));
        group.MapPost("/jira/issues/{issueId}/mr-recovery/{original:guid}/reply", async (Guid projectId, string issueId, Guid original, HttpContext http, [FromServices] JiraMrRecoveryService recovery, CancellationToken token) => Results.Json(await recovery.Reply(projectId, issueId, original, await Input(http, TaskJson.Default.SearchReply, token), token), JiraMrJson.Default.JiraMrRecoveryView));
        group.MapGet("/jira/issues/{issueId}/mr-worktrees", async (Guid projectId, string issueId, string url, [FromServices] JiraMrWorktrees mr, CancellationToken token) => Results.Json(await mr.Candidates(projectId, issueId, url, token), JiraMrJson.Default.JiraMrCandidates));
        group.MapGet("/jira/issues/{issueId}/mr-worktrees/verify", async (Guid projectId, string issueId, string url, string directory, [FromServices] JiraMrWorktrees mr, CancellationToken token) => Results.Json(await mr.Verify(projectId, issueId, url, directory, token), JiraMrJson.Default.JiraMrVerification));
        group.MapGet("/jira/issues/{issueId}/search", (Guid projectId, string issueId, [FromServices] WorktreeSearchService search) => Results.Json(search.Read(projectId, issueId), TaskJson.Default.WorktreeSearchView));
        group.MapGet("/jira/issues/{issueId}/search/{requestId:guid}", (Guid projectId, string issueId, Guid requestId, [FromServices] WorktreeSearchService search) => Results.Json(search.Read(projectId, issueId, requestId), TaskJson.Default.WorktreeSearchView));
        group.MapPost("/jira/issues/{issueId}/search", async (Guid projectId, string issueId, HttpContext http, [FromServices] WorktreeSearchService search, CancellationToken token) => Results.Json(await search.Start(projectId, issueId, await Input(http, TaskJson.Default.StartWorktreeSearch, token), token), TaskJson.Default.WorktreeSearchView));
        group.MapPost("/jira/issues/{issueId}/search/{original:guid}/command", async (Guid projectId, string issueId, Guid original, HttpContext http, [FromServices] WorktreeSearchService search, CancellationToken token) => Results.Json(await search.Command(projectId, issueId, original, await Input(http, TaskJson.Default.SearchCommand, token), token), TaskJson.Default.WorktreeSearchView));
        group.MapPost("/jira/issues/{issueId}/search/{original:guid}/reply", async (Guid projectId, string issueId, Guid original, HttpContext http, [FromServices] WorktreeSearchService search, CancellationToken token) => Results.Json(await search.Reply(projectId, issueId, original, await Input(http, TaskJson.Default.SearchReply, token), token), TaskJson.Default.WorktreeSearchView));
        group.MapGet("/jira/issues/{issueId}/creation", (Guid projectId, string issueId, [FromServices] JiraWorktrees trees) => Results.Json(trees.Read(projectId, issueId), TaskJson.Default.JiraCreationView));
        group.MapPost("/jira/issues/{issueId}/creation/open", async (Guid projectId, string issueId, HttpContext http, [FromServices] JiraWorktrees trees, CancellationToken token) => Results.Json(await trees.Open(projectId, issueId, await Input(http, TaskJson.Default.OpenJiraCreation, token), token), TaskJson.Default.JiraCreationUiView));
        group.MapPost("/worktree-creation/track", async (Guid projectId, HttpContext http, [FromServices] JiraWorktrees trees, CancellationToken token) =>
            Results.Json(await trees.Track(projectId, http.Features.Get<PluginPublicCommandContext>() ?? throw new InvalidOperationException("Требуется caller-bound вызов владельца worktree."), await Input(http, TaskJson.Default.TrackWorktreeCreation, token), token), TaskJson.Default.TaskReceipt));
        group.MapPost("/jira/issues/{issueId}/creation/cancel", async (Guid projectId, string issueId, HttpContext http, [FromServices] JiraWorktrees trees, CancellationToken token) => Results.Json(await trees.Cancel(projectId, issueId, await Input(http, TaskJson.Default.CancelJiraCreation, token), token), TaskJson.Default.JiraCreationView));
        group.MapPost("/jira/issues/{issueId}/creation/reply", async (Guid projectId, string issueId, HttpContext http, [FromServices] JiraWorktrees trees, CancellationToken token) => Results.Json(await trees.Reply(projectId, issueId, await Input(http, TaskJson.Default.JiraCreationReply, token), token), TaskJson.Default.JiraCreationView));
        group.MapPost("/jira/issues/{issueId}/creation/resume", async (Guid projectId, string issueId, HttpContext http, [FromServices] JiraWorktrees trees, CancellationToken token) => Results.Json(await trees.Resume(projectId, issueId, await Input(http, TaskJson.Default.CancelJiraCreation, token), token), TaskJson.Default.JiraCreationView));
        group.MapPost("/jira/issues/{issueId}/creation/retry", async (Guid projectId, string issueId, HttpContext http, [FromServices] JiraWorktrees trees, CancellationToken token) => Results.Json(await trees.Retry(projectId, issueId, await Input(http, TaskJson.Default.CancelJiraCreation, token), token), TaskJson.Default.JiraCreationView));
        group.MapPost("/jira/issues/{issueId}/creation", async (Guid projectId, string issueId, HttpContext http, [FromServices] JiraWorktrees trees, CancellationToken token) => Results.Json(await trees.Create(projectId, issueId, await Input(http, TaskJson.Default.CreateJiraWorktree, token), token), TaskJson.Default.JiraCreationView));
        group.MapGet("/jira/statuses", (Guid projectId, [FromServices] JiraStatuses statuses) => Results.Json(statuses.Read(projectId), TaskJson.Default.JiraStatusSettingsView));
        group.MapPost("/jira/statuses", async (Guid projectId, HttpContext http, [FromServices] JiraStatuses statuses, CancellationToken token) => Results.Json(statuses.Save(projectId, await Input(http, TaskJson.Default.SaveJiraStatuses, token)), TaskJson.Default.TaskReceipt));
        group.MapPost("/jira/monitor", async (Guid projectId, HttpContext http, [FromServices] JiraMonitoring monitor, CancellationToken token) => Results.Json(monitor.Command(projectId, await Input(http, TaskJson.Default.MonitorCommand, token)), TaskJson.Default.TaskReceipt));
        group.MapPost("/jira/monitor/reply", async (Guid projectId, HttpContext http, [FromServices] JiraMonitoring monitor, CancellationToken token) => Results.Json(await monitor.Reply(projectId, await Input(http, TaskJson.Default.MonitorReply, token), token), TaskJson.Default.TaskReceipt));
        group.MapPost("/jira", async (Guid projectId, HttpContext http, [FromServices] JiraSettings jira, CancellationToken token) => Results.Json(jira.Save(projectId, await Input(http, TaskJson.Default.SaveJira, token)), TaskJson.Default.TaskReceipt));
        group.MapPost("/jira/check", async (Guid projectId, [FromServices] JiraSettings jira, CancellationToken token) => Results.Json(await jira.Check(projectId, token), TaskJson.Default.JiraCheck));
        group.MapPost("/jira/setup", async (Guid projectId, HttpContext http, [FromServices] JiraSettings jira, [FromServices] JiraSource source, CancellationToken token) => Results.Json(await jira.SaveSetup(projectId, await Input(http, TaskJson.Default.SaveJiraSetup, token), source, token), TaskJson.Default.TaskReceipt));
        group.MapGet("/jira/source/filter", async (Guid projectId, string sourceUrl, [FromServices] JiraSource source, CancellationToken token) => Results.Json(await source.Filter(projectId, sourceUrl, token), TaskJson.Default.JiraFilterPreview));
        group.MapGet("/jira/source/sprints", async (Guid projectId, string sourceUrl, int startAt, [FromServices] JiraSource source, CancellationToken token) => Results.Json(await source.Sprints(projectId, sourceUrl, startAt, token), TaskJson.Default.JiraSprintsPreview));
    }
    private static async Task<T> Input<T>(HttpContext http, JsonTypeInfo<T> type, CancellationToken token)
    {
        if (http.Request.ContentLength is > 65536) throw new ArgumentException("Запрос превышает 64 КиБ; он не обрезан.");
        using var buffer = new MemoryStream(); var chunk = new byte[4096]; int count;
        while ((count = await http.Request.Body.ReadAsync(chunk, token)) > 0) { if (buffer.Length + count > 65536) throw new ArgumentException("Запрос превышает 64 КиБ."); await buffer.WriteAsync(chunk.AsMemory(0, count), token); }
        return JsonSerializer.Deserialize(buffer.ToArray(), type) ?? throw new ArgumentException("Нужен JSON-запрос.");
    }
}
