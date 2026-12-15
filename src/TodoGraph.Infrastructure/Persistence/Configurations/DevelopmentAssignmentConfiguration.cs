using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class DevelopmentAssignmentConfiguration : IEntityTypeConfiguration<DevelopmentAssignmentRecord>
{
    public void Configure(EntityTypeBuilder<DevelopmentAssignmentRecord> builder)
    {
        builder.ToTable("development_assignments");
        builder.HasKey(item => item.Id);
        builder.HasIndex(item => new { item.TaskId, item.RequestId }).IsUnique();
        builder.HasIndex(item => new { item.TaskId, item.Id });
        builder.Property(item => item.Kind).IsRequired().HasMaxLength(32);
        builder.Property(item => item.Instruction).IsRequired().HasMaxLength(8000);
        builder.Property(item => item.SourceRevision).HasMaxLength(64);
        builder.Property(item => item.State).HasDefaultValue("Recorded").HasMaxLength(32);
        builder.Property(item => item.Revision).IsConcurrencyToken();
        builder.HasIndex(item => new { item.State, item.Id });
        // Follow the source's existing deletion lifecycle; do not block process/task cleanup.
        builder.HasOne<TaskSupplementRecord>().WithMany().HasForeignKey(item => item.SourceSupplementId).OnDelete(DeleteBehavior.Cascade);
    }
}
