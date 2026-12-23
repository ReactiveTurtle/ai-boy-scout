using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;
using SessionManagement.OpenCode;
using ModuleContracts.Inbox;

namespace SessionManagement;

public static class SessionManagementModule
{
    public static IServiceCollection AddSessionManagement(this IServiceCollection services, string databasePath)
    {
        var path = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var connection = new SqliteConnectionStringBuilder { DataSource = path }.ToString();
        services.AddDbContext<SessionDbContext>(options => options.UseSqlite(connection,
            sqlite => sqlite.MigrationsHistoryTable("session_module_migrations")));
        services.AddSingleton<ChatSessions>();
        services.AddSingleton<IChatSessions>(provider => provider.GetRequiredService<ChatSessions>());
        services.AddSingleton<IChatSessionCatalog, ChatSessionCatalog>();
        services.TryAddSingleton<IChatModelCatalog, ChatModelCatalog>();
        services.AddSingleton<UserChatSessions>();
        services.AddSingleton<IUserChatSessions>(provider => provider.GetRequiredService<UserChatSessions>());
        services.AddSingleton<ExternalChatSessions>();
        services.AddSingleton<IExternalChatSessions>(provider => provider.GetRequiredService<ExternalChatSessions>());
        services.AddSingleton<SessionCommandGate>();
        services.AddSingleton<ICoordinatorChatSessions, CoordinatorChatSessions>();
        services.TryAddSingleton<IExternalSessionBackend, ExternalSessionBackend>();
        services.AddHostedService<UserChatCreationWorker>();
        services.AddScoped<IReadOnlyChatRuns, ReadOnlyChatRuns>();
        services.AddSingleton<IExecutorChatSessions>(provider => provider.GetRequiredService<ChatSessions>());
        services.AddSingleton<IRegisteredSessionFactory>(provider => provider.GetRequiredService<ChatSessions>());
        services.TryAddSingleton<ISessionBackend, NativeSessionBackend>();
        services.TryAddSingleton<ISessionTransport, SessionTransport>();
        services.TryAddScoped<IInboxAccessRequests, NativeInboxAccessRequests>();
        return services;
    }

    public static async Task InitializeSessionManagementAsync(this IServiceProvider services, CancellationToken token)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SessionDbContext>();
        if (db.Database.HasPendingModelChanges()) throw new InvalidOperationException("Session module EF model has uncommitted schema changes.");
        await db.Database.MigrateAsync(token);
    }

    // Optional host composition: the standalone session module does not require an Inbox provider.
    public static IServiceCollection AddUserSessionCompletionInbox(this IServiceCollection services)
    {
        services.AddScoped<IInboxSessionReplies, UserSessionReplies>();
        services.AddScoped(provider => new UserSessionCompletionInbox(provider.GetRequiredService<SessionDbContext>(),
            provider.GetRequiredService<ISessionTransport>(), provider.GetRequiredService<IInboxNotifications>()));
        services.AddHostedService<UserSessionCompletionWorker>();
        return services;
    }

    public static IEndpointRouteBuilder MapChatSessionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/chats", async Task<IResult> (CreateChatRequest request, IChatSessions sessions, CancellationToken token) =>
        {
            try { var chat = await sessions.CreateAsync(request, token); return Results.Created($"/api/chats/{chat.ChatId}", chat); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (HttpRequestException) { return Results.Problem("OpenCode недоступен.", statusCode: 503); }
        });
        endpoints.MapGet("/api/chats/{chatId:guid}", async Task<IResult> (Guid chatId, IChatSessions sessions, CancellationToken token) =>
        {
            try { return await sessions.GetAsync(chatId, token) is { } chat ? Results.Ok(chat) : Results.NotFound(); }
            catch (HttpRequestException) { return Results.Problem("OpenCode недоступен.", statusCode: 503); }
        });
        endpoints.MapGet("/api/chats/{chatId:guid}/messages", async Task<IResult> (Guid chatId, int? limit, string? cursor, IChatSessions sessions, CancellationToken token) =>
        {
            try { return await sessions.ReadMessagesAsync(chatId, limit ?? 30, cursor, token) is { } page ? Results.Ok(page) : Results.NotFound(); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (HttpRequestException) { return Results.Problem("OpenCode недоступен.", statusCode: 503); }
        });
        return endpoints;
    }
}
