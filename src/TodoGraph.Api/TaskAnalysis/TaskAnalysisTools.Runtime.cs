using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed partial class TaskAnalysisTools
{
    // Host-only checkpoints, deliberately absent from the model's MCP catalog.
    internal async Task<TaskAnalysisRecord> RuntimeAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await DemandAsync(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), token);
    }

    internal async Task CheckpointAsync(int turn, string expected, string state, string? report, CancellationToken token)
    {
        if (report is not null && (string.IsNullOrWhiteSpace(report) || report.Length > 100000))
            throw new InvalidOperationException("Анализатор вернул пустой или чрезмерно большой отчёт (максимум 100000 символов).");
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var changed = await db.TaskAnalyses.Where(row => row.Id == analysisId && row.Status == "Analyzing" && row.ActiveTaskId != null &&
                row.LeaseOwner == owner && row.LeaseUntil > now && row.AgentTurn == turn && row.AgentTurnState == expected)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.AgentTurnState, state)
                .SetProperty(row => row.AgentTurn, state == "Ready" ? turn + 1 : turn)
                .SetProperty(row => row.AgentReport, report), token);
        if (changed != 1) throw new UnauthorizedAccessException("Доступ анализатора отозван или запрос уже изменился.");
    }
}
