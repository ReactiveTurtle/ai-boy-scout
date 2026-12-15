using System.Net;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api.Workshop;
using TodoGraph.Api.OpenCode;
using System.Text.Json;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.Endpoints;

public static class WorkshopEndpoints
{
    public static IEndpointRouteBuilder MapWorkshopEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var workshop = endpoints.MapGroup("/api/workshop");
        workshop.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Connection.RemoteIpAddress is { } remote && !IPAddress.IsLoopback(remote) ||
                http.Request.Headers.TryGetValue("Origin", out var value) && (!Uri.TryCreate(value.ToString(), UriKind.Absolute, out var origin) ||
                origin.GetLeftPart(UriPartial.Authority) != $"{http.Request.Scheme}://{http.Request.Host}") || http.Request.Headers["Sec-Fetch-Site"] == "cross-site")
                return Results.StatusCode(403);
            http.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (WorkshopNotAdmittedException error) { return Results.Conflict(new { error = error.Message, code = "WorkshopRequestNotAdmitted" }); }
            catch (KeyNotFoundException) { return Results.NotFound(new { error = "Чат или репозиторий недоступен." }); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (NotSupportedException error) { return Results.Json(new { error = error.Message + " Обновите/подключите AInbox-адаптер; ответ не отправлен." }, statusCode: 503); }
            catch (HttpRequestException error) { return Results.Json(new { error = error.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound ? "Запрос AInbox уже обработан или изменён. Обновите его состояние; новое разрешение не выдавалось." : "AInbox или OpenCode недоступен. Статус/доставка не подтверждены; повторите проверку исходного запроса." }, statusCode: error.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound ? 409 : 503); }
            catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested) { return Results.Json(new { error = "Ответ источника не получен вовремя. Исход действия не подтверждён; проверьте запрос AInbox." }, statusCode: 503); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return Results.Json(new { error = "История мастерской сейчас недоступна. " + error.Message }, statusCode: 503); }
        });
        workshop.MapGet("/chats", async (WorkshopService service, CancellationToken token) => await service.CatalogAsync(token));
        workshop.MapGet("/attention", async (WorkshopAttention attention, CancellationToken token) => await attention.ReadAsync(token));
        workshop.MapPost("/chats", async (CreateWorkshopChat input, WorkshopOwners owners, WorkshopStore store, CancellationToken token) =>
        {
            if (input.RequestId == Guid.Empty) throw new ArgumentException("Нужен RequestId.");
            var projectId = await owners.ResolveTodoGraphAsync(token);
            var record = await store.CreateAsync(projectId, new(input.RequestId, "AutoSelect", "Auto", "", "", "Новый чат", ""), token);
            return WorkshopService.Chat(record.Workshop, [], null);
        });
        workshop.MapPost("/todograph/chats", async (CreateWorkshopChat input, WorkshopOwners owners, WorkshopStore store, CancellationToken token) =>
        {
            if (input.RequestId == Guid.Empty) throw new ArgumentException("Нужен RequestId.");
            var projectId = await owners.ResolveTodoGraphAsync(token);
            var record = await store.CreateAsync(projectId, new(input.RequestId, "TodoGraph", "Auto", "", "", "Новый чат", ""), token);
            return WorkshopService.Chat(record.Workshop, record.Turns.Select(turn => turn.Input).ToArray(), null);
        });
        var group = workshop.MapGroup("/projects/{projectId:guid}/chats");
        group.MapGet("", async (Guid projectId, WorkshopStore store, WorkshopService service, CancellationToken token) =>
            new { directory = await store.RepositoryForDisplayAsync(projectId, token), items = await service.ListAsync(projectId, token) });
        group.MapPost("", async (Guid projectId, CreateWorkshopChat input, WorkshopStore store, CancellationToken token) =>
        {
            var record = await store.CreateAsync(projectId, new(input.RequestId, "Auto", "Auto", "", "", "Новый чат", ""), token);
            return WorkshopService.Chat(record.Workshop, record.Turns.Select(turn => turn.Input).ToArray(), null);
        });
        // Exact recovery of an old tab's pending metadata-only create, not a second plugin execution path.
        group.MapPost("/legacy", async (Guid projectId, CreateWorkshop input, WorkshopStore store, CancellationToken token) =>
        {
            var record = await store.CreateAsync(projectId, input, token);
            return WorkshopService.Chat(record.Workshop, record.Turns.Select(turn => turn.Input).ToArray(), null);
        });
        group.MapGet("/{id:guid}", async (Guid projectId, Guid id, WorkshopService service, CancellationToken token) => WorkshopService.ChatView(await service.ReadAsync(projectId, id, token)));
        group.MapPost("/{id:guid}/messages", async Task<IResult> (Guid projectId, Guid id, HttpRequest http, WorkshopService service, CancellationToken token) =>
        {
            WorkshopMessage? input = null;
            try
            {
                IReadOnlyList<InboxImage> images = [];
                if (http.HasFormContentType) (input, images) = await InboxReplyImages.ReadAsync<WorkshopMessage>(http, token);
                else input = await http.ReadFromJsonAsync<WorkshopMessage>(token) ?? throw new ArgumentException("Нет сообщения.");
                return Results.Ok(WorkshopService.ChatView(await service.SendAsync(projectId, id, input, images, token)));
            }
            catch (Exception error) when (error is ArgumentException or JsonException or WorkshopNotAdmittedException)
            { return Results.Json(new { error = error.Message, code = "WorkshopRequestNotAdmitted", requestId = input?.RequestId }, statusCode: error is WorkshopNotAdmittedException ? 409 : 400); }
        });
        group.MapGet("/{id:guid}/messages/{requestId:guid}/images/{index:int}", async (Guid projectId, Guid id, Guid requestId, int index, WorkshopService service, CancellationToken token) =>
        {
            var image = await service.ImageAsync(projectId, id, requestId, index, token);
            return Results.File(image.Image.ReadValidated(), image.Image.ContentType, enableRangeProcessing: false);
        });
        group.MapPost("/{id:guid}/control", async (Guid projectId, Guid id, WorkshopControl input, WorkshopService service, CancellationToken token) => WorkshopService.ChatView(await service.ControlAsync(projectId, id, input, token)));
        group.MapGet("/{id:guid}/access", async (Guid projectId, Guid id, WorkshopAccess access, CancellationToken token) => await access.ReadAsync(projectId, id, token));
        group.MapPost("/{id:guid}/access/{permissionId:long}", async (Guid projectId, Guid id, long permissionId, WorkshopAccessDecision input, WorkshopAccess access, CancellationToken token) => await access.ReplyAsync(projectId, id, permissionId, input, token));
        group.MapGet("/{id:guid}/setup/{checkId:guid}", async (Guid projectId, Guid id, Guid checkId, WorkshopSetup setup, CancellationToken token) => await setup.ReadAsync(projectId, id, checkId, token));
        group.MapPost("/{id:guid}/setup/{checkId:guid}", async (Guid projectId, Guid id, Guid checkId, WorkshopSetupDecision input, WorkshopSetup setup, CancellationToken token) => await setup.ReplyAsync(projectId, id, checkId, input, token));
        group.MapGet("/{id:guid}/integrations/{writeId:guid}", async (Guid projectId, Guid id, Guid writeId, WorkshopIntegration integration, CancellationToken token) => await integration.ReadAsync(projectId, id, writeId, token));
        group.MapPost("/{id:guid}/integrations/{writeId:guid}", async (Guid projectId, Guid id, Guid writeId, WorkshopIntegrationDecision input, WorkshopIntegration integration, CancellationToken token) => await integration.ActAsync(projectId, id, writeId, input, token));
        group.MapGet("/{id:guid}/changes", async (Guid projectId, Guid id, WorkshopStore store, WorkshopOwners owners, IGitWorktreeReader reader, CancellationToken token) =>
        {
            var record = await store.ReadForDisplayAsync(projectId, id, token); var repositories = new List<object>();
            var sourceOwners = await owners.ListAsync(token); var ownerIds = WorkshopService.SourceOwnerIdsForDiff(record);
            foreach (var owner in sourceOwners.Where(owner => ownerIds is null ? owner.ProjectId == projectId : ownerIds.Contains(owner.Id)))
                if (owner.Directory is { } directory)
                    repositories.Add(new { owner.Name, directory, staged = await reader.ReadChangesAsync(directory, directory, "Staged", token), unstaged = await reader.ReadChangesAsync(directory, directory, "Unstaged", token) });
            return new { repositories,
                attribution = "Текущие изменения основной копии, включая ранее существовавшие. Это не доказательство авторства ИИ." };
        });
        return endpoints;
    }
}
