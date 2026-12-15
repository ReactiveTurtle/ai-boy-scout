using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

public sealed class TaskAnalysisRangeConfiguration : IEntityTypeConfiguration<TaskAnalysisRangeRecord>
{
    public void Configure(EntityTypeBuilder<TaskAnalysisRangeRecord> builder)
    {
        builder.ToTable("task_analysis_ranges", table => table.HasCheckConstraint("CK_analysis_range_bounds", "\"Offset\" >= 0 AND \"End\" > \"Offset\" AND \"End\" <= \"TotalCharacters\""));
        builder.HasKey(x => new { x.AnalysisId, x.FileId, x.Offset });
        builder.HasIndex(x => x.PassId);
        builder.HasOne<TaskAnalysisPassRecord>().WithMany().HasForeignKey(x => x.PassId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<TaskAnalysisFileRecord>().WithMany().HasForeignKey(x => new { x.AnalysisId, x.FileId }).OnDelete(DeleteBehavior.Cascade);
        builder.Property(x => x.SourceSha256).HasMaxLength(64).IsRequired();
        builder.Property(x => x.ProjectionSha256).HasMaxLength(64).IsRequired();
    }
}

public sealed class TaskAnalysisReceiptConfiguration : IEntityTypeConfiguration<TaskAnalysisReceiptRecord>
{
    public void Configure(EntityTypeBuilder<TaskAnalysisReceiptRecord> builder)
    {
        builder.ToTable("task_analysis_receipts");
        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.PassId).IsUnique();
        builder.HasIndex(x => new { x.AnalysisId, x.Id });
        builder.HasOne<TaskAnalysisRecord>().WithMany().HasForeignKey(x => x.AnalysisId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne<TaskAnalysisPassRecord>().WithMany().HasForeignKey(x => x.PassId).OnDelete(DeleteBehavior.Cascade);
        builder.Property(x => x.InputSha256).HasMaxLength(64).IsRequired();
    }
}
