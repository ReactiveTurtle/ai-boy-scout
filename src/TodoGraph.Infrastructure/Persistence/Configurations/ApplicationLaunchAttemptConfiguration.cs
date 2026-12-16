using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class ApplicationLaunchAttemptConfiguration : IEntityTypeConfiguration<ApplicationLaunchAttemptRecord>
{
    public void Configure(EntityTypeBuilder<ApplicationLaunchAttemptRecord> builder)
    {
        builder.ToTable("application_launch_attempts", table =>
        {
            table.HasCheckConstraint("CK_application_launch_attempts_State",
                "State IN ('Reserved', 'Dispatching', 'Starting', 'Managed', 'Closing', 'Completed', 'Cancelled', 'Unknown')");
            table.HasCheckConstraint("CK_application_launch_attempts_Revisions", "Revision > 0 AND BindingRevision > 0 AND ReceivedHandles >= 0");
        });
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
        builder.Property(item => item.PluginId).IsRequired().HasMaxLength(64);
        builder.Property(item => item.ComponentKey).IsRequired().HasMaxLength(64).HasDefaultValue(string.Empty).UseCollation("NOCASE");
        builder.Property(item => item.ProfileVersion).IsRequired();
        builder.Property(item => item.WorktreePath).IsRequired();
        builder.Property(item => item.IntentJson).IsRequired();
        builder.Property(item => item.RecoveryJson).HasMaxLength(32768);
        builder.Property(item => item.State).IsRequired().HasMaxLength(32);
        builder.Property(item => item.Revision).IsConcurrencyToken();
        builder.HasIndex(item => new { item.ProjectId, item.TaskId, item.ComponentKey }).IsUnique()
            .HasDatabaseName("UX_application_launch_attempts_ActiveOwner")
            .HasFilter("State NOT IN ('Completed', 'Cancelled')");
        builder.HasOne<Project>().WithMany().HasForeignKey(item => item.ProjectId).OnDelete(DeleteBehavior.Cascade);
    }
}
