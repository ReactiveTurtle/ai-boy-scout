using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace TodoGraph.GitCommitPlugin;

internal static class CommitAllEndpoint
{
    internal sealed record Snapshot(GitObservation State, GitDiffSnapshot Staged, GitDiffSnapshot Unstaged)
    {
        public static string? Unavailable(GitDiffSnapshot staged, GitDiffSnapshot unstaged) => staged.State != "Ready" || unstaged.State != "Ready"
            ? "Полный состав изменений недоступен. Обновите данные перед ИИ-коммитом."
            : staged.Version?.Kind != "ContentFingerprint" || unstaged.Version?.Kind != "ContentFingerprint"
                ? "Не удалось подтвердить содержимое всех файлов (например, большой файл или submodule). ИИ-коммит заблокирован."
                : staged.Files.Concat(unstaged.Files).Any(file => file.Status == "Conflicted")
                    ? "Сначала разрешите конфликты вручную." : null;
        public static string? Token(string stateToken, GitDiffSnapshot staged, GitDiffSnapshot unstaged) => Unavailable(staged, unstaged) is not null
            ? null : PluginGit.Digest("commit-all-v1\0" + stateToken + "\0" + staged.Version!.Id + "\0" + unstaged.Version!.Id);
        public string? AllUnavailable => Unavailable(Staged, Unstaged);
        public string? AllToken => Token(State.Token, Staged, Unstaged);
    }

    internal static async Task<Snapshot> Capture(Guid projectId, string directory, IPluginProjectContext projects, IGitWorktreeSummaryReader summaries, IGitWorktreeReader reader, CancellationToken token)
    {
        var state = await PluginGit.Observe(projects, summaries, projectId, directory, token);
        var root = await projects.RepositoryAsync(projectId, token);
        var staged = await reader.ReadChangesAsync(root, state.Directory, "Staged", token);
        var unstaged = await reader.ReadChangesAsync(root, state.Directory, "Unstaged", token);
        if ((await PluginGit.Observe(projects, summaries, projectId, directory, token)).Token != state.Token)
            throw new InvalidOperationException("Index/HEAD изменился. Обновите состав коммита.");
        return new(state, staged, unstaged);
    }

    public static void Map(IEndpointRouteBuilder endpoints) => endpoints.MapPost("/projects/{projectId:guid}/commit-all", async (Guid projectId, [FromBody] CommitAll request, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, [FromServices] IGitWorktreeReader reader, [FromServices] IPluginCommitMessageAgent ai, CancellationToken token) =>
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(7)); token = deadline.Token;
        var root = await projects.RepositoryAsync(projectId, token);
        var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
        var data = PluginGit.DataDirectory(common, "git-commit/" + projectId.ToString("N"));
        // Check durable identity before observing the now-clean tree or trying to acquire an in-flight lease.
        if (MutationJournal.Read(data, request.RequestId) is not null)
            return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, _ => throw new InvalidOperationException(), token, CommitJson.Options), CommitJson.Options);
        using var lease = PluginGit.Lease(common);
        var snapshot = await Capture(projectId, request.Directory, projects, summaries, reader, token);
        if (snapshot.AllUnavailable is { } unavailable) throw new InvalidOperationException(unavailable);
        if (snapshot.AllToken != request.ExpectedToken) throw new InvalidOperationException("Состав или содержимое worktree изменилось. Обновите перед ИИ-коммитом.");
        if (snapshot.Staged.Files.Count + snapshot.Unstaged.Files.Count == 0) throw new InvalidOperationException("Нет изменений для коммита.");
        var state = snapshot.State;
        if ((await PluginGit.Required(state.Directory, ["ls-files", "-u", "-z"], token)).Length > 0 ||
            new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(name => File.Exists(Path.Combine(state.GitDirectory, name))) ||
            Directory.Exists(Path.Combine(state.GitDirectory, "rebase-merge")) || Directory.Exists(Path.Combine(state.GitDirectory, "rebase-apply")))
            throw new InvalidOperationException("Завершите конфликт/merge/rebase/cherry-pick вручную до ИИ-коммита.");
        using var edit = new IndexTransaction(state); await edit.Initialize(state.Directory, token);
        await Current();
        // Native Git handles additions/deletions/renames/ignores and filters. Never installs this index on failure.
        await PluginGit.Required(state.Directory, ["add", "--all", "--", "."], token, edit.TemporaryIndex);
        var tree = await PluginGit.Required(state.Directory, ["write-tree"], token, edit.TemporaryIndex);
        if (state.Head is not null && tree == await PluginGit.Required(state.Directory, ["rev-parse", "HEAD^{tree}"], token))
            throw new InvalidOperationException("Итоговое дерево совпадает с HEAD; пустой коммит не создаётся.");
        await Current();
        var diff = await PluginGit.Required(state.Directory, ["diff", "--cached", "--no-ext-diff", "--no-textconv", "--no-color", "--no-relative", "--full-index", "--find-renames", "--unified=3", "--"], token, edit.TemporaryIndex);
        var context = new JsonObject { ["scope"] = "AllWorktreeChanges", ["tree"] = tree, ["finalDiff"] = diff }.ToJsonString();
        if (Encoding.UTF8.GetByteCount(context) > 131072) throw new InvalidOperationException("Итоговый контекст больше 128 КиБ; он не обрезан. ИИ-коммит не запущен.");
        return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, async ct =>
        {
            var aiDirectory = PluginGit.DataDirectory(common, "git-commit-all-ai/" + projectId.ToString("N")); PluginGit.DemandPlain(aiDirectory);
            var message = (await ai.ComposeAsync(request.RequestId, state.Directory, request.Model, request.Variant, context, aiDirectory, ct)).Trim();
            if (message.Length is 0 or > 4000 || message.Contains('\0')) throw new InvalidOperationException("ИИ не вернул допустимое сообщение коммита.");
            await Current();
            var messageFile = Path.Combine(state.GitDirectory, "todograph-message-" + Guid.NewGuid().ToString("N"));
            try
            {
                await File.WriteAllTextAsync(messageFile, message + "\n", new UTF8Encoding(false), ct);
                // Normal native commit: no hook/signing overrides, amend, push or fallback.
                await PluginGit.Required(state.Directory, ["commit", "--file", messageFile, "--cleanup=strip"], ct, edit.TemporaryIndex);
                var head = await PluginGit.Required(state.Directory, ["rev-parse", "HEAD"], ct);
                var actualTree = await PluginGit.Required(state.Directory, ["rev-parse", "HEAD^{tree}"], ct);
                var parents = (await PluginGit.Required(state.Directory, ["show", "-s", "--format=%P", "HEAD"], ct)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var branch = await PluginGit.Run(state.Directory, ["symbolic-ref", "--quiet", "HEAD"], ct);
                if (head == state.Head || actualTree != tree || (state.Head is null ? parents.Length != 0 : parents.Length != 1 || parents[0] != state.Head) ||
                    (branch.Code == 0 ? branch.Output.Trim() : null) != state.Branch)
                    throw new InvalidOperationException("Коммит отличается от подтверждённого дерева/родителя. Проверьте Git вручную; повтор запрещён.");
                edit.Install();
                return new CommitAllOutcome(state.Directory, head, tree, message, "AllWorktreeChanges", true, false);
            }
            finally { if (File.Exists(messageFile)) File.Delete(messageFile); }
        }, token, CommitJson.Options), CommitJson.Options);

        async Task Current()
        {
            if ((await Capture(projectId, state.Directory, projects, summaries, reader, token)).AllToken != request.ExpectedToken)
                throw new InvalidOperationException("Worktree изменился после нажатия. Подготовленный index не установлен, коммит не выполняется.");
        }
    });
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CommitAll(Guid RequestId, string Directory, string ExpectedToken, string Model, string? Variant);
