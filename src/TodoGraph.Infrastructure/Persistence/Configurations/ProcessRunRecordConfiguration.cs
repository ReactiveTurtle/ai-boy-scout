using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProcessRunRecordConfiguration : IEntityTypeConfiguration<ProcessRunRecord>
{
    public void Configure(EntityTypeBuilder<ProcessRunRecord> builder)
    {
        builder.ToTable("process_runs", table => table.HasCheckConstraint("CK_process_runs_owner", "(\"ProjectTaskId\" IS NULL) <> (\"WorkspaceId\" IS NULL)"));
        builder.HasKey(run => run.Id);
        builder.Property(run => run.Id).ValueGeneratedNever();
        builder.Property(run => run.ProjectTaskId).IsRequired(false);
        builder.HasIndex(run => run.WorkspaceId).IsUnique().HasFilter("\"Status\" <> 'Superseded'");
        builder.HasOne<TodoGraph.Domain.Projects.RepositoryWorkspace>().WithMany().HasForeignKey(run => run.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(run => run.ProjectTaskId).IsUnique().HasFilter("\"Status\" <> 'Superseded'");
        builder.Property(run => run.ProcessId).IsRequired();
        builder.Property(run => run.ProcessName).IsRequired();
        builder.Property(run => run.Status).HasConversion<string>().IsRequired().IsConcurrencyToken();
    }
}

internal sealed class ProcessRunBlockRecordConfiguration : IEntityTypeConfiguration<ProcessRunBlockRecord>
{
    public void Configure(EntityTypeBuilder<ProcessRunBlockRecord> builder)
    {
        builder.ToTable("process_run_blocks");
        builder.HasKey(block => new { block.ProcessRunId, block.BlockId });
        builder.Property(block => block.Position).IsRequired();
        builder.HasIndex(block => new { block.ProcessRunId, block.Position });
        builder.HasOne<ProcessRunRecord>()
            .WithMany()
            .HasForeignKey(block => block.ProcessRunId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ProcessRunStageRecordConfiguration : IEntityTypeConfiguration<ProcessRunStageRecord>
{
    public void Configure(EntityTypeBuilder<ProcessRunStageRecord> builder)
    {
        builder.ToTable("process_run_stages");
        builder.HasKey(stage => new { stage.ProcessRunId, stage.BlockId, stage.StageId });
        builder.Property(stage => stage.StageHash).HasMaxLength(64).IsRequired();
        builder.Property(stage => stage.Position).IsRequired();
        builder.HasIndex(stage => new { stage.ProcessRunId, stage.BlockId, stage.Position });
        builder.HasOne<ProcessRunBlockRecord>()
            .WithMany()
            .HasForeignKey(stage => new { stage.ProcessRunId, stage.BlockId })
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ProcessStageSnapshotRecord>()
            .WithMany()
            .HasForeignKey(stage => stage.StageHash)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProcessRunStageExecutionRecordConfiguration : IEntityTypeConfiguration<ProcessRunStageExecutionRecord>
{
    public void Configure(EntityTypeBuilder<ProcessRunStageExecutionRecord> builder)
    {
        builder.ToTable("process_run_stage_executions");
        builder.HasKey(execution => execution.Id);
        builder.Property(execution => execution.Id).ValueGeneratedNever();
        builder.Property(execution => execution.ProcessRunId).IsRequired();
        builder.Property(execution => execution.BlockId).IsRequired();
        builder.Property(execution => execution.StageId).IsRequired();
        builder.Property(execution => execution.Sequence).IsRequired();
        builder.Property(execution => execution.ExecutionNumber).IsRequired();
        builder.Property(execution => execution.TimingState).HasConversion<string>();
        builder.HasIndex(execution => new { execution.ProcessRunId, execution.Sequence }).IsUnique();
        builder.HasIndex(execution => new { execution.ProcessRunId, execution.StageId, execution.ExecutionNumber }).IsUnique();
        builder.HasOne<ProcessRunRecord>()
            .WithMany()
            .HasForeignKey(execution => execution.ProcessRunId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ProcessRunStageRecord>()
            .WithMany()
            .HasForeignKey(execution => new { execution.ProcessRunId, execution.BlockId, execution.StageId })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ProcessRunLogEntryRecordConfiguration : IEntityTypeConfiguration<ProcessRunLogEntryRecord>
{
    public void Configure(EntityTypeBuilder<ProcessRunLogEntryRecord> builder)
    {
        builder.ToTable("process_run_log_entries");
        builder.HasKey(entry => new { entry.ProcessRunId, entry.Sequence });
        builder.Property(entry => entry.ProcessRunId).IsRequired();
        builder.Property(entry => entry.Sequence).IsRequired();
        builder.Property(entry => entry.StageExecutionId).IsRequired();
        builder.Property(entry => entry.StageId).IsRequired();
        builder.Property(entry => entry.ExecutionNumber).IsRequired();
        builder.Property(entry => entry.Kind).HasConversion<string>().IsRequired();
        builder.Property(entry => entry.Text).IsRequired();
        builder.HasIndex(entry => entry.StageExecutionId);
        builder.HasOne<ProcessRunStageExecutionRecord>()
            .WithMany()
            .HasForeignKey(entry => entry.StageExecutionId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class ProcessArtifactRecordConfiguration : IEntityTypeConfiguration<ProcessArtifactRecord>
{
    public void Configure(EntityTypeBuilder<ProcessArtifactRecord> builder)
    {
        builder.ToTable("process_artifacts");
        builder.HasKey(artifact => artifact.Id);
        builder.Property(artifact => artifact.Id).ValueGeneratedNever();
        builder.Property(artifact => artifact.ProcessRunId).IsRequired();
        builder.Property(artifact => artifact.Kind).HasConversion<string>().IsRequired();
        builder.Property(artifact => artifact.DocumentType).HasConversion<string>();
        builder.Property(artifact => artifact.Role).HasConversion<string>();
        builder.Property(artifact => artifact.Name).IsRequired();
        builder.Property(artifact => artifact.ContentType).IsRequired();
        builder.Property(artifact => artifact.Content).IsRequired();
        builder.Property(artifact => artifact.SourceSystem).HasMaxLength(64);
        builder.Property(artifact => artifact.SourceId).HasMaxLength(256);
        builder.Property(artifact => artifact.SourceGroupId).HasMaxLength(256);
        builder.Property(artifact => artifact.Status).HasConversion<string>().IsRequired();
        builder.HasIndex(artifact => new { artifact.ProcessRunId, artifact.Kind, artifact.SourceSystem, artifact.SourceId })
            .IsUnique()
            .HasFilter("\"SourceId\" IS NOT NULL");
        builder.HasOne<ProcessRunRecord>()
            .WithMany()
            .HasForeignKey(artifact => artifact.ProcessRunId)
            .OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<ProcessRunStageExecutionRecord>()
            .WithMany()
            .HasForeignKey(artifact => artifact.StageExecutionId)
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ProcessArtifactRecord>()
            .WithMany()
            .HasForeignKey(artifact => artifact.SourceArtifactId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class ProcessStageSnapshotRecordConfiguration : IEntityTypeConfiguration<ProcessStageSnapshotRecord>
{
    public void Configure(EntityTypeBuilder<ProcessStageSnapshotRecord> builder)
    {
        builder.ToTable("process_stage_snapshots");
        builder.HasKey(snapshot => snapshot.Hash);
        builder.Property(snapshot => snapshot.Hash).HasMaxLength(64).ValueGeneratedNever();
        builder.Property(snapshot => snapshot.Model).HasMaxLength(256);
        builder.Property(snapshot => snapshot.Variant).HasMaxLength(128);
        builder.Property(snapshot => snapshot.Title).HasMaxLength(256);
        builder.Property(snapshot => snapshot.Instructions).IsRequired();
        builder.Property(snapshot => snapshot.Role).HasConversion<string>().HasDefaultValue(ProcessStageRole.Standard).IsRequired();
    }
}

internal sealed class ProcessRunLinkCounterRecordConfiguration : IEntityTypeConfiguration<ProcessRunLinkCounterRecord>
{
    public void Configure(EntityTypeBuilder<ProcessRunLinkCounterRecord> builder)
    {
        builder.ToTable("process_run_link_counters");
        builder.HasKey(counter => new { counter.ProcessRunId, counter.BlockId, counter.SourceStageId });
        builder.Property(counter => counter.RepeatCount).IsRequired();
        builder.HasOne<ProcessRunStageRecord>()
            .WithMany()
            .HasForeignKey(counter => new { counter.ProcessRunId, counter.BlockId, StageId = counter.SourceStageId })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
