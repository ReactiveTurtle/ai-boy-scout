using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;

namespace TodoGraph.GitCommitPlugin;

// Read-only estimate. Tracking refs are not proof of the current server state;
// the existing explicit network preview remains the only publication authority.
internal static class LocalPushCounts
{
    internal static void Map(IEndpointRouteBuilder endpoints) => endpoints.MapGet("/projects/{projectId:guid}/push-local-counts", async (
        Guid projectId, string directory, string? remote, [FromServices] IPluginProjectContext projects, [FromServices] IGitWorktreeSummaryReader summaries, CancellationToken token) =>
    {
        var state = await PluginGit.Observe(projects, summaries, projectId, directory, token);
        var remotes = (await PluginGit.Required(state.Directory, ["remote"], token)).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        remote = string.IsNullOrEmpty(remote) ? remotes.Contains("origin", StringComparer.Ordinal) ? "origin" : remotes.Length == 1 ? remotes[0] : null : remote;
        IResult Unavailable(string reason) => CommitJson.Result(new LocalCount(remote, state.Head, null, reason));
        if (remote is null) return Unavailable(remotes.Length == 0 ? "В репозитории нет remote. Настройте его в Git и обновите данные." : "Выберите remote в панели Push.");
        if (!remotes.Contains(remote, StringComparer.Ordinal) || remote.StartsWith('-')) throw new ArgumentException("Выберите существующий remote.");
        if (state.Branch is null || state.Head is null) return Unavailable("Нужна локальная ветка с коммитом.");
        if (await PluginGit.Required(state.Directory, ["rev-parse", "--is-shallow-repository"], token) != "false")
            return Unavailable("Локальная история неполная. Сначала получите полную историю через Git.");
        var config = await PluginGit.Required(state.Directory, ["config", "--null", "--list", "--show-origin"], token);
        var fetchUrls = await PluginGit.Required(state.Directory, ["remote", "get-url", "--all", remote], token);
        var pushUrls = await PluginGit.Required(state.Directory, ["remote", "get-url", "--push", "--all", remote], token);
        if (fetchUrls.Contains('\n') || pushUrls.Contains('\n') || fetchUrls != pushUrls)
            return Unavailable("Назначения fetch и push различаются или неоднозначны. Используйте точную проверку коммитов и назначения.");

        Task<string> Refs() => PluginGit.Required(state.Directory, ["for-each-ref", "--format=%(refname)%00%(objectname)%00%(symref)", "refs/remotes/"], token);
        var refs = await Refs(); var prefix = "refs/remotes/" + remote + "/";
        var tips = refs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(row => row.TrimEnd('\r').Split('\0'))
            .Where(parts => parts.Length == 3 && parts[0].StartsWith(prefix, StringComparison.Ordinal) && parts[2].Length == 0).ToArray();
        if (tips.Length == 0) return Unavailable("Нет локальных данных этого remote. Выполните fetch в Git или точную проверку коммитов и назначения.");
        var target = tips.FirstOrDefault(parts => parts[0] == prefix + state.Branch["refs/heads/".Length..]);
        // Match preview semantics: an existing target compares with that branch;
        // a new target excludes history already published on this destination.
        var excluded = target is null ? tips.Select(parts => parts[1]).Distinct(StringComparer.Ordinal).ToArray() : [target[1]];
        var count = await PluginGit.Required(state.Directory, ["--no-replace-objects", "rev-list", "--count", state.Head, "--not", .. excluded], token);
        if (!long.TryParse(count, out var commits)) throw new InvalidOperationException("Git не подтвердил число коммитов к push.");
        var latest = await PluginGit.Observe(projects, summaries, projectId, directory, token);
        if (latest.Head != state.Head || latest.Branch != state.Branch || refs != await Refs() ||
            config != await PluginGit.Required(state.Directory, ["config", "--null", "--list", "--show-origin"], token))
            throw new InvalidOperationException("Ветка или данные remote изменились. Обновите счётчик.");
        return CommitJson.Result(new LocalCount(remote, state.Head, commits, null));
    });
}

internal sealed record LocalCount(string? Remote, string? Head, long? Commits, string? Unavailable);
