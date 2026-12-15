using System.Text.Json;
using TodoGraph.Domain.Processes;

internal static class ReadinessPolicy
{
    public const string Title = "Готовность worktree к реализации";
    public const string OldCriterion = "Current plan approve verified. Worktree uses exact SHA of confirmed immediate parent; readiness/registration/path existence checked, own commits/changes preserved, no unresolved creation failure. Service Management: project nginx + processes/free-port setup identified; no launch until authorized runtime check. Required settings/native connections actually ready; secret-free report supplied. Partial/unverified result or blocker: passed:false, transitionId:null.";
    public const string Criterion = "Current plan approve verified. Worktree matches confirmed immediate-parent SHA; registration/path, preserved changes and approved OpenSpec plan verified. Implementation readiness only: settings/native connections/Sentry may remain runtime blockers and do not block coding. No runtime launch or readiness claim. Any Git/plan/OpenSpec blocker: passed:false, transitionId:null.";
    public const string Boundary = "Implementation/runtime boundary: this stage permits implementation, not application launch. Do not wait for internal runtime repairs or ask the human to bring their reports here. Preserve unresolved feedback IDs and settings/native/Sentry blockers in WorktreeReadiness.md (Supporting); never mark repairs fulfilled or UNKNOWN ready. Those checks remain mandatory at the separately authorized runtime/test gate. Verify Git, approved plan and delivered OpenSpec binding normally; do not skip or repeat completed layers/worktree preparation. Runtime approval is not granted by this process update.";
    public const string RuntimeGate = "Runtime gate: effective settings/native connections verified; local Sentry disabled for every launched UI/API. UNKNOWN blocks runtime, never counts as ready.";
    public const string OldPostReviewCriterion = "Applicable UI-fix acceptance is complete; otherwise wait here. После review/обязательных approvals на итоговой версии обе группы реально повторены либо отдельно доказана неприменимость; сбоев/блокеров нет. Актуальное хранение и воспроизводимые путь/команда/рабочий каталог, результаты/код/окружение, Chrome/размеры подтверждены. MR/source SHA/approvals/обсуждения/входы повторно сверены. Service Management: свой ready manifest/appUrl/свободные порты до Playwright; cleanup/явная передача записаны. Текст не доказывает прогон.";
    public const string PostReviewCriterion = "Complete applicable UI-fix acceptance first. After review/required approvals, rerun Playwright and local API tests on final code, or prove each inapplicable; no failures/unverified blockers. Recheck current MR/source SHA, approvals, discussions and inputs. Record code/environment/results and reproducible paths/commands/CWD; follow current storage and Chrome/size rules. Service Management: own ready manifest/appUrl/free ports before Playwright, cleanup or explicit handoff. Prose proves no run. " + RuntimeGate;
    public static readonly string[] RuntimeTitles = ["Тестирование UI: Playwright-сценарии", "Проверка результата по сценариям", "Повторные Playwright и локальные API-тесты после review"];

    public static ProcessDefinition Apply(ProcessDefinition source)
    {
        var preparation = source.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Title == Title);
        if (preparation.CompletionCriteria != OldCriterion && preparation.CompletionCriteria != Criterion)
            throw new InvalidOperationException("Readiness criterion differs from the reviewed source; inspect before changing it.");
        foreach (var title in RuntimeTitles) _ = source.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Title == title);
        var postReview = source.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Title == RuntimeTitles[2]);
        if (postReview.CompletionCriteria != OldPostReviewCriterion && postReview.CompletionCriteria != PostReviewCriterion)
            throw new InvalidOperationException("Post-review criterion differs from the reviewed source; inspect before compacting it.");
        var result = source with { Blocks = source.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => stage.Title == Title
            ? stage with { CompletionCriteria = Criterion, Instructions = stage.Instructions.Contains(Boundary, StringComparison.Ordinal) ? stage.Instructions : stage.Instructions + "\n\n" + Boundary }
            : stage.Title == RuntimeTitles[2] ? stage with { CompletionCriteria = PostReviewCriterion }
            : RuntimeTitles.Contains(stage.Title, StringComparer.Ordinal)
                ? stage with { CompletionCriteria = stage.CompletionCriteria!.Contains(RuntimeGate, StringComparison.Ordinal) ? stage.CompletionCriteria : stage.CompletionCriteria + " " + RuntimeGate }
                : stage).ToArray() }).ToArray() };
        foreach (var stage in result.Blocks.SelectMany(block => block.Stages).Where(stage => stage.Title == Title || RuntimeTitles.Contains(stage.Title, StringComparer.Ordinal)))
            Console.WriteLine($"Policy budget: {stage.Title}: {ProcessDefinition.InstructionBytes(result.Prompt, stage)}/{ProcessDefinition.InstructionBudgetBytes} bytes");
        result.ValidateBudget(); VerifyPreserved(source, result); return result;
    }
    public static void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
    {
        foreach (var block in before.Blocks)
        foreach (var stage in block.Stages)
        {
            var updated = after.Blocks.Single(item => item.Id == block.Id).Stages.Single(item => item.Id == stage.Id);
            var allowed = stage.Title == Title ? stage with { Instructions = updated.Instructions, CompletionCriteria = updated.CompletionCriteria }
                : RuntimeTitles.Contains(stage.Title, StringComparer.Ordinal) ? stage with { CompletionCriteria = updated.CompletionCriteria } : stage;
            if (JsonSerializer.Serialize(allowed) != JsonSerializer.Serialize(updated)) throw new InvalidOperationException("Unrelated stage/model/approval/transition changed.");
        }
        if (JsonSerializer.Serialize(before with { Blocks = after.Blocks }) != JsonSerializer.Serialize(after)) throw new InvalidOperationException("Process metadata changed.");
    }
}
