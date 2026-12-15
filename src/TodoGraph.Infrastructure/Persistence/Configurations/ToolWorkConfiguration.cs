using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

public sealed class ToolWorkRunConfiguration : IEntityTypeConfiguration<ToolWorkRunRecord>
{
    public void Configure(EntityTypeBuilder<ToolWorkRunRecord> builder)
    {
        builder.ToTable("tool_work_runs");
        builder.HasKey(item => item.RunId);
        builder.HasIndex(item => new { item.TaskId, item.RequestId }).IsUnique();
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ToolWorkTurnConfiguration : IEntityTypeConfiguration<ToolWorkTurnRecord>
{
    public void Configure(EntityTypeBuilder<ToolWorkTurnRecord> builder)
    {
        builder.ToTable("tool_work_turns");
        builder.HasKey(item => item.Id);
        builder.HasIndex(item => new { item.RunId, item.ExecutionId, item.ResumeSequence }).IsUnique();
        builder.HasOne<ToolWorkRunRecord>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.Revision).IsConcurrencyToken();
    }
}

public sealed class ToolWorkActionConfiguration : IEntityTypeConfiguration<ToolWorkActionRecord>
{
    public void Configure(EntityTypeBuilder<ToolWorkActionRecord> builder)
    {
        builder.ToTable("tool_work_actions");
        builder.HasKey(item => new { item.TurnId, item.RequestId });
        builder.HasIndex(item => new { item.RunId, item.Sequence }).IsUnique();
        builder.HasOne<ToolWorkTurnRecord>().WithMany().HasForeignKey(item => item.TurnId).OnDelete(DeleteBehavior.Cascade);
    }
}
