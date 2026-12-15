using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace GitWorkspaces.Persistence.Migrations;

[DbContext(typeof(GitRegistryDbContext))]
internal sealed class GitRegistryDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.10");
        modelBuilder.Entity("GitWorkspaces.Persistence.StoredGitConnection", entity =>
        {
            entity.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("TEXT");
            entity.Property<string>("RepositoryKey").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("ConsumerReference").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Kind").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("ResourceKey").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Name").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("ObservedHead").HasColumnType("TEXT");
            entity.Property<long>("ConnectedAt").HasColumnType("INTEGER");
            entity.HasKey("Id");
            entity.HasIndex("RepositoryKey", "ConsumerReference", "Kind", "ResourceKey").IsUnique();
            entity.ToTable("git_workspace_connections");
        });
        modelBuilder.Entity("GitWorkspaces.Persistence.StoredGitConnectionEvent", entity =>
        {
            entity.Property<long>("Sequence").ValueGeneratedOnAdd().HasColumnType("INTEGER");
            entity.Property<string>("RepositoryKey").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("ConsumerReference").IsRequired().HasColumnType("TEXT");
            entity.Property<Guid>("RequestId").HasColumnType("TEXT");
            entity.Property<Guid>("ConnectionId").HasColumnType("TEXT");
            entity.Property<long>("RecordedAt").HasColumnType("INTEGER");
            entity.HasKey("Sequence");
            entity.HasIndex("ConnectionId");
            entity.HasIndex("RepositoryKey", "ConsumerReference", "RequestId").IsUnique();
            entity.ToTable("git_workspace_connection_events");
        });
        modelBuilder.Entity("GitWorkspaces.Persistence.StoredGitConnectionEvent", entity =>
        {
            entity.HasOne("GitWorkspaces.Persistence.StoredGitConnection", null).WithMany()
                .HasForeignKey("ConnectionId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        });
        modelBuilder.Entity("GitWorkspaces.Persistence.StoredGitCreation", entity =>
        {
            entity.Property<long>("Sequence").ValueGeneratedOnAdd().HasColumnType("INTEGER");
            entity.Property<Guid>("Id").HasColumnType("TEXT");
            entity.Property<string>("RepositoryKey").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("ConsumerReference").IsRequired().HasColumnType("TEXT");
            entity.Property<Guid>("RequestId").HasColumnType("TEXT");
            entity.Property<string>("Branch").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("DirectoryName").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("WorktreePath").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("WorktreeKey").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("StartCommit").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("State").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Message").HasColumnType("TEXT");
            entity.Property<long>("RecordedAt").HasColumnType("INTEGER");
            entity.Property<long?>("ConfirmedAt").HasColumnType("INTEGER");
            entity.HasKey("Sequence");
            entity.HasAlternateKey("Id");
            entity.HasIndex("RepositoryKey", "ConsumerReference", "RequestId").IsUnique();
            entity.HasIndex("RepositoryKey", "State");
            entity.ToTable("git_workspace_creations");
        });
        modelBuilder.Entity("GitWorkspaces.Persistence.StoredGitCreationEvidence", entity =>
        {
            entity.Property<string>("RepositoryKey").HasColumnType("TEXT");
            entity.Property<string>("Kind").HasColumnType("TEXT");
            entity.Property<string>("ResourceKey").HasColumnType("TEXT");
            entity.Property<string>("Name").IsRequired().HasColumnType("TEXT");
            entity.Property<Guid>("OperationId").HasColumnType("TEXT");
            entity.HasKey("RepositoryKey", "Kind", "ResourceKey");
            entity.HasIndex("OperationId");
            entity.ToTable("git_workspace_creation_evidence");
        });
        modelBuilder.Entity("GitWorkspaces.Persistence.StoredGitCreationEvidence", entity =>
        {
            entity.HasOne("GitWorkspaces.Persistence.StoredGitCreation", null).WithMany().HasForeignKey("OperationId")
                .HasPrincipalKey("Id").OnDelete(DeleteBehavior.Restrict).IsRequired();
        });
    }
}
