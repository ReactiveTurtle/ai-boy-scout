using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Sessions;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.RuleReviews;

sealed class RecheckProbe : IChatSessions, IStageRuleFindingRechecker
{
    public Probe Ordinary { get; } = new();
    public int Creates, Sends, RecoveryReads;
    public Guid? FailCreate, FailSend;
    public Func<StageRuleFindingRecheckAssignment, CancellationToken, Task>? DuringSend;
    public Func<CreateChatRequest, CancellationToken, Task>? DuringCreate;
    public Func<StageRuleFindingRecheckAssignment, string>? OverrideRaw;
    public StageRuleFindingRecheckOutcome Outcome = StageRuleFindingRecheckOutcome.Resolved;
    public readonly ConcurrentDictionary<Guid, ChatInfo> Chats = [];
    public readonly ConcurrentDictionary<Guid, StageRuleFindingRecheckAnswer> Saved = [];
    public readonly ConcurrentBag<StageRuleFindingRecheckAssignment> Assignments = [];
    public async Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token)
    {
        if (!request.Title.StartsWith("Перепроверка находки этапа · ", StringComparison.Ordinal)) return await Ordinary.CreateAsync(request, token);
        token.ThrowIfCancellationRequested(); Interlocked.Increment(ref Creates);
        if (request.ParentChatId is not null) throw new Exception("Recheck inherited implementation history.");
        var chat = new ChatInfo(Guid.NewGuid(), request.Title, request.Directory); Chats[chat.ChatId] = chat;
        if (DuringCreate is { } action) await action(request, token);
        if (FailCreate is { } id && request.Title == StageRuleFindingRecheckDispatch.ChatTitle(id)) throw new IOException("Fixture: created chat acknowledgement lost.");
        return chat;
    }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => Chats.TryGetValue(id, out var chat) ? Task.FromResult<ChatInfo?>(chat) : Ordinary.GetAsync(id, token);
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    public async Task<StageRuleFindingRecheckAnswer?> CheckAsync(Guid chatId, StageRuleFindingRecheckAssignment assignment, bool allowNewTurn,
        Func<CancellationToken, Task> demand, CancellationToken token)
    {
        await demand(token); Assignments.Add(assignment);
        if (!Chats.TryGetValue(chatId, out var chat) || chat.Title != StageRuleFindingRecheckDispatch.ChatTitle(assignment.RecheckId) ||
            chat.Directory != assignment.Inputs.TargetInputs.WorkingDirectory) throw new Exception("Foreign registered recheck chat.");
        if (!allowNewTurn) { Interlocked.Increment(ref RecoveryReads); return Saved.GetValueOrDefault(assignment.RecheckId); }
        Interlocked.Increment(ref Sends); if (DuringSend is { } action) await action(assignment, token);
        var answer = Answer(assignment, Outcome); if (OverrideRaw is { } change) answer = answer with { Raw = change(assignment) };
        Saved[assignment.RecheckId] = answer;
        if (FailSend == assignment.RecheckId) throw new IOException("Fixture: model response acknowledgement lost.");
        return answer; // Intentionally may ignore late revocation: runner must independently fence final save.
    }
    public static StageRuleFindingRecheckAnswer Answer(StageRuleFindingRecheckAssignment assignment, StageRuleFindingRecheckOutcome outcome = StageRuleFindingRecheckOutcome.Resolved)
    {
        var input = assignment.Inputs; var report = new StageRuleFindingRecheckReport(assignment.RecheckId, input.Claim.Id, input.Source.AttemptId, input.Finding.Id,
            input.InputsSha256, outcome, "Controlled fixture opinion, not closure", outcome == StageRuleFindingRecheckOutcome.Blocked ? [] : [new("target/materials/task-stage.json", 0, 1)]);
        return new(RuleReviewJson.Write(report), report);
    }
    public static Task<Fixture> StartAsync(string database, RecheckProbe probe) => Fixture.StartAsync(database, services =>
    {
        services.AddSingleton<IChatSessions>(probe).AddSingleton<IStageRuleChecker>(probe.Ordinary).AddSingleton<StageRuleCheckerRunner>();
        services.AddSingleton<StageRuleCheckerWorker>();
        services.AddSingleton<IStageRuleFindingRechecker>(probe).AddSingleton<StageRuleFindingRecheckRunner>().AddSingleton<StageRuleFindingRecheckWorker>();
    });
}
