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

namespace TodoGraph.GitWorktreesPlugin;

internal static class AiWorktreeCreation
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { TypeInfoResolver = WorktreeJsonContext.Default };
    internal sealed record Branch(string Reference, string Commit);
    internal sealed record Rule(string Path, string? Text);
    internal sealed record Snapshot(Branch[] Refs, string Worktrees, Rule[] ProjectRules);
    internal sealed record Turn(string Role, string Text);

    public static void Map(IEndpointRouteBuilder endpoints) => endpoints.MapPost("/projects/{projectId:guid}/create-ai",
        async (Guid projectId, [FromBody] CreateWithAi request, [FromServices] IPluginProjectContext projects, [FromServices] IPluginProjectSettings settings,
             [FromServices] IPluginWorktreePlanningAgent ai, [FromServices] IGitWorkspaceCreator creator, [FromServices] CreationAdmission admission, CancellationToken token) =>
    { using var slot = admission.TryEnter() ?? throw new InvalidOperationException("Другое создание с ИИ уже выполняется. Дождитесь результата исходной операции.");
      return MutationJournal.Result(await Execute(projectId, request, projects, settings, ai, creator, token), WorktreeJson.Options); });

    internal static async Task<PluginReceipt> Execute(Guid projectId, CreateWithAi request, IPluginProjectContext projects, IPluginProjectSettings settings,
        IPluginWorktreePlanningAgent ai, IGitWorkspaceCreator creator, CancellationToken token, Func<CancellationToken, Task>? beforeCreate = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token); deadline.CancelAfter(TimeSpan.FromMinutes(7)); token = deadline.Token;
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 8000 ||
            string.IsNullOrWhiteSpace(request.Model)) throw new ArgumentException("Нужны RequestId, выбранная модель и описание/ответ от 1 до 8000 символов.");
        var root = PluginGit.Address(await projects.RepositoryAsync(projectId, token)); PluginGit.DemandPlain(root);
        var common = PluginGit.Address(await PluginGit.Required(root, ["rev-parse", "--path-format=absolute", "--git-common-dir"], token));
        var data = PluginGit.DataDirectory(common, "git-worktrees/" + projectId.ToString("N"));
        PluginGit.DemandPlain(data);
        // Historical replay is checked before recapturing refs or acquiring an in-flight mutation lease.
        if (MutationJournal.Read(data, request.RequestId) is not null)
            return await CreationRecovery.Resolve(await MutationJournal.Execute(data, request.RequestId, request, _ => throw new InvalidOperationException(), token, WorktreeJson.Options), root, projectId, creator, token);
        using var lease = PluginGit.Lease(common);
        var history = ReadHistory(data, request);
        history.Add(new("user", request.Description.Trim()));
        var snapshot = await Capture(root, token);
        if (snapshot.Refs.Length == 0) throw new ArgumentException("Нет доступных веток с commit. Сначала подготовьте базу репозитория.");
        var context = new JsonObject { ["canonicalCheckout"] = root, ["refs"] = WorktreeJson.Node(snapshot.Refs), ["worktrees"] = snapshot.Worktrees,
            ["projectRules"] = WorktreeJson.Node(snapshot.ProjectRules), ["conversation"] = WorktreeJson.Node(history), ["refsAreLocalObservations"] = true }.ToJsonString(Json);
        if (Encoding.UTF8.GetByteCount(context) > 131072) throw new ArgumentException("Контекст проекта больше 128 КиБ; он не обрезан. ИИ не запущен, используйте ручную форму.");
        return await MutationJournal.Execute(data, request.RequestId, request, async ct =>
        {
            // One explicit reply consumes one question. Another RequestId cannot fork it after a timeout/reload.
            if (request.PreviousRequestId is { } previous)
            {
                await using var claim = new FileStream(ClaimPath(data, previous), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                await claim.WriteAsync(Encoding.UTF8.GetBytes(request.RequestId.ToString("D")), ct);
                await claim.FlushAsync(ct); claim.Flush(true);
            }
            var aiData = PluginGit.DataDirectory(common, "git-worktrees-ai/" + projectId.ToString("N")); PluginGit.DemandPlain(aiData);
            JsonElement plan;
            try
            {
                var answer = await ai.PlanAsync(request.RequestId, root, request.Model, request.Variant, context, aiData, ct);
                using var parsed = JsonDocument.Parse(answer); plan = parsed.RootElement.Clone();
                if (plan.ValueKind != JsonValueKind.Object) throw new ArgumentException("ИИ не вернул объект плана.");
                var kind = Text(plan, "kind", 20);
                if (kind == "question")
                {
                    Fields(plan, "kind", "question"); var question = Text(plan, "question", 4000);
                    history.Add(new("assistant", question));
                    return new JsonObject { ["kind"] = "Question", ["question"] = question, ["history"] = WorktreeJson.Node(history), ["model"] = request.Model, ["variant"] = request.Variant };
                }
                if (kind != "create") throw new ArgumentException("ИИ не вернул план создания или уточняющий вопрос.");
                Fields(plan, "kind", "baseRef", "startCommit", "branch", "directoryName", "reason");
                var reference = Text(plan, "baseRef", 1024); var start = Text(plan, "startCommit", 64);
                if (!snapshot.Refs.Any(item => item.Reference == reference && item.Commit == start))
                    throw new ArgumentException("ИИ выбрал ref/SHA вне переданного списка. Ничего не создавалось.");
                var branch = Text(plan, "branch", 200); var name = Text(plan, "directoryName", 100); _ = Text(plan, "reason", 4000);
                if (branch is "HEAD" || branch.StartsWith('-') || branch.StartsWith("refs/") ||
                    (await PluginGit.Run(root, ["check-ref-format", "refs/heads/" + branch], ct)).Code != 0)
                    throw new ArgumentException("ИИ предложил недопустимое имя новой ветки.");
                if (name != name.Trim() || name.EndsWith('.') || name is "." or ".." || name.Any(c => char.IsControl(c) || "<>:\"/\\|?*".Contains(c)) ||
                    System.Text.RegularExpressions.Regex.IsMatch(name, "^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\\.|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                    throw new ArgumentException("ИИ предложил недопустимое имя папки.");
                if (snapshot.Refs.Any(item => item.Reference == "refs/heads/" + branch)) throw new ArgumentException("Предложенная ИИ ветка уже существует.");
                if (!PluginGit.Same(await projects.RepositoryAsync(projectId, ct), root) ||
                    JsonSerializer.Serialize(snapshot, Json) != JsonSerializer.Serialize(await Capture(root, ct), Json))
                    throw new ArgumentException("Git или правила проекта изменились, пока ИИ отвечал. Ничего не создавалось; запустите новый запрос.");
                if ((await settings.DisabledAsync(projectId, ct)).Contains("git-worktrees")) throw new ArgumentException("Плагин выключен для проекта. Ничего не создавалось.");
            }
            catch (Exception error) when (error is PluginTextFailureException or JsonException or ArgumentException)
            { return new JsonObject { ["kind"] = "Failed", ["error"] = error.Message, ["gitStarted"] = false }; }

            // From here failures are uncertain, never labelled safe-to-retry: the creator owns native Git intent/evidence.
            if (beforeCreate is not null) await beforeCreate(ct);
            var created = await creator.CreateAsync(root, "todograph:repository:" + projectId.ToString("N"),
                new(request.RequestId, plan.GetProperty("branch").GetString()!, plan.GetProperty("directoryName").GetString()!, plan.GetProperty("startCommit").GetString()!), ct);
            if (created.State != "Completed") throw new InvalidOperationException(created.Message ?? "Создание worktree не подтверждено.");
            return new JsonObject { ["kind"] = "Created", ["directory"] = created.WorktreePath, ["branch"] = created.Branch,
                ["baseRef"] = plan.GetProperty("baseRef").GetString(), ["startCommit"] = plan.GetProperty("startCommit").GetString(),
                ["reason"] = plan.GetProperty("reason").GetString(), ["upstream"] = null, ["localOnly"] = true, ["pushed"] = false };
        }, token, WorktreeJson.Options);
    }

    private static List<Turn> ReadHistory(string data, CreateWithAi request)
    {
        if (request.PreviousRequestId is not { } previous) return [];
        var receipt = MutationJournal.Read(data, previous);
        if (receipt?.State != "Completed" || receipt.Result is not JsonElement result || !result.TryGetProperty("kind", out var kind) || kind.GetString() != "Question")
            throw new ArgumentException("Исходный запрос не содержит подтверждённого уточнения.");
        if (result.GetProperty("model").GetString() != request.Model || result.GetProperty("variant").GetString() != request.Variant)
            throw new ArgumentException("Продолжите уточнение с исходной моделью и режимом.");
        if (File.Exists(ClaimPath(data, previous))) throw new ArgumentException("Ответ на этот вопрос уже отправлен. Проверьте исходный запрос, не создавайте новый.");
        var history = result.GetProperty("history").Deserialize<List<Turn>>(Json) ?? throw new IOException("История уточнения недоступна.");
        if (history.Count >= 16) throw new ArgumentException("Достигнут предел уточнений. Используйте ручную форму или начните с полного описания.");
        return history;
    }

    private static string ClaimPath(string data, Guid id) => Path.Combine(data, id.ToString("N") + ".answered");
    private static string Text(JsonElement plan, string name, int limit) =>
        plan.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text &&
        !string.IsNullOrWhiteSpace(text) && text.Length <= limit && !text.Contains('\0')
            ? text : throw new ArgumentException("Недопустимое поле плана ИИ: " + name);
    private static void Fields(JsonElement plan, params string[] expected)
    {
        var fields = plan.EnumerateObject().Select(item => item.Name).Order().ToArray();
        if (!fields.SequenceEqual(expected.Order())) throw new ArgumentException("Неожиданные/повторные поля в плане ИИ.");
    }
    private static async Task<Snapshot> Capture(string root, CancellationToken token)
    {
        var refs = await PluginGit.Required(root, ["for-each-ref", "--sort=refname", "--format=%(refname)%00%(objectname)", "refs/heads/", "refs/remotes/"], token);
        var branches = refs.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.TrimEnd('\r').Split('\0'))
            .Where(parts => parts.Length == 2 && !parts[0].EndsWith("/HEAD", StringComparison.Ordinal)).Select(parts => new Branch(parts[0], parts[1])).ToArray();
        var worktrees = await PluginGit.Required(root, ["worktree", "list", "--porcelain", "-z"], token);
        var rules = new List<Rule>();
        foreach (var relative in new[] { "AGENTS.md", ".opencode/skills/create-branch/SKILL.md", ".opencode/skills/create-task-worktree/SKILL.md",
                     ".agents/skills/create-branch/SKILL.md", ".agents/skills/create-task-worktree/SKILL.md" })
        {
            var path = Path.Combine(root, relative); PluginGit.DemandPlain(path);
            if (!File.Exists(path)) { rules.Add(new(relative, null)); continue; }
            if (new FileInfo(path).Length > 65536) throw new ArgumentException("Правила проекта больше 64 КиБ: " + relative + ". Они не обрезаны; используйте ручную форму.");
            rules.Add(new(relative, await File.ReadAllTextAsync(path, token)));
        }
        return new(branches, worktrees, rules.ToArray());
    }
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateWithAi(Guid RequestId, string Description, string Model, string? Variant, Guid? PreviousRequestId);
