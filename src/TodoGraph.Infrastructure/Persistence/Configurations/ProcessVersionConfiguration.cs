using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ProcessVersionConfiguration : IEntityTypeConfiguration<ProcessVersionRecord>
{
    public void Configure(EntityTypeBuilder<ProcessVersionRecord> builder)
    {
        builder.ToTable("process_versions");
        builder.HasKey(version => new { version.ProcessId, version.Revision });
        builder.Property(version => version.Origin).HasMaxLength(32).IsRequired();
        builder.Property(version => version.Summary).IsRequired();
        builder.Property(version => version.SourceText).IsRequired();
        builder.HasOne<Process>().WithMany().HasForeignKey(version => version.ProcessId).OnDelete(DeleteBehavior.Cascade);
    }
}
