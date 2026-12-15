using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Projects;
using TodoGraph.Infrastructure.Persistence;
using static Flow;

static class Revocation
{
    public static async Task RunAsync(DispatchFlow dispatch)
    {
        var flow = dispatch.Flow; var probe = dispatch.Probe;
        var notPrepared = await dispatch.Jobs.NewAsync(); var unpreparedUrl = notPrepared.Url + "/dispatch";
        await StatusAsync(await flow.Fixture.Http.GetAsync(unpreparedUrl), HttpStatusCode.NotFound);
        await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(unpreparedUrl, new DispatchStageRuleFindingRecheck(Guid.NewGuid(), notPrepared.InputsSha256), Json), HttpStatusCode.NotFound);
        await dispatch.Jobs.AbsentAsync(notPrepared, Guid.NewGuid());
        foreach (var kind in new[] { "stale", "stopped", "archived", "supplement", "claim", "target" })
        {
            if (kind == "supplement" && flow.IsWorkspace) continue; // Legacy supplements are not fabricated for workspace owners.
            var item = await dispatch.NewAsync(); var task = item.Subject.Case.Source.Target;
            switch (kind)
            {
                case "stale": await flow.EditTaskAsync(task); break;
                case "stopped": await flow.StopAsync(task); break;
                case "archived":
                    await using (var scope = flow.Fixture.Services.CreateAsyncScope())
                    {
                        if (flow.IsWorkspace)
                            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RepositoryWorkspaces.Where(value => value.Id == task.TaskId).ExecuteUpdateAsync(set => set.SetProperty(value => value.IsArchived, true));
                        else
                        {
                            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); (await projects.GetByIdAsync(flow.ProjectId, default))!.Tasks.Single(value => value.Id == task.TaskId).Archive(); await projects.SaveChangesAsync(default);
                        }
                    }
                    break;
                case "supplement":
                    await using (var scope = flow.Fixture.Services.CreateAsyncScope())
                    {
                        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.TaskSupplements.Add(new() { ProjectId = flow.ProjectId, TaskId = task.TaskId,
                            RunId = task.Run.Id, RequestId = Guid.NewGuid(), TurnId = Guid.NewGuid(), Text = "Pending input", CreatedAt = DateTimeOffset.UtcNow, BlocksExecution = true }); await db.SaveChangesAsync();
                    }
                    break;
                case "claim": await BodyAsync(await dispatch.Jobs.Claims.PostAsync(item.Subject.Case, Claims.Request(item.Subject.Case, 1))); break;
                case "target": await dispatch.Jobs.Claims.TargetAsync(task); break;
            }
            await StatusAsync(await dispatch.QueueAsync(item), HttpStatusCode.Conflict); await dispatch.AbsentAsync(item);
        }
        var stale = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(stale)); await flow.EditTaskAsync(stale.Subject.Case.Source.Target);
        var creates = probe.Creates; var sends = probe.Sends; await dispatch.Runner().ProcessAsync(stale.Job.RecheckId, default);
        Check((await dispatch.EntryAsync(stale.Job.RecheckId)).Phase == "Blocked" && creates == probe.Creates && sends == probe.Sends, "Stale queued job created a chat/model turn.");
        var old = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(old));
        await BodyAsync(await dispatch.Jobs.Claims.PostAsync(old.Subject.Case, Claims.Request(old.Subject.Case, 1)));
        await dispatch.Runner().ProcessAsync(old.Job.RecheckId, default); await BodyAsync(await dispatch.QueueAsync(old));
        Check((await dispatch.EntryAsync(old.Job.RecheckId)).Phase == "Queued" && creates == probe.Creates && sends == probe.Sends, "Historical queue replay activated replaced claim.");
        foreach (var kind in new[] { "stop", "claim", "target", "db" })
        {
            var item = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(item));
            probe.DuringSend = async (assignment, _) =>
            {
                if (assignment.RecheckId != item.Job.RecheckId) return;
                if (kind == "stop") await flow.StopAsync(item.Subject.Case.Source.Target);
                else if (kind == "claim") await BodyAsync(await dispatch.Jobs.Claims.PostAsync(item.Subject.Case, Claims.Request(item.Subject.Case, 1)));
                else if (kind == "target") await dispatch.Jobs.Claims.TargetAsync(item.Subject.Case.Source.Target);
                else await flow.EditTaskAsync(item.Subject.Case.Source.Target);
            };
            try { await dispatch.Runner().ProcessAsync(item.Job.RecheckId, default); }
            finally { probe.DuringSend = null; }
            Check((await dispatch.EntryAsync(item.Job.RecheckId)).AnswerText is null, "Misbehaving rechecker saved a revoked late answer: " + kind);
        }
        var createRevoked = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(createRevoked)); sends = probe.Sends;
        probe.DuringCreate = async (request, _) =>
        {
            if (request.Title == StageRuleFindingRecheckDispatch.ChatTitle(createRevoked.Job.RecheckId)) await flow.StopAsync(createRevoked.Subject.Case.Source.Target);
        };
        try { await dispatch.Runner().ProcessAsync(createRevoked.Job.RecheckId, default); }
        finally { probe.DuringCreate = null; }
        Check((await dispatch.EntryAsync(createRevoked.Job.RecheckId)).Phase == "NeedsReconciliation" && sends == probe.Sends, "Revocation during chat creation reached model work.");
        var aba = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(aba)); var id = aba.Job.RecheckId;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        probe.DuringSend = async (assignment, token) => { if (assignment.RecheckId == id) { entered.TrySetResult(); await release.Task.WaitAsync(token); } };
        var first = dispatch.Runner().ProcessAsync(id, default); await entered.Task.WaitAsync(TimeSpan.FromSeconds(15)); var previous = await dispatch.EntryAsync(id);
        try
        {
            await dispatch.MutateAsync(id, row => row.LeaseUntil = 0);
            await using var other = await RecheckProbe.StartAsync(flow.Database, probe); await dispatch.Runner(other).ProcessAsync(id, default);
        }
        finally { release.TrySetResult(); }
        await first; probe.DuringSend = null; var current = await dispatch.EntryAsync(id);
        Check(current.Epoch == previous.Epoch + 1 && current.Phase == "NeedsReconciliation" && current.AnswerText is null, "Old epoch overwrote replacement worker result.");
        var cancelled = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(cancelled)); sends = probe.Sends;
        using (var host = new CancellationTokenSource())
        {
            probe.DuringSend = (assignment, token) =>
            {
                if (assignment.RecheckId == cancelled.Job.RecheckId) { host.Cancel(); token.ThrowIfCancellationRequested(); }
                return Task.CompletedTask;
            };
            try { await dispatch.Runner().ProcessAsync(cancelled.Job.RecheckId, host.Token); }
            finally { probe.DuringSend = null; }
        }
        Check((await dispatch.EntryAsync(cancelled.Job.RecheckId)).Phase == "Sending", "Host stop invented a retryable Ready phase.");
        await dispatch.Runner().ProcessAsync(cancelled.Job.RecheckId, default);
        Check((await dispatch.EntryAsync(cancelled.Job.RecheckId)).Phase == "NeedsReconciliation" && sends + 1 == probe.Sends, "Restart after host cancellation resent model work.");
        var foreign = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(foreign)); await dispatch.SeedSendingAsync(foreign, false);
        var chatId = (await dispatch.EntryAsync(foreign.Job.RecheckId)).ChatId!.Value; probe.Chats[chatId] = probe.Chats[chatId] with { Title = "Another task chat" }; sends = probe.Sends;
        await dispatch.Runner().ProcessAsync(foreign.Job.RecheckId, default);
        Check((await dispatch.EntryAsync(foreign.Job.RecheckId)).Phase == "NeedsReconciliation" && probe.Sends == sends, "Foreign registered chat was used.");
    }
}
