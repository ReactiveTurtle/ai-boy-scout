using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Inbox.Persistence.Migrations;

[DbContext(typeof(InboxDbContext))]
internal sealed class InboxDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.10");
        modelBuilder.Entity("Inbox.Persistence.StoredNotification", entity =>
        {
            entity.Property<long>("Sequence").ValueGeneratedOnAdd().HasColumnType("INTEGER");
            entity.Property<Guid>("Id").HasColumnType("TEXT");
            entity.Property<string>("Source").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("ExternalId").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Title").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Message").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("SessionId").HasColumnType("TEXT");
            entity.Property<long>("CreatedAt").HasColumnType("INTEGER");
            entity.Property<long?>("ReadAt").HasColumnType("INTEGER");
            entity.HasKey("Sequence");
            entity.HasIndex("Id").IsUnique();
            entity.HasIndex("Source", "ExternalId").IsUnique();
            entity.ToTable("inbox_notifications");
        });
    }
}
