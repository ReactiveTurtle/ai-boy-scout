using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class TelegramSettingsConfiguration : IEntityTypeConfiguration<TelegramSettingsRecord>
{
    public void Configure(EntityTypeBuilder<TelegramSettingsRecord> builder)
    {
        builder.ToTable("telegram_settings");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).ValueGeneratedNever();
    }
}

internal sealed class TelegramDeliveryConfiguration : IEntityTypeConfiguration<TelegramDeliveryRecord>
{
    public void Configure(EntityTypeBuilder<TelegramDeliveryRecord> builder)
    {
        builder.ToTable("telegram_deliveries");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasMaxLength(64);
    }
}

internal sealed class TelegramInteractionConfiguration : IEntityTypeConfiguration<TelegramInteractionRecord>
{
    public void Configure(EntityTypeBuilder<TelegramInteractionRecord> builder)
    {
        builder.ToTable("telegram_interactions");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasMaxLength(32);
        builder.HasIndex(item => new { item.BotUsername, item.ChatId, item.MessageId });
    }
}
