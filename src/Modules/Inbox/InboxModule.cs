using System.Net;
using Inbox.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;

namespace Inbox;

public static class InboxModule
{
    public static IServiceCollection AddInboxModule(this IServiceCollection services, string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        services.AddDbContext<InboxDbContext>(options => options.UseSqlite(connection,
            sqlite => sqlite.MigrationsHistoryTable("inbox_module_migrations")));
        if (File.Exists(AInbox.Profile))
        {
            services.AddScoped<IInboxNotifications,AInbox>();
            services.AddScoped<IInboxTextRequests,AInboxTextRequests>();
            services.AddScoped<IInboxTextRequestReplies>(_ => new AInboxTextRequestReplies());
            services.AddScoped<IInboxChoiceRequests,AInboxChoiceRequests>();
            services.AddScoped<IInboxSessionReplies,AInboxSessionReplies>();
            services.AddScoped<IInboxNativePermissions,AInboxNativePermissions>();
        }
        else services.AddScoped<IInboxNotifications, InboxNotifications>();
        return services;
    }

    public static async Task InitializeInboxModuleAsync(this IServiceProvider services, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<InboxDbContext>();
        if (db.Database.HasPendingModelChanges()) throw new InvalidOperationException("Inbox module EF model has uncommitted schema changes.");
        await db.Database.MigrateAsync(token);
    }

    public static IEndpointRouteBuilder MapInboxModule(this IEndpointRouteBuilder endpoints)
    {
        var root = endpoints.MapGroup("/api/inbox");
        root.MapGet("/legacy", async (InboxDbContext db,CancellationToken t)=>await db.Notifications.AsNoTracking().ToArrayAsync(t));
        var group = root.MapGroup("/notifications");
        root.AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            // This host has no remote-client authentication. Notification publication grants no capabilities.
            if (context.HttpContext.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                request.Headers.TryGetValue("Origin", out var originValue) &&
                (!Uri.TryCreate(originValue.ToString(), UriKind.Absolute, out var origin) || !origin.IsLoopback ||
                 !string.Equals(origin.GetLeftPart(UriPartial.Authority), $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase)))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            try { return await next(context); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (KeyNotFoundException error) { return Results.NotFound(new { error = error.Message }); }
            catch (HttpRequestException) { return Results.Problem("Источник Inbox недоступен.", statusCode: 503); }
            catch (IOException) { return Results.Problem("Доставка не подтверждена. Повторите отправку того же сообщения.", statusCode: 503); }
            catch (OperationCanceledException) when (!context.HttpContext.RequestAborted.IsCancellationRequested)
            { return Results.Problem("Источник Inbox не ответил вовремя. Повторите отправку того же сообщения.", statusCode: 503); }
        });
        root.MapGet("/entries", async Task<IResult> (long? before, IInboxNotifications notifications, IEnumerable<IInboxFeedSource> sources,
            IEnumerable<IInboxSessionReplies> sessionReplies, CancellationToken token) =>
        {
            // Notifications remain available even when a native source is disconnected.
            var page = await notifications.ListAsync(false, 100, before, token);
            var items = page.Items.Select(item => new InboxFeedItem("notification_" + item.Id.ToString("N"), "Notification",
                item.SessionId ?? "", item.Title, "", null, null) { IsDurable = true, Notification = item }).ToList();
            var errors = new List<string>();
            foreach (var adapter in sessionReplies)
            {
                var details = await adapter.DescribeAsync(page.Items.Select(item => item.Id).ToArray(), token);
                for (var i = 0; i < items.Count; i++)
                    if (details.TryGetValue(items[i].Notification!.Id, out var completion))
                        items[i] = items[i] with { SessionCompletion = completion, ProjectDirectory = completion.Directory };
            }
            foreach (var source in before is null ? sources : [])
            {
                try { items.AddRange(await source.ListAsync(token)); }
                catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !token.IsCancellationRequested)
                { errors.Add("Источник запросов временно недоступен."); }
            }
            return Results.Ok(new { items, nextNotificationsBefore = page.NextBefore, sourceErrors = errors });
        });
        root.MapPost("/access-requests", async Task<IResult> (RequestInboxAccess request, IServiceProvider services, CancellationToken token) =>
        {
            if (string.IsNullOrWhiteSpace(request.SessionId) || request.SessionId.Length > 200 ||
                string.IsNullOrWhiteSpace(request.Action) || request.Action.Length > 120 ||
                request.Resources is null || request.Resources.Length is < 1 or > 16 || request.Resources.Any(resource => string.IsNullOrWhiteSpace(resource) || resource.Length > 4096) ||
                string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 4000)
                return Results.BadRequest(new { error = "Укажите sessionId, action, от 1 до 16 resources и причину запроса." });
            var adapter = services.GetService<IInboxAccessRequests>();
            if (adapter is null) return Results.Problem("Источник запросов доступа не подключён.", statusCode: 503);
            var result = await adapter.RequestAsync(request, token);
            return result.Effect == "ask" ? Results.Accepted(value: result) : Results.Ok(result);
        });
        root.MapPost("/entries/{requestId}/permission", async Task<IResult> (string requestId, InboxPermissionDecision request,
            IEnumerable<IInboxRequestResponder> responders, CancellationToken token) =>
        {
            if (request.Reply is not ("once" or "always" or "reject")) return Results.BadRequest(new { error = "Выберите допустимое решение доступа." });
            ValidateRequestId(requestId);
            foreach (var responder in responders)
                if (await responder.ReplyToPermissionAsync(requestId, request.Reply, token)) return Results.Ok();
            return StaleRequest();
        });
        root.MapPost("/entries/{requestId}/answer", async Task<IResult> (string requestId, InboxQuestionAnswer request,
            IEnumerable<IInboxRequestResponder> responders, CancellationToken token) =>
        {
            if (request.Answers is null || request.Answers.Any(answer => answer is null)) return Results.BadRequest(new { error = "Передайте ответы на вопросы." });
            ValidateRequestId(requestId);
            foreach (var responder in responders)
                if (await responder.ReplyToQuestionAsync(requestId, request.Answers, token)) return Results.Ok();
            return StaleRequest();
        });
        root.MapPost("/entries/{requestId}/reject", async Task<IResult> (string requestId,
            IEnumerable<IInboxRequestResponder> responders, CancellationToken token) =>
        {
            ValidateRequestId(requestId);
            foreach (var responder in responders)
                if (await responder.RejectQuestionAsync(requestId, token)) return Results.Ok();
            return StaleRequest();
        });
        group.MapPost("", async Task<IResult> (PublishInboxNotification request, IInboxNotifications inbox, CancellationToken token) =>
        {
            var result = await inbox.PublishAsync(request, token);
            return result.Created ? Results.Created($"/api/inbox/notifications/{result.Notification.Id}", result.Notification)
                : Results.Ok(result.Notification);
        });
        group.MapPost("/{id:guid}/reply", async Task<IResult> (Guid id, ReplyToInboxSession request,
            IEnumerable<IInboxSessionReplies> adapters, IInboxNotifications notifications, CancellationToken token) =>
        {
            if (string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 16000)
                return Results.BadRequest(new { error = "Введите сообщение длиной от 1 до 16000 символов." });
            foreach (var adapter in adapters)
                if (await adapter.ReplyAsync(id, request.Text.Trim(), token))
                {
                    await notifications.MarkReadAsync(id, token);
                    return Results.Ok();
                }
            return Results.NotFound(new { error = "У этого уведомления нет доступной пользовательской сессии для ответа." });
        });
        group.MapGet("", async (bool? unreadOnly, int? limit, long? before, IInboxNotifications inbox, CancellationToken token) =>
            await inbox.ListAsync(unreadOnly ?? false, limit ?? 50, before, token));
        group.MapGet("/{id:guid}", async Task<IResult> (Guid id, IInboxNotifications inbox, CancellationToken token) =>
            await inbox.GetAsync(id, token) is { } item ? Results.Ok(item) : Results.NotFound());
        group.MapPut("/{id:guid}/read", async Task<IResult> (Guid id, IInboxNotifications inbox, CancellationToken token) =>
            await inbox.MarkReadAsync(id, token) is { } item ? Results.Ok(item) : Results.NotFound());
        return endpoints;
    }

    private static IResult StaleRequest() => Results.Conflict(new { error = "Запрос уже обработан или больше не ожидает ответа. Обновите Inbox." });
    private static void ValidateRequestId(string requestId)
    {
        if (string.IsNullOrWhiteSpace(requestId) || requestId.Length > 2048 || requestId.Any(char.IsControl))
            throw new ArgumentException("Некорректный идентификатор запроса Inbox.");
    }
}
