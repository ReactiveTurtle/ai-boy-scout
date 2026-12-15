using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

sealed class CaptureGate : DbCommandInterceptor
{
    private Hold? next;
    public Hold Arm()
        => ArmFor("INSERT INTO \"process_run_project_stage_rules\"");
    public Hold ArmAttempts()
        => ArmFor("INSERT INTO \"stage_rule_attempt_rounds\"");
    public Hold ArmReportValidations()
        => ArmFor("INSERT INTO \"stage_rule_report_validations\"");
    public Hold ArmReportDecisions()
        => ArmFor("INSERT INTO \"stage_rule_decision_events\"");
    public Hold ArmFixClaims()
        => ArmFor("INSERT INTO \"stage_rule_fix_claims\"");
    public Hold ArmFindingRechecks()
        => ArmFor("INSERT INTO \"stage_rule_finding_rechecks\"");
    public Hold ArmFindingRecheckDispatch()
        => ArmFor("INSERT INTO \"stage_rule_finding_recheck_dispatches\"");
    public Hold ArmFindingRecheckAnswer()
        => ArmFor("\"AnswerText\" =");
    private Hold ArmFor(string commandText)
    {
        var hold = new Hold(commandText); if (Interlocked.CompareExchange(ref next, hold, null) is not null) throw new Exception("Gate already armed."); return hold;
    }
    private async Task WaitAsync(DbCommand command, CancellationToken token)
    {
        if (Volatile.Read(ref next) is not { } pending || !command.CommandText.Contains(pending.CommandText, StringComparison.Ordinal)) return;
        if (Interlocked.Exchange(ref next, null) is not { } hold) return;
        hold.Started.TrySetResult(); await hold.Release.Task.WaitAsync(token);
    }
    public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData data,
        InterceptionResult<DbDataReader> result, CancellationToken token = default)
    { await WaitAsync(command, token); return result; }
    public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData data,
        InterceptionResult<int> result, CancellationToken token = default)
    { await WaitAsync(command, token); return result; }
    public sealed class Hold(string commandText)
    {
        public string CommandText { get; } = commandText;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
