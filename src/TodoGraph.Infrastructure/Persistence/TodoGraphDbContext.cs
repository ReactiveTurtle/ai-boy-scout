using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence;

public sealed class TodoGraphDbContext(DbContextOptions<TodoGraphDbContext> options) : DbContext(options)
{
    public DbSet<Project> Projects => Set<Project>();
    public DbSet<ProjectAiDefaultsRecord> ProjectAiDefaults => Set<ProjectAiDefaultsRecord>();
    public DbSet<PluginAiProfileRecord> PluginAiProfiles => Set<PluginAiProfileRecord>();
    public DbSet<ProjectPluginSettingRecord> ProjectPluginSettings => Set<ProjectPluginSettingRecord>();
    public DbSet<ProjectApplicationLaunchBindingRecord> ProjectApplicationLaunchBindings => Set<ProjectApplicationLaunchBindingRecord>();
    public DbSet<ApplicationLaunchAttemptRecord> ApplicationLaunchAttempts => Set<ApplicationLaunchAttemptRecord>();
    public DbSet<RepositoryWorkspace> RepositoryWorkspaces => Set<RepositoryWorkspace>();
    public DbSet<RepositoryWorkspaceCommandRecord> RepositoryWorkspaceCommands => Set<RepositoryWorkspaceCommandRecord>();
    public DbSet<Process> Processes => Set<Process>();
    public DbSet<ProcessVersionRecord> ProcessVersions => Set<ProcessVersionRecord>();
    public DbSet<ProcessRunRecord> ProcessRuns => Set<ProcessRunRecord>();
    public DbSet<ProjectStageAutomationRecord> ProjectStageAutomation => Set<ProjectStageAutomationRecord>();
    public DbSet<ProjectApplicationPanelRecord> ProjectApplicationPanels => Set<ProjectApplicationPanelRecord>();
    public DbSet<StageAutomationPlanRecord> StageAutomationPlans => Set<StageAutomationPlanRecord>();
    public DbSet<StageAutomationAttemptRecord> StageAutomationAttempts => Set<StageAutomationAttemptRecord>();
    public DbSet<ProjectRuleSetRecord> ProjectRuleSets => Set<ProjectRuleSetRecord>();
    public DbSet<ProjectRuleReviewPolicyRecord> ProjectRuleReviewPolicies => Set<ProjectRuleReviewPolicyRecord>();
    public DbSet<TaskRuleReviewRecord> TaskRuleReviews => Set<TaskRuleReviewRecord>();
    public DbSet<RuleReviewGenerationRecord> RuleReviewGenerations => Set<RuleReviewGenerationRecord>();
    public DbSet<RuleReviewAttemptRecord> RuleReviewAttempts => Set<RuleReviewAttemptRecord>();
    public DbSet<RuleReviewGateReceiptRecord> RuleReviewGateReceipts => Set<RuleReviewGateReceiptRecord>();
    public DbSet<ProjectRuleCollectionRecord> ProjectRuleCollections => Set<ProjectRuleCollectionRecord>();
    public DbSet<ProjectStageRuleVersionRecord> ProjectStageRuleVersions => Set<ProjectStageRuleVersionRecord>();
    public DbSet<ProjectStageRuleBindingRecord> ProjectStageRuleBindings => Set<ProjectStageRuleBindingRecord>();
    public DbSet<RunProjectStageRulesRecord> RunProjectStageRules => Set<RunProjectStageRulesRecord>();
    public DbSet<StageRuleCheckBatchRecord> StageRuleCheckBatches => Set<StageRuleCheckBatchRecord>();
    public DbSet<StageRuleCheckJobRecord> StageRuleCheckJobs => Set<StageRuleCheckJobRecord>();
    public DbSet<StageRuleAttemptRoundRecord> StageRuleAttemptRounds => Set<StageRuleAttemptRoundRecord>();
    public DbSet<StageRuleCheckAttemptRecord> StageRuleCheckAttempts => Set<StageRuleCheckAttemptRecord>();
    public DbSet<StageRuleDispatchRoundRecord> StageRuleDispatchRounds => Set<StageRuleDispatchRoundRecord>();
    public DbSet<StageRuleAttemptDispatchRecord> StageRuleAttemptDispatches => Set<StageRuleAttemptDispatchRecord>();
    public DbSet<StageRuleReportValidationRecord> StageRuleReportValidations => Set<StageRuleReportValidationRecord>();
    public DbSet<StageRuleDecisionHeadRecord> StageRuleDecisionHeads => Set<StageRuleDecisionHeadRecord>();
    public DbSet<StageRuleDecisionEventRecord> StageRuleDecisionEvents => Set<StageRuleDecisionEventRecord>();
    public DbSet<StageRuleFixClaimHeadRecord> StageRuleFixClaimHeads => Set<StageRuleFixClaimHeadRecord>();
    public DbSet<StageRuleFixClaimRecord> StageRuleFixClaims => Set<StageRuleFixClaimRecord>();
    public DbSet<StageRuleFindingRecheckJobRecord> StageRuleFindingRechecks => Set<StageRuleFindingRecheckJobRecord>();
    public DbSet<StageRuleFindingRecheckDispatchRecord> StageRuleFindingRecheckDispatches => Set<StageRuleFindingRecheckDispatchRecord>();
    public DbSet<TaskSupplementRecord> TaskSupplements => Set<TaskSupplementRecord>();
    public DbSet<DevelopmentAssignmentRecord> DevelopmentAssignments => Set<DevelopmentAssignmentRecord>();
    public DbSet<DevelopmentStageEventRecord> DevelopmentStageEvents => Set<DevelopmentStageEventRecord>();
    public DbSet<TaskObservationCursorRecord> TaskObservationCursors => Set<TaskObservationCursorRecord>();
    public DbSet<TaskObservationRecord> TaskObservations => Set<TaskObservationRecord>();
    public DbSet<AgentContextImageRecord> AgentContextImages => Set<AgentContextImageRecord>();
    public DbSet<TaskAnalysisRecord> TaskAnalyses => Set<TaskAnalysisRecord>();
    public DbSet<TaskAnalysisFileRecord> TaskAnalysisFiles => Set<TaskAnalysisFileRecord>();
    public DbSet<TaskAnalysisEntryRecord> TaskAnalysisEntries => Set<TaskAnalysisEntryRecord>();
    public DbSet<TaskAnalysisPassRecord> TaskAnalysisPasses => Set<TaskAnalysisPassRecord>();
    public DbSet<TaskAnalysisRangeRecord> TaskAnalysisRanges => Set<TaskAnalysisRangeRecord>();
    public DbSet<TaskAnalysisReceiptRecord> TaskAnalysisReceipts => Set<TaskAnalysisReceiptRecord>();
    public DbSet<TaskAnalysisScheduleRecord> TaskAnalysisSchedule => Set<TaskAnalysisScheduleRecord>();
    public DbSet<ToolWorkRunRecord> ToolWorkRuns => Set<ToolWorkRunRecord>();
    public DbSet<ToolWorkTurnRecord> ToolWorkTurns => Set<ToolWorkTurnRecord>();
    public DbSet<ToolWorkActionRecord> ToolWorkActions => Set<ToolWorkActionRecord>();
    public DbSet<ProcessRunHistoryRecord> ProcessRunHistory => Set<ProcessRunHistoryRecord>();
    public DbSet<ProcessRefreshOperationRecord> ProcessRefreshOperations => Set<ProcessRefreshOperationRecord>();
    public DbSet<ProcessRunBlockRecord> ProcessRunBlocks => Set<ProcessRunBlockRecord>();
    public DbSet<ProcessRunStageRecord> ProcessRunStages => Set<ProcessRunStageRecord>();
    public DbSet<ProcessRunStageExecutionRecord> ProcessRunStageExecutions => Set<ProcessRunStageExecutionRecord>();
    public DbSet<ProcessRunLogEntryRecord> ProcessRunLogEntries => Set<ProcessRunLogEntryRecord>();
    public DbSet<ProcessArtifactRecord> ProcessArtifacts => Set<ProcessArtifactRecord>();
    public DbSet<ArtifactCommentRecord> ArtifactComments => Set<ArtifactCommentRecord>();
    public DbSet<TaskFileCommentRecord> TaskFileComments => Set<TaskFileCommentRecord>();
    public DbSet<RepositoryReviewCommentRecord> RepositoryReviewComments => Set<RepositoryReviewCommentRecord>();
    public DbSet<RepositoryReviewDecisionRecord> RepositoryReviewDecisions => Set<RepositoryReviewDecisionRecord>();
    public DbSet<RepositoryReviewJobRecord> RepositoryReviewJobs => Set<RepositoryReviewJobRecord>();
    public DbSet<RepositoryReviewItemRecord> RepositoryReviewItems => Set<RepositoryReviewItemRecord>();
    public DbSet<TaskFileReviewSubmissionRecord> TaskFileReviewSubmissions => Set<TaskFileReviewSubmissionRecord>();
    public DbSet<ProcessStageSnapshotRecord> ProcessStageSnapshots => Set<ProcessStageSnapshotRecord>();
    public DbSet<ProcessRunLinkCounterRecord> ProcessRunLinkCounters => Set<ProcessRunLinkCounterRecord>();
    public DbSet<GitLabUserSettingsRecord> GitLabUserSettings => Set<GitLabUserSettingsRecord>();
    public DbSet<TelegramSettingsRecord> TelegramSettings => Set<TelegramSettingsRecord>();
    public DbSet<VkSettingsRecord> VkSettings => Set<VkSettingsRecord>();
    public DbSet<VkDeliveryRecord> VkDeliveries => Set<VkDeliveryRecord>();
    public DbSet<VkInteractionRecord> VkInteractions => Set<VkInteractionRecord>();
    public DbSet<TelegramDeliveryRecord> TelegramDeliveries => Set<TelegramDeliveryRecord>();
    public DbSet<TelegramInteractionRecord> TelegramInteractions => Set<TelegramInteractionRecord>();
    public DbSet<InboxReplyRecord> InboxReplies => Set<InboxReplyRecord>();
    public DbSet<GitLabMergeRequestReviewRecord> GitLabMergeRequestReviews => Set<GitLabMergeRequestReviewRecord>();
    public DbSet<GitLabApprovalRecord> GitLabApprovals => Set<GitLabApprovalRecord>();
    public DbSet<GitLabReviewThreadRecord> GitLabReviewThreads => Set<GitLabReviewThreadRecord>();
    public DbSet<GitLabReviewThreadEntryRecord> GitLabReviewThreadEntries => Set<GitLabReviewThreadEntryRecord>();

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTaskUpdates();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        StampTaskUpdates();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void StampTaskUpdates()
    {
        ChangeTracker.DetectChanges();
        var now = DateTimeOffset.UtcNow;
        foreach (var entry in ChangeTracker.Entries<ProjectTask>().Where(entry => entry.State is EntityState.Added or EntityState.Modified))
            entry.Property(task => task.UpdatedAt).CurrentValue = now;
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder) =>
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(TodoGraphDbContext).Assembly);
}
