using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using TodoGraph.PluginSupport;

namespace TodoGraph.SafeRebase;

public sealed record ControlInput(Guid RequestId, int ExpectedRevision, string Action);
public sealed record CheckReport(Guid RequestId, int ExpectedRevision, string Text);
public sealed class RebasePlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<OperationStore>(); services.AddScoped<SafeRebaseScript>(); services.AddScoped<RebaseWorkflow>();
        services.AddScoped<IPluginAssignmentGuard, RebaseAssignmentGuard>();
        services.AddHostedService<RebaseWorker>();
    }
    internal static string[] Missing(IServiceProvider services) => new[]
    {
        (typeof(IPluginProjectContext), "IPluginProjectContext"), (typeof(IGitWorktreeSummaryReader), "IGitWorktreeSummaryReader"),
        (typeof(IPluginProjectScope), "IPluginProjectScope"), (typeof(IPluginProjectSettings), "IPluginProjectSettings"),
        (typeof(IChatSessions), "SessionManagement.IChatSessions"), (typeof(IReadOnlyChatRuns), "SessionManagement.IReadOnlyChatRuns"),
        (typeof(IPluginApprovedAssignments), "IPluginApprovedAssignments")
    }.Where(x => services.GetService(x.Item1) is null).Select(x => x.Item2).ToArray();
    private static IResult Reply(JsonObject value, int status = 200) => Results.Text(value.ToJsonString(OperationStore.Json), "application/json", statusCode: status);
    private static IResult Conflict(string error) => Reply(new JsonObject { ["error"] = error }, 409);
    private static IResult Receipt(Guid request, JsonObject result) => Reply(new JsonObject
        { ["requestId"] = request, ["state"] = "Completed", ["result"] = result });
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        RebaseInbox.Map(endpoints);
        endpoints.MapGet("/checks", () => Results.Json(SourceChecks.Run(), RebaseJson.Default.SourceCheckResult));
        endpoints.MapGet("/projects/{projectId:guid}/capabilities", (Guid projectId, [FromServices] IServiceProvider services) =>
            Reply(new JsonObject { ["projectId"] = projectId, ["missing"] = JsonSerializer.SerializeToNode(Missing(services), RebaseJson.Default.StringArray),
                ["installedCheckOnly"] = true, ["gitExecuted"] = false }));
        endpoints.MapGet("/projects/{projectId:guid}/operations", async (Guid projectId, string directory, [FromServices] IServiceProvider services, CancellationToken ct) =>
        {
            if (Missing(services) is { Length: > 0 } missing) return Unavailable(missing);
            var workflow = services.GetRequiredService<RebaseWorkflow>(); await workflow.Enabled(projectId, ct);
            var normalized = PluginGit.Address(directory);
            var items = services.GetRequiredService<OperationStore>().Read().Where(x => x.ProjectId == projectId && PluginGit.Same(x.Input.Directory, normalized)).OrderByDescending(x => x.CreatedAt).ToArray();
            return Reply(new JsonObject { ["items"] = JsonSerializer.SerializeToNode(items, RebaseJson.Default.RebaseOperationArray) });
        });
        endpoints.MapPost("/projects/{projectId:guid}/plan", async (Guid projectId, HttpContext http, [FromServices] IServiceProvider services, CancellationToken ct) =>
        {
            if (Missing(services) is { Length: > 0 } missing) return Unavailable(missing);
            var input = await http.Request.ReadFromJsonAsync(RebaseJson.Default.PlanInput, ct) ?? throw new BadHttpRequestException("Нужен запрос плана.");
            var workflow = services.GetRequiredService<RebaseWorkflow>(); await workflow.Enabled(projectId, ct);
            await workflow.Boundary(new(input.RequestId, projectId, input, "Queued", DateTimeOffset.UtcNow), ct);
            var op = workflow.Enqueue(projectId, input);
            return Receipt(input.RequestId, new JsonObject { ["operationId"] = op.Id, ["queued"] = true });
        });
        endpoints.MapPost("/projects/{projectId:guid}/operations/{id:guid}/confirm", async (Guid projectId, Guid id, HttpContext http, [FromServices] IServiceProvider services, CancellationToken ct) =>
        {
            if (Missing(services) is { Length: > 0 } missing) return Unavailable(missing);
            var input = await http.Request.ReadFromJsonAsync(RebaseJson.Default.Confirmation, ct) ?? throw new BadHttpRequestException("Нужно подтверждение.");
            var op = await services.GetRequiredService<RebaseWorkflow>().Confirm(projectId, id, input, ct);
            return Receipt(input.RequestId, new JsonObject { ["operationId"] = op.Id, ["state"] = op.State });
        });
        endpoints.MapPost("/projects/{projectId:guid}/operations/{id:guid}/control", async (Guid projectId, Guid id, HttpContext http, [FromServices] IServiceProvider services, CancellationToken ct) =>
        {
            if (Missing(services) is { Length: > 0 } missing) return Unavailable(missing);
            var input = await http.Request.ReadFromJsonAsync(RebaseJson.Default.ControlInput, ct) ?? throw new BadHttpRequestException("Нужно действие.");
            var store = services.GetRequiredService<OperationStore>(); var workflow = services.GetRequiredService<RebaseWorkflow>();
            await workflow.Enabled(projectId, ct); using var lease = store.Lease(id); var op = store.Get(projectId, id);
            if (op.ReceivedControl is { } prior)
            {
                if (prior != input) return Conflict("Отмена уже связана с другим исходным RequestId/payload.");
                return Receipt(input.RequestId, new JsonObject { ["operationId"] = id, ["cancelled"] = true });
            }
            if (input.RequestId == Guid.Empty || op.Revision != input.ExpectedRevision || input.Action != "cancel" || op.State is not ("Queued" or "Planned" or "Question"))
                return Conflict("Отмена допустима только до Git/активного input по актуальной версии. Во время исполнения используйте адресный запрос AInbox; она не выполняет abort.");
            store.Save(op with { State = "Cancelled", ReceivedControl = input, Message = "Отменено до Git-действий. Сохранённые сессии и история не удалены." });
            return Receipt(input.RequestId, new JsonObject { ["operationId"] = id, ["cancelled"] = true });
        });
        endpoints.MapPost("/projects/{projectId:guid}/operations/{id:guid}/checks-report", async (Guid projectId, Guid id, HttpContext http, [FromServices] IServiceProvider services, CancellationToken ct) =>
        {
            if (Missing(services) is { Length: > 0 } missing) return Unavailable(missing);
            var input = await http.Request.ReadFromJsonAsync(RebaseJson.Default.CheckReport, ct) ?? throw new BadHttpRequestException("Нужен отчёт.");
            var store = services.GetRequiredService<OperationStore>(); var workflow = services.GetRequiredService<RebaseWorkflow>(); await workflow.Enabled(projectId, ct);
            using var lease = store.Lease(id); var op = store.Get(projectId, id);
            if (op.ReceivedReport is { } prior)
            {
                if (prior != input) return Conflict("Отчёт уже связан с другим исходным RequestId/payload.");
                return Receipt(input.RequestId, new JsonObject { ["operationId"] = id, ["humanReported"] = true, ["pushed"] = false });
            }
            await workflow.Boundary(op, ct);
            if (input.RequestId == Guid.Empty || op.Revision != input.ExpectedRevision || op.State != "ReviewRequired" || string.IsNullOrWhiteSpace(input.Text) || input.Text.Length > 8000)
                return Conflict("Нужны актуальная версия и фактический отчёт проверок до 8000 символов. Это запись человека, не автоматический тест.");
            var actual = await SafeRebaseScript.FinalEvidence(op, ct);
            if (actual.Head != op.FinalHead) return Conflict("HEAD изменился после rebase. Отчёт не применён к другому результату.");
            store.Save(op with { State = "Completed", ReceivedReport = input, Message = "Отчёт человека (не автоматически проверенный тест):\n" + input.Text });
            return Receipt(input.RequestId, new JsonObject { ["operationId"] = id, ["humanReported"] = true, ["pushed"] = false });
        });
    }
    private static IResult Unavailable(string[] missing) => Reply(new JsonObject { ["code"] = "SafeRebaseHostCapabilitiesMissing",
        ["missing"] = JsonSerializer.SerializeToNode(missing, RebaseJson.Default.StringArray),
        ["error"] = "Не хватает host-контрактов. Обновите/подключите совместимый host через штатный путь; прямого provider/shell/DB fallback нет. Git и ИИ не запущены." }, 503);
}

internal sealed class RebaseWorker(OperationStore store, IServiceScopeFactory scopes, ILogger<RebaseWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await using var probe = scopes.CreateAsyncScope();
                    if (RebasePlugin.Missing(probe.ServiceProvider).Length != 0) continue;
                    foreach (var item in store.Read().Where(x => !OperationStore.Terminal(x.State) && x.State is not ("Planned" or "ReviewRequired")))
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken); budget.CancelAfter(TimeSpan.FromMinutes(7));
                        await scope.ServiceProvider.GetRequiredService<RebaseWorkflow>().Tick(item.ProjectId, item.Id, budget.Token);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception error) { logger.LogError(error, "Safe rebase worker stopped this tick; no unknown Git operation is replayed"); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
    }
}

internal static class SourceChecks
{
    public static SourceCheckResult Run()
    {
        var checks = new List<string>();
        void Check(string name, bool value) { if (!value) throw new InvalidOperationException("Safety check failed: " + name); checks.Add(name); }
        void Reject(string name, Action action) { try { action(); } catch (Exception error) when (error is InvalidOperationException or JsonException) { checks.Add(name); return; } throw new InvalidOperationException("Expected rejection: " + name); }
        Check("full SHA only", SafeRebaseScript.Sha(new string('a', 40)) && SafeRebaseScript.Sha(new string('b', 64)) && !SafeRebaseScript.Sha("HEAD") && !SafeRebaseScript.Sha("--exec=bad"));
        foreach (var path in new[] { "../secret", ".git/config", "a/../../b", "C:/outside", "a\\b", "a\nb" }) Reject("reject path " + path, () => SafeRebaseScript.SafePath(path));
        SafeRebaseScript.SafePath("src/длинное имя.cs"); checks.Add("literal unicode path");
        var snapshot = new RebaseSnapshot("/fixture", "/fixture/.git", "/fixture/.git", new string('a', 40), "refs/heads/feature", "\0", "", [new("refs/heads/base", new string('b', 40))], "", "", "", [], "token");
        var valid = JsonSerializer.Serialize(new RebasePlan("refs/heads/base", new string('b', 40), new string('c', 40), "proven old parent"), RebaseJson.Default.RebasePlan);
        Check("pinned observed base accepted", SafeRebaseScript.ParsePlan(valid, snapshot).BaseRef == "refs/heads/base");
        Reject("unknown ref", () => SafeRebaseScript.ParsePlan(valid.Replace("refs/heads/base", "refs/heads/missing"), snapshot));
        Reject("unobserved SHA", () => SafeRebaseScript.ParsePlan(valid.Replace(new string('b', 40), new string('d', 40)), snapshot));
        Reject("model command rejected", () => SafeRebaseScript.ParsePlan(valid[..^1] + ",\"command\":\"git reset --hard\"}", snapshot));
        Reject("duplicate field rejected", () => SafeRebaseScript.ParsePlan(valid[..^1] + ",\"reason\":\"replacement\"}", snapshot));
        Check("NUL paths remain distinct", SafeRebaseScript.Paths("a b\0c\0").SequenceEqual(new[] { "a b", "c" }));
        Check("uncertainty remains nonterminal", !OperationStore.Terminal("Unknown") && !OperationStore.Terminal("Waiting") && !OperationStore.Terminal("ReviewRequired"));
        Check("ignored file and directory collisions", SafeRebaseScript.PathsCollide("build/file", "build") && SafeRebaseScript.PathsCollide("build", "build/file") && !SafeRebaseScript.PathsCollide("builder", "build"));
        SafeRebaseScript.TextConflict("строка\r\n\tvalue\n"); checks.Add("UTF8 text accepted");
        Reject("binary conflict rejected", () => SafeRebaseScript.TextConflict("text\0binary"));
        var turn = new ConflictTurn(Guid.NewGuid(), new string('a', 40), ["a.cs"], "outside", null, AssignmentId: 7);
        var report = new JsonObject { ["id"] = 7L, ["requestId"] = turn.RequestId, ["status"] = "Completed",
            ["result"] = new JsonObject { ["outcome"] = "Completed", ["summary"] = "resolved", ["evidence"] = "read both sides" } };
        Check("addressed executor report required", RebaseWorkflow.AssignmentEvidence(report, turn).Summary == "resolved");
        report["result"]!["outcome"] = "Blocked";
        Reject("completed assignment with blocked report rejected", () => RebaseWorkflow.AssignmentEvidence(report, turn));
        report["result"] = null;
        Reject("missing executor report rejected", () => RebaseWorkflow.AssignmentEvidence(report, turn));
        var reply = new InboxReplyInput(Guid.NewGuid(), 1, 23, "choice", "defer");
        var op = new RebaseOperation(Guid.NewGuid(), Guid.NewGuid(), new(Guid.NewGuid(), "/fixture", "plan", "fixture/model", null), "Cancelled", DateTimeOffset.UtcNow,
            ReceivedControl: new(Guid.NewGuid(), 1, "cancel"), InboxReplies: [new(reply)]);
        var restored = JsonSerializer.Deserialize(JsonSerializer.Serialize(new List<RebaseOperation> { op }, RebaseJson.Default.ListRebaseOperation), RebaseJson.Default.ListRebaseOperation)![0];
        Check("control and inbox intents survive journal roundtrip", restored.ReceivedControl == op.ReceivedControl && restored.InboxReplies![0].Input == reply);
        var planning = JsonSerializer.Serialize(new PlanningContext("request", null, snapshot), RebaseJson.Default.PlanningContext);
        Check("planning uses generation local metadata", planning.Contains("\"request\":\"request\"", StringComparison.Ordinal));
        return new("Passed", checks.ToArray(), "pure validation only", false, false);
    }
}
