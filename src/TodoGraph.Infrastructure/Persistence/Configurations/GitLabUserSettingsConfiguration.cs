using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class GitLabUserSettingsConfiguration : IEntityTypeConfiguration<GitLabUserSettingsRecord>
{
    public void Configure(EntityTypeBuilder<GitLabUserSettingsRecord> builder)
    {
        builder.ToTable("gitlab_user_settings");
        builder.HasKey(settings => settings.Id);
        builder.Property(settings => settings.Id).ValueGeneratedNever();
        builder.Property(settings => settings.UserId);
    }
}
