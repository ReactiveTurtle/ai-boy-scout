using Microsoft.EntityFrameworkCore;

namespace GitWorkspaces.Persistence;

internal sealed class StoredGitConnection
{
    public Guid Id { get; set; }
    public string RepositoryKey { get; set; } = "";
    public string ConsumerReference { get; set; } = "";
    public string Kind { get; set; } = "";
    public string ResourceKey { get; set; } = "";
    public string Name { get; set; } = "";
    public string? ObservedHead { get; set; }
    public long ConnectedAt { get; set; }
}

internal sealed class StoredGitConnectionEvent
{
    public long Sequence { get; set; }
    public string RepositoryKey { get; set; } = "";
    public string ConsumerReference { get; set; } = "";
    public Guid RequestId { get; set; }
    public Guid ConnectionId { get; set; }
    public long RecordedAt { get; set; }
}

internal sealed class GitRegistryDbContext(DbContextOptions<GitRegistryDbContext> options) : DbContext(options)
{
    public DbSet<StoredGitConnection> Connections => Set<StoredGitConnection>();
    public DbSet<StoredGitConnectionEvent> Events => Set<StoredGitConnectionEvent>();
    public DbSet<StoredGitCreation> Creations => Set<StoredGitCreation>();
    public DbSet<StoredGitCreationEvidence> CreationEvidence => Set<StoredGitCreationEvidence>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var connection = modelBuilder.Entity<StoredGitConnection>();
        connection.ToTable("git_workspace_connections");
        connection.HasKey(item => item.Id);
        connection.HasIndex(item => new { item.RepositoryKey, item.ConsumerReference, item.Kind, item.ResourceKey }).IsUnique();
        var entry = modelBuilder.Entity<StoredGitConnectionEvent>();
        entry.ToTable("git_workspace_connection_events");
        entry.HasKey(item => item.Sequence);
        entry.HasIndex(item => new { item.RepositoryKey, item.ConsumerReference, item.RequestId }).IsUnique();
        entry.HasOne<StoredGitConnection>().WithMany().HasForeignKey(item => item.ConnectionId).OnDelete(DeleteBehavior.Restrict);
        var creation = modelBuilder.Entity<StoredGitCreation>();
        creation.ToTable("git_workspace_creations");
        creation.HasKey(item => item.Sequence);
        creation.HasAlternateKey(item => item.Id);
        creation.HasIndex(item => new { item.RepositoryKey, item.ConsumerReference, item.RequestId }).IsUnique();
        creation.HasIndex(item => new { item.RepositoryKey, item.State });
        var evidence = modelBuilder.Entity<StoredGitCreationEvidence>();
        evidence.ToTable("git_workspace_creation_evidence");
        evidence.HasKey(item => new { item.RepositoryKey, item.Kind, item.ResourceKey });
        evidence.HasOne<StoredGitCreation>().WithMany().HasForeignKey(item => item.OperationId)
            .HasPrincipalKey(item => item.Id).OnDelete(DeleteBehavior.Restrict);
    }
}
