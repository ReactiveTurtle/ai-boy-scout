using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace TodoGraph.GitCommitPlugin;

public sealed class CommitPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) => services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
        options.SerializerOptions.TypeInfoResolverChain.Insert(0, CommitJsonContext.Default));
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        CommitAllEndpoint.Map(endpoints);
        PushEndpoint.Map(endpoints);
        LocalPushCounts.Map(endpoints);
        endpoints.MapGet("/projects/{projectId:guid}/state", async (Guid projectId, string directory, [FromServices] IPluginGitChangesReader snapshots, CancellationToken token) =>
        {
            var snapshot = await snapshots.ReadAsync(projectId, directory, token);
            return CommitJson.Result(new CommitState(snapshot.Token, snapshot.Head, snapshot.Branch, snapshot.Staged, snapshot.Unstaged,
                CommitAllEndpoint.Snapshot.Token(snapshot.Token, snapshot.Staged, snapshot.Unstaged),
                CommitAllEndpoint.Snapshot.Unavailable(snapshot.Staged, snapshot.Unstaged)));
        });
        endpoints.MapGet("/projects/{projectId:guid}/receipts/{requestId:guid}", async (Guid projectId, Guid requestId, [FromServices] IPluginProjectContext projects, CancellationToken token) =>
        {
            var root = await projects.RepositoryAsync(projectId, token); var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            var receipt = MutationJournal.Read(PluginGit.DataDirectory(common, "git-commit/" + projectId.ToString("N")), requestId); return receipt is null ? Results.NotFound() : CommitJson.Result(receipt);
        });
        endpoints.MapPost("/projects/{projectId:guid}/suggest", async (Guid projectId, [FromBody] Suggest request, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, [FromServices] IGitWorktreeReader reader, [FromServices] IPluginTextAgent ai, CancellationToken token) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(5)); token = deadline.Token;
            var state = await PluginGit.Observe(projects, summaries, projectId, request.Directory, token);
            if (request.ExpectedToken != state.Token) throw new InvalidOperationException("Staged snapshot изменился; обновите перед предложением.");
            var root = await projects.RepositoryAsync(projectId, token); var staged = await reader.ReadChangesAsync(root, state.Directory, "Staged", token);
            if (staged.State != "Ready" || staged.Files.Count == 0) throw new InvalidOperationException("Нет доступных staged-изменений.");
            // CapturedAt is observation time, not content identity; exact retries must retain identical input.
            var context = new JsonObject { ["instruction"] = "Предложи сообщение локального коммита для этих staged-изменений. Ничего не выполняй.",
                ["staged"] = new JsonObject { ["Comparison"] = staged.Comparison, ["State"] = staged.State, ["Warning"] = staged.Warning,
                    ["Version"] = JsonSerializer.SerializeToNode(staged.Version), ["Files"] = JsonSerializer.SerializeToNode(staged.Files) } }.ToJsonString();
            var aiDirectory = PluginGit.DataDirectory(state.Common, "git-commit-ai/" + projectId.ToString("N")); PluginGit.DemandPlain(aiDirectory);
            string message;
            try { message = await ai.SuggestAsync(request.RequestId, state.Directory, request.Model, request.Variant, context, aiDirectory, token); }
            catch (PluginTextFailureException error) { return Results.Conflict(new JsonObject { ["error"] = error.Message, ["requestId"] = request.RequestId, ["proposalFailed"] = true }); }
            var latest = await PluginGit.Observe(projects, summaries, projectId, request.Directory, token);
            if (latest.Token != state.Token) return Results.Conflict(new JsonObject { ["error"] = "Index/HEAD изменился пока ИИ отвечал. Предложение завершено, но не применено; обновите снимок.", ["requestId"] = request.RequestId, ["proposalFailed"] = true });
            return CommitJson.Result(new CommitProposal(request.RequestId, message, state.Token, true));
        });
        endpoints.MapPost("/projects/{projectId:guid}/commit", async (Guid projectId, [FromBody] Commit request, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, [FromServices] IGitWorktreeReader reader, CancellationToken token) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(3)); token = deadline.Token;
            var root = await projects.RepositoryAsync(projectId, token); var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            using var lease = PluginGit.Lease(common); var data = PluginGit.DataDirectory(common, "git-commit/" + projectId.ToString("N"));
            if (MutationJournal.Read(data, request.RequestId) is not null) return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, _ => throw new InvalidOperationException(), token, CommitJson.Options), CommitJson.Options);
            if (string.IsNullOrWhiteSpace(request.Message) || request.Message.Length > 4000 || request.Message.Contains('\0')) throw new ArgumentException("Сообщение должно содержать 1–4000 символов, без NUL.");
            var state = await PluginGit.Observe(projects, summaries, projectId, request.Directory, token);
            if (state.Token != request.ExpectedToken) throw new InvalidOperationException("Index/HEAD изменился. Перечитайте staged перед коммитом.");
            var staged = await reader.ReadChangesAsync(root, state.Directory, "Staged", token);
            if (staged.State != "Ready" || staged.Files.Count == 0 || staged.Files.Any(file => file.Status == "Conflicted")) throw new InvalidOperationException("Нужен непустой доступный staged без конфликтов.");
            if ((await PluginGit.Required(state.Directory, ["ls-files", "-u", "-z"], token)).Length > 0 || new[] { "MERGE_HEAD", "CHERRY_PICK_HEAD", "REVERT_HEAD" }.Any(name => File.Exists(Path.Combine(state.GitDirectory, name))) ||
                Directory.Exists(Path.Combine(state.GitDirectory, "rebase-merge")) || Directory.Exists(Path.Combine(state.GitDirectory, "rebase-apply"))) throw new InvalidOperationException("Завершите конфликт/merge/rebase/cherry-pick вручную до обычного коммита.");
            using var edit = new IndexTransaction(state); await edit.Initialize(state.Directory, token);
            if ((await PluginGit.Observe(projects, summaries, projectId, request.Directory, token)).Token != state.Token) throw new InvalidOperationException("Index изменился до блокировки.");
            var expectedTree = await PluginGit.Required(state.Directory, ["write-tree"], token, edit.TemporaryIndex);
            var messageFile = Path.Combine(state.GitDirectory, "todograph-message-" + Guid.NewGuid().ToString("N"));
            try
            {
                await File.WriteAllTextAsync(messageFile, request.Message.Trim() + "\n", new UTF8Encoding(false), token);
                return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, async ct =>
                {
                    // Native hooks and signing settings are respected, never silently bypassed.
                    // They run against the prepared index; no `add -A`, --amend, --allow-empty or push.
                    await PluginGit.Required(state.Directory, ["commit", "--file", messageFile, "--cleanup=strip"], ct, edit.TemporaryIndex);
                    var head = await PluginGit.Required(state.Directory, ["rev-parse", "HEAD"], ct);
                    var tree = await PluginGit.Required(state.Directory, ["rev-parse", "HEAD^{tree}"], ct);
                    var parents = (await PluginGit.Required(state.Directory, ["show", "-s", "--format=%P", "HEAD"], ct)).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var branch = await PluginGit.Run(state.Directory, ["symbolic-ref", "--quiet", "HEAD"], ct);
                    if (head == state.Head || tree != expectedTree || (state.Head is null ? parents.Length != 0 : parents.Length != 1 || parents[0] != state.Head) || (branch.Code == 0 ? branch.Output.Trim() : null) != state.Branch)
                        throw new InvalidOperationException("Коммит/его дерево или родитель отличаются от подтверждённого snapshot (возможно, hooks/параллельный Git). Проверьте HEAD вручную; повтор запрещён.");
                    edit.Install(); return new CommitOutcome(state.Directory, head, tree, true, false);
                }, token, CommitJson.Options), CommitJson.Options);
            }
            finally { if (File.Exists(messageFile)) File.Delete(messageFile); }
        });
    }
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record Suggest(Guid RequestId, string Directory, string ExpectedToken, string Model, string? Variant);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)] public sealed record Commit(Guid RequestId, string Directory, string ExpectedToken, string Message);
