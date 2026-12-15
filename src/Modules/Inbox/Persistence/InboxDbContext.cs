using Microsoft.EntityFrameworkCore;

namespace Inbox.Persistence;

internal sealed class StoredNotification
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public string Source { get; set; } = "";
    public string ExternalId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Message { get; set; } = "";
    public string? SessionId { get; set; }
    public long CreatedAt { get; set; }
    public long? ReadAt { get; set; }
}

internal sealed class InboxDbContext(DbContextOptions<InboxDbContext> options) : DbContext(options)
{
    public DbSet<StoredNotification> Notifications => Set<StoredNotification>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var entry = modelBuilder.Entity<StoredNotification>();
        entry.ToTable("inbox_notifications");
        entry.HasKey(item => item.Sequence);
        entry.HasIndex(item => item.Id).IsUnique();
        entry.HasIndex(item => new { item.Source, item.ExternalId }).IsUnique();
        entry.Property(item => item.Source).IsRequired();
        entry.Property(item => item.ExternalId).IsRequired();
        entry.Property(item => item.Title).IsRequired();
        entry.Property(item => item.Message).IsRequired();
    }
}
