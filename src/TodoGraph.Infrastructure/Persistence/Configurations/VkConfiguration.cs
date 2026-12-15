using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class VkSettingsConfiguration : IEntityTypeConfiguration<VkSettingsRecord>
{
    public void Configure(EntityTypeBuilder<VkSettingsRecord> builder)
    {
        builder.ToTable("vk_settings");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
    }
}

internal sealed class VkDeliveryConfiguration : IEntityTypeConfiguration<VkDeliveryRecord>
{
    public void Configure(EntityTypeBuilder<VkDeliveryRecord> builder)
    {
        builder.ToTable("vk_deliveries");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasMaxLength(64);
    }
}

internal sealed class VkInteractionConfiguration : IEntityTypeConfiguration<VkInteractionRecord>
{
    public void Configure(EntityTypeBuilder<VkInteractionRecord> builder)
    {
        builder.ToTable("vk_interactions");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasMaxLength(32);
        builder.HasIndex(item => new { item.ConnectionId, item.PeerId, item.MessageId });
    }
}
