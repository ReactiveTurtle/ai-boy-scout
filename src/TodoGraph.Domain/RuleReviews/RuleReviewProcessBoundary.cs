using TodoGraph.Domain.Processes;

namespace TodoGraph.Domain.RuleReviews;

public sealed class RuleReviewPendingException(string message) : InvalidOperationException(message);

public static class RuleReviewProcessBoundary
{
    public static RuleReviewBinding Bind(ProcessSnapshot snapshot, Guid entryStageId)
    {
        var stages = snapshot.Blocks.OrderBy(block => block.Position).SelectMany(block => block.Stages.OrderBy(stage => stage.Position)).ToArray();
        if (snapshot.StageSnapshots.Any(stage => stage.Workflow?.Routing is not null))
            throw new ArgumentException("Независимые условия связей требуют явного выбора защищённых этапов ревью, без прежней классификации маршрутов.");
        if (!stages.Any(stage => stage.StageId == entryStageId)) throw new ArgumentException("Этап начала ревью отсутствует в процессе.");
        var protectedIds = new HashSet<Guid>(); var queue = new Queue<Guid>(); queue.Enqueue(entryStageId);
        var visited = new HashSet<Guid>();
        while (queue.TryDequeue(out var id))
        {
            if (!visited.Add(id)) continue;
            var index = Array.FindIndex(stages, stage => stage.StageId == id);
            var stage = snapshot.StageSnapshots.Single(item => item.Hash == stages[index].StageHash);
            var next = stage.Workflow is { } workflow
                ? workflow.Transitions.Where(route => route.RequiresCompletion == true && route.TargetStageId.HasValue).Select(route => route.TargetStageId!.Value)
                : index + 1 < stages.Length ? [stages[index + 1].StageId] : Enumerable.Empty<Guid>();
            foreach (var target in next)
            {
                if (!stages.Any(item => item.StageId == target)) throw new ArgumentException("Цель процесса отсутствует.");
                protectedIds.Add(target); queue.Enqueue(target);
            }
        }
        if (protectedIds.Contains(entryStageId) || protectedIds.Contains(snapshot.StartStageId))
            throw new ArgumentException("Успешный путь ревью циклически возвращается к ревью/подготовке. Нужна другая явная граница.");
        var topology = (snapshot.StartStageId == stages[0].StageId ? "" : $"start:{snapshot.StartStageId}\n") + string.Join("\n", stages.Select(stage =>
        {
            var definition = snapshot.StageSnapshots.Single(item => item.Hash == stage.StageHash);
            return stage.StageId + ":" + (definition.Workflow?.ToJson() ?? "sequential");
        }));
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(topology)));
        return new(snapshot.ProcessId, entryStageId, protectedIds.Order().ToArray(), hash);
    }

    public static bool Matches(RuleReviewBinding binding, ProcessSnapshot snapshot)
    {
        if (binding.ProcessId != snapshot.ProcessId) return false;
        try
        {
            var current = binding.Mode switch
            {
                null => Bind(snapshot, binding.EntryStageId),
                RuleReviewBoundaryMode.ExplicitStages => BindExplicit(snapshot, binding.EntryStageId, binding.ProtectedStageIds),
                _ => null,
            };
            if (current is null) return false;
            return current.GraphFingerprint == binding.GraphFingerprint && current.ProtectedStageIds.ToHashSet().SetEquals(binding.ProtectedStageIds);
        }
        catch (ArgumentException) { return false; }
    }

    public static void Demand(RuleReviewBinding binding, ProcessSnapshot snapshot, RuleReviewGateResult gate, Guid? target, bool success)
    {
        // Historical bindings keep their exact legacy interpretation. Explicit
        // boundaries guard the destination, never a success/revision category.
        if (binding.Mode is null && !success) return;
        if (!Matches(binding, snapshot)) throw new RuleReviewPendingException("Привязка обязательного ревью к этому процессу требует подтверждения.");
        if ((target is null || binding.ProtectedStageIds.Contains(target.Value)) && !gate.Allowed)
            throw new RuleReviewPendingException("Обязательное ревью не завершено: " + string.Join("; ", gate.Blockers.Take(5).Select(item => item.Message)));
    }

    public static RuleReviewBinding BindExplicit(ProcessSnapshot snapshot, Guid entryStageId, IReadOnlyList<Guid> protectedStageIds)
    {
        ArgumentNullException.ThrowIfNull(protectedStageIds);
        var stages = snapshot.Blocks.OrderBy(block => block.Position).SelectMany(block => block.Stages.OrderBy(stage => stage.Position)).ToArray();
        var ids = stages.Select(stage => stage.StageId).ToHashSet();
        if (!ids.Contains(entryStageId)) throw new ArgumentException("Этап начала ревью отсутствует в процессе.");
        if (protectedStageIds.Count > ids.Count || protectedStageIds.Distinct().Count() != protectedStageIds.Count || protectedStageIds.Any(id => !ids.Contains(id)))
            throw new ArgumentException("Защищённые этапы должны принадлежать процессу и не повторяться.");
        var selected = protectedStageIds.Order().ToArray();
        var topology = string.Join("\n", stages.Select(stage => stage.StageId + ":" +
            (snapshot.StageSnapshots.Single(item => item.Hash == stage.StageHash).Workflow?.ToJson() ?? "sequential")));
        var content = "explicit-stages-v1\n" + snapshot.StartStageId + "\n" + entryStageId + "\n" + string.Join("\n", selected) + "\n" + topology;
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(content)));
        return new(snapshot.ProcessId, entryStageId, Array.AsReadOnly(selected), hash) { Mode = RuleReviewBoundaryMode.ExplicitStages };
    }

    public static bool IsReworkRoute(RuleReviewBinding binding, ProcessSnapshot snapshot, StageTransition route) => route.TargetStageId is { } target &&
        (binding.Mode is null ? route.RequiresCompletion == false
            : binding.Mode == RuleReviewBoundaryMode.ExplicitStages && Matches(binding, snapshot) && !binding.ProtectedStageIds.Contains(target));
}
