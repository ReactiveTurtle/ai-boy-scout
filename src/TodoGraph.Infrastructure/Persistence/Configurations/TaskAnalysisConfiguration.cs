using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

public sealed class TaskAnalysisConfiguration : IEntityTypeConfiguration<TaskAnalysisRecord>
{
    public void Configure(EntityTypeBuilder<TaskAnalysisRecord> builder)
    {
        builder.ToTable("task_analyses");
        builder.Property(x => x.ProjectionVersion).HasDefaultValue(1);
        builder.Property(x => x.ExecutionVersion).HasDefaultValue(1);
        builder.Property(x => x.ConcurrencyLimit).HasDefaultValue(1);
        builder.Property(x => x.Mode).HasDefaultValue("Archive").IsRequired();
        builder.HasKey(item => item.Id);
        builder.HasIndex(item => new { item.TaskId, item.RequestId }).IsUnique();
        builder.HasIndex(item => item.ActiveTaskId).IsUnique();
        builder.HasIndex(item => item.AutomaticCompletionRunId).IsUnique();
        builder.HasIndex(item => item.ContinuationOfId).IsUnique();
        builder.HasIndex(item => new { item.TaskId, item.Id });
        builder.HasOne<ProcessRunRecord>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.Source).IsRequired();
        builder.Property(item => item.Comment).HasMaxLength(4000);
        builder.Property(item => item.Status).IsRequired();
        builder.Property(item => item.AgentTurnState).HasDefaultValue("Ready").IsRequired();
        builder.Property(item => item.LeaseOwner).IsConcurrencyToken();
    }
}

public sealed class TaskAnalysisPassConfiguration : IEntityTypeConfiguration<TaskAnalysisPassRecord>
{
    public void Configure(EntityTypeBuilder<TaskAnalysisPassRecord> builder)
    {
        builder.ToTable("task_analysis_passes");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => new { x.AnalysisId, x.Id });
        builder.HasOne<TaskAnalysisRecord>().WithMany().HasForeignKey(x => x.AnalysisId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(x => x.Kind).IsRequired(); builder.Property(x => x.Status).IsRequired();
        builder.Property(x => x.InputJson).IsRequired(); builder.Property(x => x.SourcesJson).IsRequired();
    }
}

public sealed class TaskAnalysisFileConfiguration : IEntityTypeConfiguration<TaskAnalysisFileRecord>
{
    public void Configure(EntityTypeBuilder<TaskAnalysisFileRecord> builder)
    {
        builder.ToTable("task_analysis_files");
        builder.HasKey(item => new { item.AnalysisId, item.FileId });
        builder.HasOne<TaskAnalysisRecord>().WithMany().HasForeignKey(item => item.AnalysisId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.Path).IsRequired();
        builder.Property(item => item.Sha256).IsRequired();
        builder.Property(item => item.ReviewStatus).IsRequired();
    }
}

public sealed class TaskAnalysisScheduleConfiguration : IEntityTypeConfiguration<TaskAnalysisScheduleRecord>
{
    public void Configure(EntityTypeBuilder<TaskAnalysisScheduleRecord> builder)
    {
        builder.ToTable("task_analysis_schedule");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
    }
}

public sealed class TaskAnalysisEntryConfiguration : IEntityTypeConfiguration<TaskAnalysisEntryRecord>
{
    public void Configure(EntityTypeBuilder<TaskAnalysisEntryRecord> builder)
    {
        builder.ToTable("task_analysis_entries");
        builder.HasKey(item => new { item.AnalysisId, item.FileId, item.Section, item.Index });
        builder.HasOne<TaskAnalysisFileRecord>().WithMany().HasForeignKey(item => new { item.AnalysisId, item.FileId }).OnDelete(DeleteBehavior.Cascade);
        builder.Property(item => item.Section).IsRequired();
        builder.Property(item => item.SourcePointer).IsRequired();
        builder.Property(item => item.Representation).IsRequired();
        builder.Property(item => item.RepresentationSha256).HasMaxLength(64).IsRequired();
        builder.Property(item => item.ReviewStatus).IsRequired();
        builder.Property(item => item.ReviewNote).HasMaxLength(4000);
    }
}
