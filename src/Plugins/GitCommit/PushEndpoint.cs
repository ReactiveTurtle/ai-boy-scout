using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using Microsoft.AspNetCore.Mvc;
using System.Text.Json.Nodes;

namespace TodoGraph.GitCommitPlugin;

// Human-only action, independent of the local commit and its message-authoring agent.
internal static class PushEndpoint
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/projects/{projectId:guid}/push-counts", async (Guid projectId, string directory, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, [FromServices] IGitParentMetadataReader parents, CancellationToken token) =>
        {
            var root = await projects.RepositoryAsync(projectId, token);
            var parent = await parents.ReadAsync(root, directory, token);
            if (parent.State != "Ready" || parent.ParentRef is null || parent.ParentTip is null || parent.HeadCommit is null)
                return CommitJson.Result(new ParentCounts(parent.ParentRef, null, null, parent.Message ?? "Родительская ветка не определена. Upstream и main не подставляются."));
            var state = await PluginGit.Observe(projects, summaries, projectId, directory, token);
            if (state.Head != parent.HeadCommit) throw new InvalidOperationException("HEAD изменился во время чтения счётчиков. Обновите данные.");
            var values = (await PluginGit.Required(state.Directory, ["--no-replace-objects", "rev-list", "--left-right", "--count", parent.ParentTip + "..." + parent.HeadCommit], token)).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (values.Length != 2 || !long.TryParse(values[0], out var parentCommits) || !long.TryParse(values[1], out var branchCommits)) throw new InvalidOperationException("Git не подтвердил число коммитов.");
            var latest = await PluginGit.Observe(projects, summaries, projectId, directory, token);
            if (latest.Head != state.Head || latest.Branch != state.Branch || await PluginGit.Required(state.Directory, ["rev-parse", "--verify", parent.ParentRef], token) != parent.ParentTip)
                throw new InvalidOperationException("Ветка или родитель изменились во время чтения счётчиков. Обновите данные.");
            return CommitJson.Result(new ParentCounts(parent.ParentRef, parentCommits, branchCommits, null));
        });
        endpoints.MapGet("/projects/{projectId:guid}/push-options", async (Guid projectId, string directory, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, CancellationToken token) =>
        {
            var state = await PluginGit.Observe(projects, summaries, projectId, directory, token);
            var remotes = await Remotes(state.Directory, token);
            return CommitJson.Result(new PushOptions(state.Branch, state.Head, remotes, state.Branch is null || state.Head is null ? "Push требует локальную ветку с коммитом (не detached HEAD)." : remotes.Length == 0 ? "В репозитории нет remote. Настройте его в Git и обновите список." : null));
        });
        endpoints.MapGet("/projects/{projectId:guid}/push-preview", async (Guid projectId, string directory, string remote, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, CancellationToken token) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(2));
            return CommitJson.Result(await Preview(projectId, directory, remote, projects, summaries, deadline.Token));
        });
        endpoints.MapPost("/projects/{projectId:guid}/push", async (Guid projectId, [FromBody] Push request, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, CancellationToken token) =>
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(3)); token = deadline.Token;
            var root = await projects.RepositoryAsync(projectId, token);
            var common = await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token);
            using var lease = PluginGit.Lease(common);
            var data = PluginGit.DataDirectory(common, "git-commit/" + projectId.ToString("N"));
            if (MutationJournal.Read(data, request.RequestId) is not null)
                return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, _ => throw new InvalidOperationException(), token, CommitJson.Options), CommitJson.Options);
            if (!request.Confirmed) throw new ArgumentException("Подтвердите назначение и конкретные коммиты перед push.");
            await projects.DemandIdleAsync(projectId, request.Directory, token);
            var preview = await Preview(projectId, request.Directory, request.Remote, projects, summaries, token);
            if (preview.Token != request.ExpectedToken) throw new InvalidOperationException("Ветка, remote или коммиты изменились. Перечитайте и подтвердите новый состав push.");
            if (preview.Commits.Length == 0 && preview.RemoteHead is not null) throw new InvalidOperationException("Нет коммитов для отправки.");
            return MutationJournal.Result(await MutationJournal.Execute(data, request.RequestId, request, async ct =>
            {
                // Explicit refspec overrides remote defaults; --no-mirror also overrides
                // remote.<name>.mirror while the name preserves Git's exact push URL resolution.
                // Explicit SHA pins the approved commit even if local HEAD moves during network IO.
                // Never --force/--force-with-lease, -u, --all, --tags or --no-verify.
                await PluginGit.Required(preview.Directory, ["--no-replace-objects", "-c", "push.followTags=false", "-c", "push.autoSetupRemote=false", "-c", "remote." + preview.Remote + ".mirror=false", "push", "--porcelain", "--no-mirror", "--no-force", "--no-follow-tags", "--recurse-submodules=no", "--", preview.Remote, preview.Head + ":" + preview.Branch], ct);
                var remoteHead = await RemoteHead(preview.Directory, preview.Url, preview.Branch, ct);
                if (remoteHead != preview.Head) throw new InvalidOperationException("Remote HEAD после push не совпадает с подтверждённым коммитом. Проверьте исход вручную.");
                return new PushOutcome(preview.Directory, preview.Remote, preview.Url, preview.Branch, preview.Head, true, false, preview.Commits.Length);
            }, token, CommitJson.Options), CommitJson.Options);
        });
    }

    private static async Task<string[]> Remotes(string directory, CancellationToken token) =>
        (await PluginGit.Required(directory, ["remote"], token)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static async Task<PushPreview> Preview(Guid projectId, string directory, string remote, IPluginProjectContext projects, IGitWorktreeSummaryReader summaries, CancellationToken token)
    {
        var state = await PluginGit.Observe(projects, summaries, projectId, directory, token);
        if (state.Branch is null || state.Head is null) throw new InvalidOperationException("Выберите локальную ветку с коммитом; detached/unborn HEAD не отправляется.");
        var config = await PluginGit.Required(state.Directory, ["config", "--null", "--list", "--show-origin"], token);
        var remotes = await Remotes(state.Directory, token);
        if (!remotes.Contains(remote, StringComparer.Ordinal) || remote.StartsWith('-')) throw new ArgumentException("Выберите существующий remote.");
        var urls = (await PluginGit.Required(state.Directory, ["remote", "get-url", "--push", "--all", remote], token)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (urls.Length != 1) throw new InvalidOperationException("Нужен remote с единственным push URL; несколько назначений не отправляются.");
        var url = urls[0];
        if (url.StartsWith('-') || remotes.Contains(url, StringComparer.Ordinal)) throw new InvalidOperationException("Неоднозначный push URL. Настройте явный адрес remote.");
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https") && !string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidOperationException("Push URL содержит credentials. Используйте Git credential helper вместо пароля/токена в URL.");
        // The read of the push URL must not rewrite it again to a different destination.
        // Actual push uses the configured remote, so pushInsteadOf is resolved only once.
        if (await PluginGit.Required(state.Directory, ["ls-remote", "--get-url", "--", url], token) != url)
            throw new InvalidOperationException("Git повторно переписывает push URL. Настройте однозначный конечный адрес remote и повторите проверку.");
        var remoteHead = await RemoteHead(state.Directory, url, state.Branch, token);
        if (remoteHead is not null)
        {
            var ancestor = await PluginGit.Run(state.Directory, ["--no-replace-objects", "merge-base", "--is-ancestor", remoteHead, state.Head], token);
            if (ancestor.Code != 0) throw new InvalidOperationException("Remote-ветка опережает/разошлась либо её история отсутствует локально. Выполните fetch и разберите историю отдельно. Force push недоступен.");
        }
        // A missing target ref does not mean an empty server. Only exclude tips
        // advertised by this exact push destination, never stale tracking refs.
        string[] publishedRefs = [], publishedCommits = [];
        if (remoteHead is null)
        {
            publishedRefs = (await PluginGit.Required(state.Directory, ["ls-remote", "--refs", "--heads", "--tags", "--", url], token))
                .Split('\n', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToArray();
            var known = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in publishedRefs)
            {
                var parts = row.TrimEnd('\r').Split('\t');
                if (parts.Length != 2 || parts[0].Length is not (40 or 64) || parts[0].Any(c => !Uri.IsHexDigit(c)) ||
                    !(parts[1].StartsWith("refs/heads/", StringComparison.Ordinal) || parts[1].StartsWith("refs/tags/", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Remote не подтвердил опубликованную историю. Повторите проверку.");
                if (parts[1] == state.Branch) throw new InvalidOperationException("Remote-ветка появилась во время проверки. Перечитайте состав push.");
                // Unknown objects are not fetched and cannot justify excluding history.
                var commit = await PluginGit.Run(state.Directory, ["--no-replace-objects", "rev-parse", "--verify", "--quiet", parts[0] + "^{commit}"], token);
                if (commit.Code == 0) known.Add(commit.Output.Trim());
            }
            publishedCommits = known.Order(StringComparer.Ordinal).ToArray();
        }
        var revisions = remoteHead is null ? new[] { state.Head, "--not" }.Concat(publishedCommits).ToArray() : [remoteHead + ".." + state.Head];
        var hashes = (await PluginGit.Required(state.Directory, ["--no-replace-objects", "rev-list", "--max-count=201", "--reverse", .. revisions], token)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (hashes.Length > 200) throw new InvalidOperationException("Push включает больше 200 коммитов. Проверьте и отправьте такую историю отдельно через Git.");
        var commits = new List<PushCommit>();
        foreach (var hash in hashes) commits.Add(new(hash, await PluginGit.Required(state.Directory, ["--no-replace-objects", "show", "-s", "--format=%s", hash], token)));
        var latest = await PluginGit.Observe(projects, summaries, projectId, state.Directory, token);
        if (latest.Head != state.Head || latest.Branch != state.Branch || config != await PluginGit.Required(state.Directory, ["config", "--null", "--list", "--show-origin"], token))
            throw new InvalidOperationException("Git изменился во время подготовки. Обновите preview.");
        var fingerprint = PluginGit.Digest(new JsonObject { ["Directory"] = state.Directory, ["Head"] = state.Head, ["Branch"] = state.Branch,
            ["remote"] = remote, ["url"] = url, ["remoteHead"] = remoteHead, ["config"] = config,
            ["publishedRefs"] = JsonSerializer.SerializeToNode(publishedRefs), ["publishedCommits"] = JsonSerializer.SerializeToNode(publishedCommits), ["hashes"] = JsonSerializer.SerializeToNode(hashes) }.ToJsonString());
        return new(state.Directory, remote, url, state.Branch, state.Head, remoteHead, commits.ToArray(), fingerprint);
    }

    private static async Task<string?> RemoteHead(string directory, string url, string branch, CancellationToken token)
    {
        var output = await PluginGit.Required(directory, ["ls-remote", "--refs", "--", url, branch], token);
        if (string.IsNullOrWhiteSpace(output)) return null;
        var rows = output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var parts = rows.Single().TrimEnd('\r').Split('\t');
        if (parts.Length != 2 || parts[1] != branch || parts[0].Length is not (40 or 64) || parts[0].Any(c => !Uri.IsHexDigit(c)))
            throw new InvalidOperationException("Remote не подтвердил точный ref ветки.");
        return parts[0];
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record Push(Guid RequestId, string Directory, string Remote, string ExpectedToken, bool Confirmed);
internal sealed record PushCommit(string Head, string Subject);
internal sealed record PushPreview(string Directory, string Remote, string Url, string Branch, string Head, string? RemoteHead, PushCommit[] Commits, string Token);
internal sealed record ParentCounts(string? ParentRef, long? ParentCommits, long? BranchCommits, string? Unavailable);
