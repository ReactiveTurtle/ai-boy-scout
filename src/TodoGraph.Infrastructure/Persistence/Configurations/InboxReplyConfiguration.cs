using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Configurations;

internal sealed class InboxReplyConfiguration : IEntityTypeConfiguration<InboxReplyRecord>
{
    public void Configure(EntityTypeBuilder<InboxReplyRecord> builder)
    {
        builder.ToTable("inbox_replies");
        builder.HasKey(item => item.Id);
        builder.Property(item => item.Id).HasMaxLength(64);
    }
}
