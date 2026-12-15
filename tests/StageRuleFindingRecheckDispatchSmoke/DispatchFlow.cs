using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

sealed record DispatchCase(Subject Subject, StageRuleFindingRecheckJobView Job)
{
    public string Url => Subject.Url + "/dispatch";
}
sealed class DispatchFlow(Flow flow, RecheckProbe probe)
{
    public Flow Flow => flow;
    public RecheckProbe Probe => probe;
    public Jobs Jobs { get; } = new(flow, probe.Ordinary);
    public StageRuleFindingRecheckRunner Runner(Fixture? fixture = null) => (fixture ?? flow.Fixture).Services.GetRequiredService<StageRuleFindingRecheckRunner>();
    public async Task<DispatchCase> NewAsync(params StageRuleSelectedFile[] files)
    {
        var item = await Jobs.NewAsync(files); var job = RuleReviewJson.Read<StageRuleFindingRecheckJobView>(await BodyAsync(await Jobs.PostAsync(item, global::Jobs.Request(item))));
        return new(item, job);
    }
    public static DispatchStageRuleFindingRecheck Request(DispatchCase item) => new(item.Job.RecheckId, item.Job.InputsSha256);
    public Task<HttpResponseMessage> QueueAsync(DispatchCase item) => flow.Fixture.Http.PostAsJsonAsync(item.Url, Request(item), Json);
    public async Task<StageRuleFindingRecheckDispatchView> ReadAsync(DispatchCase item) => RuleReviewJson.Read<StageRuleFindingRecheckDispatchView>(await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)));
    public async Task<StageRuleFindingRecheckDispatchRecord> EntryAsync(Guid id)
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFindingRecheckDispatches.AsNoTracking().SingleAsync(row => row.RecheckId == id);
    }
    public async Task MutateAsync(Guid id, Action<StageRuleFindingRecheckDispatchRecord> change)
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.StageRuleFindingRecheckDispatches.SingleAsync(row => row.RecheckId == id); change(row); await db.SaveChangesAsync();
    }
    public async Task AbsentAsync(DispatchCase item)
    {
        await using var scope = flow.Fixture.Services.CreateAsyncScope(); Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFindingRecheckDispatches.AnyAsync(row => row.RecheckId == item.Job.RecheckId), "Failed/read operation left a dispatch.");
    }
    public async Task SeedSendingAsync(DispatchCase item, bool saved)
    {
        var assignment = await Jobs.AssignmentAsync(item.Subject) ?? throw new Exception("Missing prepared assignment.");
        var chat = new ModuleContracts.Sessions.ChatInfo(Guid.NewGuid(), StageRuleFindingRecheckDispatch.ChatTitle(assignment.RecheckId), assignment.Inputs.TargetInputs.WorkingDirectory);
        probe.Chats[chat.ChatId] = chat;
        await MutateAsync(item.Job.RecheckId, row => { row.ChatId = chat.ChatId; row.Phase = "Sending"; });
        if (saved) probe.Saved[item.Job.RecheckId] = RecheckProbe.Answer(assignment);
    }
}
