using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProjectRuleSetConfiguration : IEntityTypeConfiguration<ProjectRuleSetRecord>
{
    public void Configure(EntityTypeBuilder<ProjectRuleSetRecord> b)
    {
        b.ToTable("project_rule_sets"); b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.HasIndex(x => new { x.ProjectId, x.Version }).IsUnique();
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class ProjectRuleReviewPolicyConfiguration : IEntityTypeConfiguration<ProjectRuleReviewPolicyRecord>
{
    public void Configure(EntityTypeBuilder<ProjectRuleReviewPolicyRecord> b)
    {
        b.ToTable("project_rule_review_policies"); b.HasKey(x => x.ProjectId); b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasOne<Project>().WithMany().HasForeignKey(x => x.ProjectId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ProjectRuleSetRecord>().WithMany().HasForeignKey(x => x.RuleSetId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class TaskRuleReviewConfiguration : IEntityTypeConfiguration<TaskRuleReviewRecord>
{
    public void Configure(EntityTypeBuilder<TaskRuleReviewRecord> b)
    {
        b.ToTable("task_rule_reviews"); b.HasKey(x => x.TaskId); b.Property(x => x.Revision).IsConcurrencyToken();
        b.HasOne<ProjectRuleSetRecord>().WithMany().HasForeignKey(x => x.RuleSetId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class RuleReviewGenerationConfiguration : IEntityTypeConfiguration<RuleReviewGenerationRecord>
{
    public void Configure(EntityTypeBuilder<RuleReviewGenerationRecord> b)
    {
        b.ToTable("rule_review_generations"); b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Revision).IsConcurrencyToken(); b.HasIndex(x => new { x.TaskId, x.Number }).IsUnique();
        b.HasOne<TaskRuleReviewRecord>().WithMany().HasForeignKey(x => x.TaskId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ProjectRuleSetRecord>().WithMany().HasForeignKey(x => x.RuleSetId).OnDelete(DeleteBehavior.Restrict);
    }
}
internal sealed class RuleReviewAttemptConfiguration : IEntityTypeConfiguration<RuleReviewAttemptRecord>
{
    public void Configure(EntityTypeBuilder<RuleReviewAttemptRecord> b)
    {
        b.ToTable("rule_review_attempts"); b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.HasIndex(x => new { x.GenerationId, x.RuleId, x.Number }).IsUnique();
        b.HasOne<RuleReviewGenerationRecord>().WithMany().HasForeignKey(x => x.GenerationId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class RuleReviewGateReceiptConfiguration : IEntityTypeConfiguration<RuleReviewGateReceiptRecord>
{
    public void Configure(EntityTypeBuilder<RuleReviewGateReceiptRecord> b)
    {
        b.ToTable("rule_review_gate_receipts"); b.HasKey(x => x.Id); b.Property(x => x.Id).ValueGeneratedNever();
        b.HasIndex(x => new { x.TaskId, x.CheckedAt });
        b.HasOne<RuleReviewGenerationRecord>().WithMany().HasForeignKey(x => x.GenerationId).OnDelete(DeleteBehavior.Cascade);
    }
}
