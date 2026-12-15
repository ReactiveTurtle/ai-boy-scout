using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace TodoGraph.GitWorktreesPlugin;

internal static class CreationRecovery
{
    internal static string Consumer(Guid projectId) => "todograph:repository:" + projectId.ToString("N");
    private static object Result(GitWorkspaceCreation creation) => new JsonObject { ["kind"] = "Created", ["directory"] = creation.WorktreePath,
        ["branch"] = creation.Branch, ["startCommit"] = creation.StartCommit, ["baseRef"] = null, ["upstream"] = null, ["localOnly"] = true, ["pushed"] = false,
        ["recovered"] = true, ["reason"] = "Результат исходного создания подтверждён квитанцией Git-исполнителя." };

    internal static async Task<PluginReceipt> Resolve(PluginReceipt receipt, string root, Guid projectId, IGitWorkspaceCreator creator, CancellationToken token)
    {
        if (receipt.State == "Completed") return receipt;
        var creation = await creator.ReadAsync(root, Consumer(projectId), receipt.RequestId, token);
        // Only durable module evidence, never a guess from a mutable ref/path.
        return creation?.State == "Completed" ? new(receipt.RequestId, "Completed", creation.Message, Result(creation)) : receipt;
    }

    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/projects/{projectId:guid}/creations/{requestId:guid}", async Task<IResult> (Guid projectId, Guid requestId,
            [FromServices] IPluginProjectContext projects, [FromServices] IGitWorkspaceCreator creator, CancellationToken token) =>
        {
            var root = await projects.RepositoryAsync(projectId, token);
            var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            var receipt = MutationJournal.Read(PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N")), requestId);
            if (receipt is null) return Results.NotFound();
            receipt = await Resolve(receipt, root, projectId, creator, token);
            var creation = await creator.ReadAsync(root, Consumer(projectId), requestId, token);
            if (creation is null) return Results.Ok(new JsonObject { ["receipt"] = WorktreeJson.Node(receipt), ["canRecover"] = false, ["reason"] = "Git-исполнитель ещё не зарегистрировал создание. Проверьте исходный запрос; новый не создаётся.", ["creation"] = null });
            var status = await creator.InspectRecoveryAsync(root, Consumer(projectId), requestId, token);
            return Results.Ok(new JsonObject { ["receipt"] = WorktreeJson.Node(receipt), ["canRecover"] = status.CanRecover, ["reason"] = status.Reason, ["recoveryRequestId"] = status.RecoveryRequestId,
                ["creation"] = new JsonObject { ["directory"] = creation.WorktreePath, ["branch"] = creation.Branch, ["startCommit"] = creation.StartCommit, ["state"] = creation.State } });
        });
        endpoints.MapPost("/projects/{projectId:guid}/creations/{originalId:guid}/recover", async (Guid projectId, Guid originalId,
            [FromBody] RecoverCreation request, [FromServices] IPluginProjectContext projects, [FromServices] IPluginProjectSettings settings, [FromServices] IGitWorkspaceCreator creator, CancellationToken token) =>
        {
            if (originalId == Guid.Empty || request.RequestId == Guid.Empty || originalId == request.RequestId) throw new ArgumentException("Нужны исходный RequestId и отдельный RequestId восстановления.");
            var root = await projects.RepositoryAsync(projectId, token);
            var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            using var lease = PluginGit.Lease(common);
            var data = PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N"));
            var payload = new JsonObject { ["originalId"] = originalId, ["requestId"] = request.RequestId };
            var recoveryData = Path.Combine(data, "creation-recovery");
            if (MutationJournal.Read(recoveryData, request.RequestId) is not null)
                return MutationJournal.Result(await MutationJournal.Execute(recoveryData, request.RequestId, payload, _ => throw new InvalidOperationException(), token, WorktreeJson.Options), WorktreeJson.Options);
            var original = MutationJournal.Read(data, originalId) ?? throw new KeyNotFoundException();
            if (original.State != "Unknown") throw new InvalidOperationException("Восстановление доступно только для неподтверждённого исходного создания.");
            var status = await creator.InspectRecoveryAsync(root, Consumer(projectId), originalId, token);
            if (status.RecoveryRequestId is { } recoveryId && recoveryId != request.RequestId) throw new InvalidOperationException("Исходное восстановление уже имеет другой RequestId; новый запуск запрещён.");
            if (!status.CanRecover && status.Creation.State != "Completed") throw new InvalidOperationException(status.Reason ?? "Безопасность восстановления не подтверждена.");
            await projects.DemandIdleAsync(projectId, status.Creation.WorktreePath, token);
            if ((await settings.DisabledAsync(projectId, token)).Contains("git-worktrees")) throw new InvalidOperationException("Плагин выключен для проекта.");
            return MutationJournal.Result(await MutationJournal.Execute(recoveryData, request.RequestId, payload, async ct =>
            {
                var created = await creator.RecoverAsync(root, Consumer(projectId), originalId, request.RequestId, ct);
                if (created.State != "Completed") throw new InvalidOperationException(created.Message ?? "Восстановление не подтверждено; сохраняйте RequestId восстановления.");
                return Result(created);
            }, token, WorktreeJson.Options), WorktreeJson.Options);
        });
    }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record RecoverCreation(Guid RequestId);
