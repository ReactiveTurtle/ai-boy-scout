using System.Text.Json.Serialization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ModuleContracts.Sessions;
using ModuleContracts.Inbox;

namespace TodoGraph.DevelopmentChatPlugin;

internal static class ExternalChatEndpoints
{
    private const string Consumer = "development-chat";
    private static readonly ExternalChatJson ContinuationInputJson = new(new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, PropertyNameCaseInsensitive = false });
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapGet("/external/existing-link", (Guid projectId, string directory, string sessionId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.FindExistingAsync(Consumer, projectId, directory, sessionId, token)));
        group.MapGet("/external/connection", (Guid projectId, string directory, [FromServices] ChatConnectionStore store) =>
            Invoke(() => Task.FromResult(store.Read(projectId, directory))));
        group.MapPost("/external/connection", (Guid projectId, [FromBody] SaveChatConnection request, [FromServices] ChatConnectionStore store, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(async () =>
            {
                var link = await sessions.ReadAsync(Consumer, projectId, request.LinkId, token);
                if (!ChatConnectionStore.Same(link.Session.Directory, request.Directory)) throw new InvalidOperationException("Ссылка относится к другому worktree. Подключение не изменено.");
                return store.Save(projectId, request);
            }));
        group.MapGet("/external/preview", (Guid projectId, string directory, string sessionId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.PreviewAsync(Consumer, projectId, directory, sessionId, token)));
        group.MapPost("/external/links", (Guid projectId, [FromBody] AttachExternalChat request, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.AttachAsync(Consumer, projectId, request.Directory, request.SessionId, token)));
        group.MapGet("/external/links/{linkId:guid}", (Guid projectId, Guid linkId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.ReadAsync(Consumer, projectId, linkId, token)));
        group.MapGet("/external/links/{linkId:guid}/messages", (Guid projectId, Guid linkId, string? cursor, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.MessagesAsync(Consumer, projectId, linkId, cursor, token)));
        group.MapGet("/external/links/{linkId:guid}/pending-facts", (Guid projectId, Guid linkId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.PendingFactsAsync(Consumer, projectId, linkId, token)));
        group.MapGet("/external/links/{linkId:guid}/workturn-facts", (Guid projectId, Guid linkId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.WorkTurnFactsAsync(Consumer, projectId, linkId, token)));
        group.MapGet("/external/links/{linkId:guid}/workturn-contract", (Guid projectId, Guid linkId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.InspectWorkTurnContractAsync(Consumer, projectId, linkId, token)));
        group.MapGet("/external/links/{linkId:guid}/queued-inputs", (Guid projectId, Guid linkId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.QueuedInputsAsync(Consumer, projectId, linkId, token)));
        group.MapGet("/external/links/{linkId:guid}/queued-inputs/{inputId}/wake", (Guid projectId, Guid linkId, string inputId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.InputWakeAsync(Consumer, projectId, linkId, inputId, token)));
        group.MapPost("/external/links/{linkId:guid}/queued-inputs/{inputId}/wake", WakeInput);
        group.MapGet("/external/links/{linkId:guid}/queued-inputs/{inputId}/wake/retry-check", (Guid projectId, Guid linkId, string inputId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.CheckInputWakeRetryAsync(Consumer, projectId, linkId, inputId, token)));
        group.MapGet("/external/links/{linkId:guid}/queued-inputs/{inputId}/wake/retry", (Guid projectId, Guid linkId, string inputId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.InputWakeRetryAsync(Consumer, projectId, linkId, inputId, token)));
        group.MapPost("/external/links/{linkId:guid}/queued-inputs/{inputId}/wake/retry", RetryWakeInput);
        group.MapPost("/external/links/{linkId:guid}/continuations", SubmitContinuation);
        group.MapGet("/external/links/{linkId:guid}/continuations/{requestId:guid}", (Guid projectId, Guid linkId, Guid requestId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.ObserveContinuationAsync(Consumer, projectId, linkId, requestId, token)));
        group.MapPost("/external/links/{linkId:guid}/sends", (Guid projectId, Guid linkId, [FromBody] SendExternalChat request, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.SendAsync(Consumer, projectId, linkId, request.RequestId, request.Text, token)));
        group.MapPost("/external/links/{linkId:guid}/sends/{requestId:guid}/check", (Guid projectId, Guid linkId, Guid requestId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.CheckAsync(Consumer, projectId, linkId, requestId, token)));
        group.MapPost("/external/links/{linkId:guid}/sends/{requestId:guid}/decision", (Guid projectId, Guid linkId, Guid requestId, [FromBody] ExternalChatDecision request, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.DecideAsync(Consumer, projectId, linkId, requestId, request.DecisionId, request.Option, token)));
        group.MapGet("/external/links/{linkId:guid}/permissions", (Guid projectId, Guid linkId, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.PermissionsAsync(Consumer, projectId, linkId, token)));
        group.MapPost("/external/links/{linkId:guid}/permissions/{id:long}", (Guid projectId, Guid linkId, long id, [FromBody] ExternalPermissionDecision request, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
            Invoke(() => sessions.ReplyPermissionAsync(Consumer, projectId, linkId, id, request.Decision, token)));
    }
    private static Task<IResult> WakeInput(Guid projectId, Guid linkId, string inputId, HttpContext http, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
        WakeInputBody(projectId, linkId, inputId, http, sessions, false, token);
    private static Task<IResult> RetryWakeInput(Guid projectId, Guid linkId, string inputId, HttpContext http, [FromServices] IExternalChatSessions sessions, CancellationToken token) =>
        WakeInputBody(projectId, linkId, inputId, http, sessions, true, token);
    private static async Task<IResult> WakeInputBody(Guid projectId, Guid linkId, string inputId, HttpContext http, IExternalChatSessions sessions, bool retry, CancellationToken token)
    {
        const int limit = 2048;
        if (http.Request.ContentLength > limit) return Error("Тело wake превышает 2КиБ.", 413);
        if (!http.Request.HasJsonContentType()) return Error("Нужно JSON тело wake.", 415);
        using var buffer = new MemoryStream(); var bytes = new byte[512]; int read;
        while ((read = await http.Request.Body.ReadAsync(bytes, token)) != 0)
        {
            if (buffer.Length + read > limit) return Error("Тело wake превышает 2КиБ.", 413);
            buffer.Write(bytes, 0, read);
        }
        ExternalInputWakeRequest? request;
        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray(), new() { MaxDepth = 4, AllowDuplicateProperties = false });
            if (retry)
            {
                var input = document.Deserialize(ContinuationInputJson.ExternalInputWakeRetryRequest);
                if (input is null) return Error("Нужно тело адресного retry.", 400);
                return await Invoke(() => sessions.RetryInputWakeAsync(Consumer, projectId, linkId, inputId, input, token));
            }
            request = document.Deserialize(ContinuationInputJson.ExternalInputWakeRequest);
        }
        catch (JsonException) { return Error("Неверное JSON тело wake.", 400); }
        if (request is null) return Error("Нужно тело wake.", 400);
        return await Invoke(() => sessions.WakeInputAsync(Consumer, projectId, linkId, inputId, request, token));
    }
    private static async Task<IResult> SubmitContinuation(Guid projectId, Guid linkId, HttpContext http, [FromServices] IExternalChatSessions sessions, CancellationToken token)
    {
        // Per-route finite read BEFORE binding/deserializing. No global legacy body policy or unbounded ReadFromJsonAsync.
        const int maximumBytes = 64 * 1024;
        if (http.Request.ContentLength > maximumBytes) return Error("Тело продолжения превышает 64КиБ.", 413);
        if (!http.Request.HasJsonContentType()) return Error("Нужно JSON тело продолжения.", 415);
        using var buffer = new MemoryStream(); var bytes = new byte[4096]; int read;
        while ((read = await http.Request.Body.ReadAsync(bytes, token)) != 0)
        {
            if (buffer.Length + read > maximumBytes) return Error("Тело продолжения превышает 64КиБ.", 413);
            buffer.Write(bytes, 0, read);
        }
        ExternalContinuationRequest? request;
        try
        {
            using var document = JsonDocument.Parse(buffer.ToArray(), new() { MaxDepth = 16, AllowDuplicateProperties = false });
            request = document.Deserialize(ContinuationInputJson.ExternalContinuationRequest);
        }
        catch (JsonException) { return Error("Неверное JSON тело продолжения.", 400); }
        if (request is null) return Error("Нужно тело продолжения.", 400);
        return await Invoke(() => sessions.SubmitContinuationAsync(Consumer, projectId, linkId, request, token));
    }
    private static async Task<IResult> Invoke<T>(Func<Task<T>> action)
    {
        try { return Results.Json(await action(), ExternalChatJson.Default.Options); }
        catch (ArgumentException error) { return Error(error.Message, 400); }
        catch (KeyNotFoundException error) { return Error(error.Message, 404); }
        catch (InvalidOperationException error) { return Error(error.Message, 409); }
        catch (NotSupportedException) { return Error("Host не поддерживает запрошенный контракт external-chat observations. Требуется совместимое обновление; native fallback запрещён.", 503); }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException)
        { return Error("OpenCode или AInbox недоступны. Восстановите подключение и повторите проверку; ввод и исходный RequestId сохранены.", 503); }
    }
    private static IResult Error(string message, int status) => Results.Json(new System.Text.Json.Nodes.JsonObject { ["error"] = message }, statusCode: status);
}
internal sealed record AttachExternalChat(string Directory, string SessionId);
internal sealed record SendExternalChat(Guid RequestId, string Text);
internal sealed record ExternalChatDecision(long DecisionId, string Option);
internal sealed record ExternalPermissionDecision(string Decision);
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AttachExternalChat))]
[JsonSerializable(typeof(ChatConnection))]
[JsonSerializable(typeof(SaveChatConnection))]
[JsonSerializable(typeof(ModuleContracts.Plugins.DevelopmentCoordinatorInput))]
[JsonSerializable(typeof(ModuleContracts.Plugins.DevelopmentCoordinatorDecision))]
[JsonSerializable(typeof(SendExternalChat))]
[JsonSerializable(typeof(ExternalChatDecision))]
[JsonSerializable(typeof(ExternalPermissionDecision))]
[JsonSerializable(typeof(ExternalChatPreview))]
[JsonSerializable(typeof(ExternalChatLink))]
[JsonSerializable(typeof(ExternalChatLinkLookup))]
[JsonSerializable(typeof(ExternalChatMessages))]
[JsonSerializable(typeof(ExternalChatSend))]
[JsonSerializable(typeof(ExternalChatPendingFacts))]
[JsonSerializable(typeof(ExternalChatWorkTurnFacts))]
[JsonSerializable(typeof(ExternalQueuedInputs))]
[JsonSerializable(typeof(ExternalInputWake))]
[JsonSerializable(typeof(ExternalInputWakeRequest))]
[JsonSerializable(typeof(ExternalInputWakeRetryRequest))]
[JsonSerializable(typeof(ExternalInputWakeRetryCheck))]
[JsonSerializable(typeof(ExternalInputWakeRetry))]
[JsonSerializable(typeof(ExternalChatContractInspection))]
[JsonSerializable(typeof(ExternalContinuationRequest))]
[JsonSerializable(typeof(ExternalContinuationReceipt))]
[JsonSerializable(typeof(ExternalTerminalBoundary))]
[JsonSerializable(typeof(ExternalPendingSource))]
[JsonSerializable(typeof(IReadOnlyList<InboxNativePermission>))]
[JsonSerializable(typeof(InboxNativePermission))]
internal partial class ExternalChatJson : JsonSerializerContext;
