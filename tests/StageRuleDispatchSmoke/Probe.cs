using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.RuleReviews;

sealed class Probe : IChatSessions, IStageRuleChecker
{
    public int Creates, Sends, RecoveryReads;
    public Guid? FailCreate { get; set; }
    public Guid? ForeignAnswer { get; set; }
    public Func<StageRuleCheckerAssignment, CancellationToken, Task>? DuringSend { get; set; }
    public Func<StageRuleCheckerAssignment, string>? AnswerOverride { get; set; }
    public readonly ConcurrentDictionary<Guid, ChatInfo> Chats = [];
    public readonly ConcurrentDictionary<Guid, string> Saved = [];
    public readonly ConcurrentBag<StageRuleCheckerAssignment> Assignments = [];
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested(); Interlocked.Increment(ref Creates);
        if (request.ParentChatId is not null) throw new Exception("Checker inherited another chat.");
        var chat = new ChatInfo(Guid.NewGuid(), request.Title, request.Directory); Chats[chat.ChatId] = chat;
        if (FailCreate is { } attempt && request.Title == StageRuleDispatch.ChatTitle(attempt))
            throw new IOException("Fixture: registered chat created but acknowledgement lost.");
        return Task.FromResult(chat);
    }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Task.FromResult(Chats.GetValueOrDefault(id));
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    public async Task<string?> CheckAsync(Guid chatId, StageRuleCheckerAssignment assignment, bool allowNewTurn, Func<CancellationToken, Task> demand, CancellationToken token)
    {
        await demand(token); Assignments.Add(assignment);
        if (!Chats.TryGetValue(chatId, out var chat) || chat.Title != StageRuleDispatch.ChatTitle(assignment.AttemptId)) throw new Exception("Foreign chat.");
        if (assignment.Requirement.Key != assignment.RequirementKey || assignment.Requirement.Origin == TodoGraph.Domain.RuleReviews.StageRuleOrigin.Stage && assignment.Requirement.VerificationKind is not null)
            throw new Exception("Own kind or exact focus changed.");
        if (!allowNewTurn) { Interlocked.Increment(ref RecoveryReads); return Saved.GetValueOrDefault(assignment.AttemptId); }
        Interlocked.Increment(ref Sends);
        if (DuringSend is { } action) await action(assignment, token);
        var answer = AnswerOverride?.Invoke(assignment) ?? Answer(assignment, ForeignAnswer == assignment.AttemptId);
        Saved[assignment.AttemptId] = answer; return answer;
    }
    public static string Answer(StageRuleCheckerAssignment assignment, bool foreign = false) => RuleReviewJson.Write(new
    {
        attemptId = foreign ? Guid.NewGuid() : assignment.AttemptId, assignment.CheckId, assignment.RequirementKey, assignment.InputsSha256,
        outcome = "NoViolation", summary = "UNVALIDATED fixture opinion", evidence = new[] { new { path = "materials/task-stage.json", offset = 0, length = 1 } }, findings = Array.Empty<object>(),
    });
    public static async Task<Fixture> StartAsync(string database, Probe probe) => await Fixture.StartAsync(database, services =>
    {
        services.AddSingleton<IChatSessions>(probe).AddSingleton<IStageRuleChecker>(probe).AddSingleton<StageRuleCheckerRunner>();
        services.AddSingleton<StageRuleCheckerWorker>(); // Explicit ProcessPendingAsync, no fixture background polling.
    });
    public static async Task<StageRuleAttemptRoundView> PrepareAsync(Flow flow, Target target)
    {
        var body = await flow.CreateAsync(target, await flow.RequestAsync(target));
        await using var scope = flow.Fixture.Services.CreateAsyncScope();
        // Plans are host-derived and intentionally have no public JSON constructor. Do not weaken Domain for a test DTO.
        var round = await scope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>().ReadAsync(flow.ProjectId, target.TaskId,
            target.Run.Id, target.Run.CurrentStageExecutionId!.Value, Flow.Id(body), default);
        Flow.Check(round is not null && JsonNode.DeepEquals(JsonNode.Parse(RuleReviewJson.Write(round)), JsonNode.Parse(body)), "HTTP data differs from durable host readback."); return round!;
    }
}
