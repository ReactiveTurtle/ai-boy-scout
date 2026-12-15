using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

internal static class InteractionChecks
{
    public static async Task RunAsync(IServiceProvider services, HttpClient http, Guid projectId, Guid workspaceId, CancellationToken token)
    {
        var root = $"/api/projects/{projectId}/workspaces/{workspaceId}/process-run";
        using (var diagnostics = await http.GetAsync($"/api/projects/{projectId}/workspaces/{workspaceId}/stage-automation", token))
            Check(diagnostics.IsSuccessStatusCode, "Workspace stage automation diagnostics unavailable");
        async Task<ProcessRunDto> Read()
        { await using var scope = services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().GetAsync(projectId, workspaceId, token))!; }
        async Task Seed(bool manual)
        {
            await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var workspace = await db.RepositoryWorkspaces.SingleAsync(x => x.Id == workspaceId, token);
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var current = (await runs.GetForWorkContextAsync(workspaceId, token))!;
            workspace.RestoreProcessRun(current);
            var definition = TodoGraph.Domain.Processes.Process.Create(manual ? "Workspace manual routing" : "Workspace form", "Use actual approval");
            definition.SetOpenCodeProfile("fixture/workspace", "No real model in interaction fixture", null);
            var block = definition.Blocks[0];
            var workflow = manual
                ? new ProcessStageWorkflow([new("finish", "Завершить", null) { Condition = "Человек проверил результат", RequiresApproval = true }], [],
                    [new("approve", "Одобрить", true) { ApprovalTransitionId = "finish" }], null, StageRouting.Conditions, StageRouteSelection.Manual)
                : new ProcessStageWorkflow([new("finish", "Завершить", null, true)], [new("name", "Имя", StageInputKind.Text, true)], [new("approve", "Одобрить", true)], true);
            block.ConfigureStageBehavior(block.Stages[0].Id, manual ? null : "Approval received", workflow);
            await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, token);
            workspace.ChangeProcess(definition.CaptureSnapshot()); var run = workspace.CurrentProcessRun!;
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_interaction_" + run.Id.ToString("N"), "http://127.0.0.1/chat/fixture");
            workspace.CompleteCurrentProcessStage(new(null, null, manual ? null : "Укажите имя и одобрите текущий документ", "Работа сохранена", null)
            { Artifacts = [new("Документ", "# Проверить перед одобрением")], Decision = manual ? null : new(false, "Нужно одобрение", null) });
            await runs.ReplaceAsync(workspaceId, current.Id, run, token);
        }
        await Seed(false); var form = await Read();
        Check(form.CurrentInboxForm?.Fields.Count == 1 && form.WorkspaceId == workspaceId, "Workspace form is missing");
        var artifact = form.Artifacts.Single(x => x.Kind == ProcessArtifactKind.Markdown).Id;
        var request = new { expectedRunId = form.Id, executionId = form.CurrentStageExecutionId, interactionId = form.PendingInteractionId, actionId = "approve", values = new { name = "Проверяющий" }, artifactIds = new[] { artifact } };
        using (var stale = await http.PostAsJsonAsync(root + "/continue", request with { interactionId = Guid.NewGuid() }, token)) Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale form advanced");
        using (var accepted = await http.PostAsJsonAsync(root + "/continue", request, token)) Check(accepted.IsSuccessStatusCode, await accepted.Content.ReadAsStringAsync(token));
        await using (var scope = services.CreateAsyncScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForWorkContextAsync(workspaceId, token))!;
            Check(run.LastUserAction?.IsApproval == true && run.LastUserAction.ArtifactIds.Contains(artifact), "Workspace approval lost exact document");
            var workspace = (RepositoryWorkspace)(await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetWorkContextAsync(projectId, workspaceId, token))!;
            workspace.RestoreProcessRun(run); workspace.CompleteCurrentProcessStage(new(null, null, null, "Форма принята", null) { Decision = new(true, "Есть адресное одобрение", "finish") });
            await runs.SaveForWorkContextAsync(workspaceId, run, token);
        }
        await Seed(true); var route = await Read(); Check(route.IsWaitingForRoute, "Workspace manual route not reached");
        using (var unapproved = await http.PostAsJsonAsync(root + "/route-choice", new { expectedRunId = route.Id, executionId = route.CurrentStageExecutionId, interactionId = route.PendingInteractionId,
            transitionId = "finish", actionId = (string?)null, values = new { }, artifactIds = Array.Empty<Guid>() }, token)) Check(unapproved.StatusCode == HttpStatusCode.Conflict, "Manual route forged approval");
        using (var approved = await http.PostAsJsonAsync(root + "/route-choice", new { expectedRunId = route.Id, executionId = route.CurrentStageExecutionId, interactionId = route.PendingInteractionId,
            transitionId = "finish", actionId = "approve", values = new { }, artifactIds = route.Artifacts.Where(x => x.Kind == ProcessArtifactKind.Markdown).Select(x => x.Id).ToArray() }, token))
            Check(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync(token));
        Check((await Read()).Status == ProcessRunStatus.Completed, "Addressed workspace manual choice failed");
        // Plain workflow reply uses the same persisted owner, through the AInbox contract only.
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var workspace = await db.RepositoryWorkspaces.SingleAsync(x => x.Id == workspaceId, token);
            var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var previous = (await runs.GetForWorkContextAsync(workspaceId, token))!;
            workspace.RestoreProcessRun(previous);
            var definition = TodoGraph.Domain.Processes.Process.Create("Workspace AInbox wait", "Ask a question"); definition.SetOpenCodeProfile("fixture/workspace", "No native calls", null);
            workspace.ChangeProcess(definition.CaptureSnapshot()); var run = workspace.CurrentProcessRun!;
            run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_workspace_addressed", "http://127.0.0.1/chat/fixture");
            workspace.CompleteCurrentProcessStage(new(null, null, "Адресный вопрос worktree", "Нужен ответ", null));
            await runs.ReplaceAsync(workspaceId, previous.Id, run, token);
        }
        var inbox = new TextFixture();
        async Task Sync() { await using var scope = services.CreateAsyncScope(); await ActivatorUtilities.CreateInstance<AInboxWorkflowBridge>(scope.ServiceProvider, inbox).SynchronizeAsync(token); }
        await Sync(); var pending = inbox.Requests.Values.Single();
        Check(WorkflowWaitAddress.TryParse(pending.ExternalId, out var address) && address.TaskId == workspaceId && address.RunId == (await Read()).Id, "AInbox owner address changed");
        inbox.Requests[pending.Id] = pending with { Status = "answered", Reply = new("Точный ответ worktree", "fixture") };
        await Sync(); await Sync(); var replied = await Read();
        Check(replied.TaskLog.Count(x => x.Kind == "UserComment" && x.Text == "Точный ответ worktree") == 1 && inbox.Requests[pending.Id].Status == "applied", "Workspace AInbox reply/replay failed");
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var links = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().ListCurrentStageSessionTaskLinksAsync(token);
            Check(links.Any(x => x.SessionId == "ses_workspace_addressed" && x.WorkspaceId == workspaceId), "Native question/permission owner link absent");
            Check(await db.ProcessRunHistory.AllAsync(x => x.ProjectTaskId == null && x.WorkspaceId == workspaceId, token), "Workspace history contains fabricated legacy owner");
            await db.RepositoryWorkspaces.Where(x => x.Id == workspaceId).ExecuteUpdateAsync(set => set.SetProperty(x => x.IsArchived, true), token);
            try
            {
                foreach (var routePath in new[] { "timeline", "stage-automation", "rule-review" })
                {
                    using var history = await http.GetAsync($"/api/projects/{projectId}/workspaces/{workspaceId}/{routePath}", token);
                    Check(history.IsSuccessStatusCode, "Archived workspace lost " + routePath + " history");
                }
            }
            finally { await db.RepositoryWorkspaces.Where(x => x.Id == workspaceId).ExecuteUpdateAsync(set => set.SetProperty(x => x.IsArchived, false), token); }
        }
        Console.WriteLine("PASS workspace interactions: stale form rejected, exact artifact approval, manual route through AInbox choice contract, addressed text reply applied once, native session owner and history preserved.");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}

internal sealed class TextFixture : IInboxTextRequests
{
    public Dictionary<long, InboxTextRequest> Requests { get; } = [];
    public Task<InboxTextRequest> PublishAsync(PublishTextRequest request, CancellationToken token)
    { var row = Requests.Values.SingleOrDefault(x => x.ExternalId == request.ExternalId) ?? new(Requests.Count + 1, request.ExternalId, "pending", null); Requests[row.Id] = row; return Task.FromResult(row); }
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxTextRequest>>(Requests.Values.Where(x => x.Status == status).ToArray());
    public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) { Requests[id] = Requests[id] with { Status = outcome }; return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token) { Requests[id] = Requests[id] with { Status = "cancelled" }; return Task.CompletedTask; }
}

internal sealed class ChoiceFixture : IInboxChoiceRequests
{
    private readonly Dictionary<long, InboxChoiceRequest> requests = [];
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
    { var row = requests.Values.SingleOrDefault(x => x.ExternalId == request.ExternalId) ?? new(requests.Count + 1, request.ExternalId, "pending", null); requests[row.Id] = row; return Task.FromResult(row); }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(requests.Values.Where(x => status is null || x.Status == status).ToArray());
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token) { var row = requests[id] with { Status = "answered", Reply = new(optionId, null, "consumerApi") }; requests[id] = row; return Task.FromResult(row); }
    public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token) { requests[id] = requests[id] with { Status = outcome }; return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token) { requests[id] = requests[id] with { Status = "cancelled" }; return Task.CompletedTask; }
}
