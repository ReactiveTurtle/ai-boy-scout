using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UiCreationTrack(Guid RequestId, Guid BindingId, string Kind, Guid? PreviousRequestId, string Model, string? Variant);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record UiCreationTracking(string ConsumerId, string ConsumerContract, UiCreationTrack Tracking);

internal static class CreationUi
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/projects/{projectId:guid}/creation-ui");
        group.AddEndpointFilter(async (context, next) =>
        {
            try { return await next(context); }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or KeyNotFoundException or UnauthorizedAccessException)
            { return Results.Json(new JsonObject { ["error"] = "Форма создания не может подтвердить исходное действие. " + (error is IOException ? "Проверьте хранилище владельца." : error.Message) }, WorktreeJson.Options, statusCode: error is UnauthorizedAccessException ? 403 : error is KeyNotFoundException ? 404 : error is IOException ? 503 : 409); }
        });
        group.MapGet("", async (Guid projectId, [FromServices] IPluginProjectContext projects, CancellationToken token) => WorktreeJson.Result(new JsonObject { ["protocol"] = "worktree-create-ui-v1", ["slot"] = "repository.toolbar", ["element"] = "tg-worktree-create", ["repositoryPath"] = await projects.RepositoryAsync(projectId, token) }));
        group.MapPost("/track", async (Guid projectId, [FromBody] UiCreationTracking input, [FromServices] IPluginPublicApi api, [FromServices] CreationUiAdmission admission, CancellationToken token) =>
        {
            using var slot = admission.TryEnter() ?? throw new InvalidOperationException("Другое создание выполняется. Дождитесь его результата; исходный RequestId сохранён.");
            if (input.Tracking is null || input.Tracking.RequestId == Guid.Empty || input.Tracking.BindingId == Guid.Empty ||
                string.IsNullOrWhiteSpace(input.ConsumerId) || input.ConsumerId.Length > 64 || input.ConsumerContract?.Length is not (> 0 and <= 64)) throw new ArgumentException("Некорректный адрес потребителя формы.");
            var payload = JsonSerializer.SerializeToElement(input.Tracking, WorktreeJsonContext.Default.UiCreationTrack);
            // Host binds this installed owner as caller, never UI event data or a URL.
            var result = await api.CommandAsync(input.ConsumerId, "worktree-creation.track", input.ConsumerContract, projectId, new(), payload, token);
            return WorktreeJson.Result(result);
        });
        group.MapGet("/results/{requestId:guid}", async (Guid projectId, Guid requestId, [FromServices] IPluginProjectContext projects,
            [FromServices] IGitWorkspaceCreator creator, [FromServices] CreationAdmission admission, CancellationToken token) =>
        {
            using var slot = admission.TryEnter();
            if (slot is null) return WorktreeJson.Result(new PluginReceipt(requestId, "Unknown", "Владелец выполняет создание. Проверяется исходный RequestId, новое действие не запускается."));
            var root = await projects.RepositoryAsync(projectId, token);
            var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            var receipt = MutationJournal.Read(PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N")), requestId);
            return WorktreeJson.Result(await CreationRecovery.Resolve(receipt ?? new PluginReceipt(requestId, "Unknown", "Исходный результат ещё не подтверждён; автоматического повтора нет."), root, projectId, creator, token));
        });
    }
}
