using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.RuleReviews;

/// <summary>Trusted host writes only. No endpoint accepts model-authored plans, policies or human decisions.</summary>
public sealed class RuleReviewRepository(TodoGraphDbContext db)
{
    public async Task<ProjectRuleSetRecord> ApproveAsync(Guid projectId, int expectedVersion, IReadOnlyList<ProjectReviewRule> rules,
        IReadOnlyList<RuleSource> sources, bool emptyApproved, CancellationToken token)
    {
        ProjectReviewRules.Validate(rules, sources, emptyApproved);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await db.Projects.AnyAsync(x => x.Id == projectId, token)) throw new ArgumentException("Проект не найден.");
        var version = await db.ProjectRuleSets.Where(x => x.ProjectId == projectId).MaxAsync(x => (int?)x.Version, token) ?? 0;
        if (version != expectedVersion) throw new InvalidOperationException("Набор правил изменился. Обновите страницу.");
        var row = new ProjectRuleSetRecord { Id = Guid.NewGuid(), ProjectId = projectId, Version = version + 1,
            RulesJson = RuleReviewJson.Write(rules), SourcesJson = RuleReviewJson.Write(sources), EmptySetApproved = emptyApproved, ApprovedAt = DateTimeOffset.UtcNow };
        db.ProjectRuleSets.Add(row); await db.SaveChangesAsync(token); await transaction.CommitAsync(token); return row;
    }

    public async Task<RuleReviewGenerationRecord> PublishAsync(Guid taskId, Guid runId, int expectedRevision, ReviewInputSnapshot input, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var requirement = await db.TaskRuleReviews.SingleAsync(x => x.TaskId == taskId, token);
        if (requirement.Revision != expectedRevision) throw new InvalidOperationException("Обязательство ревью изменилось. Повторите сверку.");
        var ruleSet = await db.ProjectRuleSets.AsNoTracking().SingleAsync(x => x.Id == requirement.RuleSetId && x.ProjectId == requirement.ProjectId, token);
        var rules = RuleReviewJson.Read<ProjectReviewRule[]>(ruleSet.RulesJson);
        var number = (await db.RuleReviewGenerations.Where(x => x.TaskId == taskId).MaxAsync(x => (int?)x.Number, token) ?? 0) + 1;
        var assignments = rules.Select(rule => new RuleCheckAssignment(rule.Id, Guid.NewGuid())).ToArray();
        await db.RuleReviewAttempts.Where(attempt => db.RuleReviewGenerations.Any(g => g.Id == attempt.GenerationId && g.TaskId == taskId) &&
                (attempt.Phase == "Queued" || attempt.Phase == "CreatingChat" || attempt.Phase == "Reviewing"))
            .ExecuteUpdateAsync(update => update.SetProperty(attempt => attempt.Phase, "Superseded"), token);
        var row = new RuleReviewGenerationRecord { Id = Guid.NewGuid(), TaskId = taskId, RuleSetId = ruleSet.Id, RunId = runId, Number = number,
            Fingerprint = input.Fingerprint, SnapshotJson = RuleReviewJson.Write(input), AssignmentsJson = RuleReviewJson.Write(assignments) };
        db.RuleReviewGenerations.Add(row);
        db.RuleReviewAttempts.AddRange(assignments.Select(check => new RuleReviewAttemptRecord
        { Id = check.AttemptId, GenerationId = row.Id, RuleId = check.RuleId, Number = 1 }));
        requirement.CurrentGenerationId = row.Id; requirement.Revision++; requirement.Error = null;
        await db.SaveChangesAsync(token); await transaction.CommitAsync(token); return row;
    }

    public async Task SaveReportAsync(Guid generationId, RuleCheckReport report, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var generation = await db.RuleReviewGenerations.SingleAsync(x => x.Id == generationId, token);
        var existing = RuleReviewJson.Read<RuleCheckReport[]>(generation.ReportsJson);
        var old = existing.SingleOrDefault(x => x.RuleId == report.RuleId);
        if (old is not null)
        {
            if (RuleReviewJson.Write(old) != RuleReviewJson.Write(report)) throw new InvalidOperationException("Результат уже сохранён с другим содержимым.");
            return;
        }
        if (!await db.TaskRuleReviews.AnyAsync(x => x.TaskId == generation.TaskId && x.CurrentGenerationId == generationId, token))
            throw new InvalidOperationException("Поколение ревью устарело.");
        var assignments = RuleReviewJson.Read<RuleCheckAssignment[]>(generation.AssignmentsJson);
        if (!assignments.Any(x => x.RuleId == report.RuleId && x.AttemptId == report.AttemptId))
            throw new InvalidOperationException("Чужое правило или устаревшая попытка.");
        ValidateReport(generation, report);
        var attempt = await db.RuleReviewAttempts.SingleAsync(x => x.Id == report.AttemptId && x.GenerationId == generationId, token);
        if (attempt.Phase == "Superseded") throw new InvalidOperationException("Попытка заменена.");
        generation.ReportsJson = RuleReviewJson.Write(existing.Append(report).ToArray()); generation.Revision++;
        attempt.Phase = "Reported"; attempt.ReportJson = RuleReviewJson.Write(report); attempt.Error = null;
        await db.SaveChangesAsync(token); if (transaction is not null) await transaction.CommitAsync(token);
    }

    public async Task RetryAsync(Guid taskId, Guid generationId, int expectedRevision, string ruleId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var requirement = await db.TaskRuleReviews.SingleAsync(x => x.TaskId == taskId, token);
        var generation = await db.RuleReviewGenerations.SingleAsync(x => x.Id == generationId && x.TaskId == taskId, token);
        if (requirement.CurrentGenerationId != generationId || generation.Revision != expectedRevision)
            throw new InvalidOperationException("Состояние проверки изменилось.");
        var assignments = RuleReviewJson.Read<RuleCheckAssignment[]>(generation.AssignmentsJson);
        var old = assignments.SingleOrDefault(x => x.RuleId == ruleId) ?? throw new ArgumentException("Неизвестное правило.");
        if (RuleReviewJson.Read<RuleCheckReport[]>(generation.ReportsJson).Any(x => x.RuleId == ruleId && x.Outcome == RuleCheckOutcome.Violation))
            throw new InvalidOperationException("Нарушение требует решения либо исправления и нового снимка, а не стирающей результат повторной попытки.");
        var attempt = await db.RuleReviewAttempts.SingleAsync(x => x.Id == old.AttemptId, token);
        if (attempt.LeaseUntil > DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) throw new InvalidOperationException("Проверка ещё выполняется.");
        if (attempt.Phase is "CreatingChat" or "NeedsReconciliation") throw new InvalidOperationException("Исход создания чата неизвестен: сначала требуется сверка, слепое повторное создание запрещено.");
        var replacement = new RuleReviewAttemptRecord { Id = Guid.NewGuid(), GenerationId = generationId, RuleId = ruleId, Number = attempt.Number + 1 };
        attempt.Phase = "Superseded"; db.RuleReviewAttempts.Add(replacement);
        generation.AssignmentsJson = RuleReviewJson.Write(assignments.Select(x => x.RuleId == ruleId ? new(ruleId, replacement.Id) : x).ToArray());
        generation.ReportsJson = RuleReviewJson.Write(RuleReviewJson.Read<RuleCheckReport[]>(generation.ReportsJson).Where(x => x.RuleId != ruleId).ToArray());
        generation.DecisionsJson = RuleReviewJson.Write(RuleReviewJson.Read<RuleReviewDecision[]>(generation.DecisionsJson).Where(x => x.RuleId != ruleId).ToArray());
        generation.Revision++; await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
    }

    public async Task DecideAsync(Guid taskId, Guid generationId, int expectedRevision, RuleReviewDecision decision, Guid? verifiedGenerationId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var generation = await db.RuleReviewGenerations.SingleAsync(x => x.Id == generationId && x.TaskId == taskId, token);
        var requirement = await db.TaskRuleReviews.SingleAsync(x => x.TaskId == taskId, token);
        if (generation.Revision != expectedRevision || string.IsNullOrWhiteSpace(decision.Reason) || decision.Reason.Length > 8000 || !Enum.IsDefined(decision.Kind))
            throw new InvalidOperationException("Решение некорректно или редакция проверки изменилась.");
        var report = RuleReviewJson.Read<RuleCheckReport[]>(generation.ReportsJson).SingleOrDefault(x => x.RuleId == decision.RuleId)
            ?? throw new ArgumentException("Нет результата этого правила.");
        if (decision.Kind == RuleReviewDecisionKind.NotApplicableConfirmed)
        {
            if (requirement.CurrentGenerationId != generationId || decision.FindingId is not null || report.Outcome != RuleCheckOutcome.NotApplicable)
                throw new ArgumentException("Неприменимость подтверждается только для текущей проверки.");
        }
        else
        {
            if (decision.FindingId is not { } id || !report.Findings.Any(x => x.Id == id)) throw new ArgumentException("Находка не принадлежит проверке.");
            if (decision.Kind == RuleReviewDecisionKind.RiskAccepted && requirement.CurrentGenerationId != generationId)
                throw new ArgumentException("Исключение допускается только для текущего снимка.");
            if (decision.Kind == RuleReviewDecisionKind.FixVerified)
            {
                var current = await db.RuleReviewGenerations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requirement.CurrentGenerationId, token);
                if (current is null || current.Id != verifiedGenerationId || current.Id == generationId || !RuleReviewJson.Read<RuleCheckReport[]>(current.ReportsJson)
                        .Any(x => x.RuleId == decision.RuleId && x.Outcome == RuleCheckOutcome.NoViolation))
                    throw new ArgumentException("Нужна актуальная повторная проверка правила на исправленном снимке.");
            }
        }
        var decisions = RuleReviewJson.Read<RuleReviewDecision[]>(generation.DecisionsJson);
        var events = RuleReviewJson.Read<RuleReviewDecisionEvent[]>(generation.DecisionEventsJson);
        generation.DecisionEventsJson = RuleReviewJson.Write(events.Append(new(DateTimeOffset.UtcNow,
            decision.Kind == RuleReviewDecisionKind.FixVerified ? requirement.CurrentGenerationId : null, decision)).ToArray());
        generation.DecisionsJson = RuleReviewJson.Write(decisions.Where(x => x.RuleId != decision.RuleId || x.FindingId != decision.FindingId).Append(decision).ToArray()); generation.Revision++;
        requirement.Revision++; await db.SaveChangesAsync(token); await transaction.CommitAsync(token);
    }

    public async Task<RuleReviewGateResult> EvaluateAsync(TaskRuleReviewRecord requirement, bool sourcesCurrent, bool inputsCurrent, CancellationToken token)
    {
        if (requirement.CurrentGenerationId is not { } id) return new([new("MissingSnapshot", null, "Ревью ещё не сформировано.")], false);
        var generation = await db.RuleReviewGenerations.AsNoTracking().SingleAsync(x => x.Id == id && x.TaskId == requirement.TaskId, token);
        var set = await db.ProjectRuleSets.AsNoTracking().SingleAsync(x => x.Id == requirement.RuleSetId && x.ProjectId == requirement.ProjectId, token);
        if (generation.RuleSetId != set.Id) return new([new("StaleRuleSet", null, "Снимок относится к другой версии правил.")], false);
        var rules = RuleReviewJson.Read<ProjectReviewRule[]>(set.RulesJson);
        var assignments = RuleReviewJson.Read<RuleCheckAssignment[]>(generation.AssignmentsJson);
        if (!assignments.Select(x => x.RuleId).Order(StringComparer.Ordinal).SequenceEqual(rules.Select(x => x.Id).Order(StringComparer.Ordinal)))
            return new([new("IncompletePlan", null, "Задания не совпадают с утверждённым набором правил.")], false);
        var history = await db.RuleReviewGenerations.AsNoTracking().Where(x => x.TaskId == requirement.TaskId && x.Number < generation.Number).ToArrayAsync(token);
        var pending = history.SelectMany(old =>
        {
            var decisions = RuleReviewJson.Read<RuleReviewDecision[]>(old.DecisionsJson);
            return RuleReviewJson.Read<RuleCheckReport[]>(old.ReportsJson).SelectMany(report => report.Findings)
                .Where(finding => !decisions.Any(d => d.FindingId == finding.Id && d.Kind is RuleReviewDecisionKind.FindingRejected or RuleReviewDecisionKind.FixVerified))
                .Select(finding => finding.Id);
        }).ToArray();
        return RuleReviewGate.Evaluate(new(id, set.Id.ToString("N"), generation.Fingerprint, assignments, set.EmptySetApproved),
            new(id, set.Id.ToString("N"), generation.Fingerprint, sourcesCurrent, inputsCurrent,
                RuleReviewJson.Read<RuleCheckReport[]>(generation.ReportsJson), RuleReviewJson.Read<RuleReviewDecision[]>(generation.DecisionsJson), pending));
    }

    private static void ValidateReport(RuleReviewGenerationRecord generation, RuleCheckReport report)
    {
        if (!Enum.IsDefined(report.Outcome) || string.IsNullOrWhiteSpace(report.Summary) || report.Summary.Length > 16000 || report.Evidence is null || report.Findings is null || report.Findings.Count > 100)
            throw new ArgumentException("Некорректный результат проверки.");
        if (report.Outcome != RuleCheckOutcome.Blocked && report.Evidence.Count == 0 ||
            (report.Outcome == RuleCheckOutcome.Violation) != (report.Findings.Count > 0)) throw new ArgumentException("Отсутствуют свидетельства или находки не соответствуют исходу.");
        var input = RuleReviewJson.Read<ReviewInputSnapshot>(generation.SnapshotJson);
        foreach (var evidence in report.Evidence.Concat(report.Findings.Select(x => x.Location)))
        {
            var file = input.Files.SingleOrDefault(x => x.Path == evidence.Path);
            if (file is null || evidence.Offset < 0 || evidence.Length < 1 || (long)evidence.Offset + evidence.Length > file.Content.Length)
                throw new ArgumentException("Свидетельство не принадлежит закреплённым материалам.");
        }
        if (report.Findings.Any(x => x.Id == Guid.Empty || string.IsNullOrWhiteSpace(x.Description)) || report.Findings.Select(x => x.Id).Distinct().Count() != report.Findings.Count)
            throw new ArgumentException("Некорректные или повторяющиеся находки.");
    }
}
