using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

public sealed class ProjectStageAutomationConfiguration : IEntityTypeConfiguration<ProjectStageAutomationRecord>
{
    public void Configure(EntityTypeBuilder<ProjectStageAutomationRecord> builder)
    {
        builder.ToTable("project_stage_automation");
        builder.HasKey(item => item.ProjectId);
        builder.Property(item => item.Revision).IsConcurrencyToken();
        builder.HasOne<Project>().WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StageAutomationPlanConfiguration : IEntityTypeConfiguration<StageAutomationPlanRecord>
{
    public void Configure(EntityTypeBuilder<StageAutomationPlanRecord> builder)
    {
        builder.ToTable("stage_automation_plans");
        builder.HasKey(item => item.ExecutionId);
        builder.HasIndex(item => item.TaskId);
        builder.HasOne<ProcessRunStageExecutionRecord>().WithMany().HasForeignKey(item => item.ExecutionId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class StageAutomationAttemptConfiguration : IEntityTypeConfiguration<StageAutomationAttemptRecord>
{
    public void Configure(EntityTypeBuilder<StageAutomationAttemptRecord> builder)
    {
        builder.ToTable("stage_automation_attempts");
        builder.HasKey(item => item.Id);
        builder.HasIndex(item => new { item.ExecutionId, item.ScriptId, item.Phase }).IsUnique();
        builder.HasOne<StageAutomationPlanRecord>().WithMany().HasForeignKey(item => item.ExecutionId).OnDelete(DeleteBehavior.Cascade);
    }
}
