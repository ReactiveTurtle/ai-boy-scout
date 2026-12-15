using Microsoft.EntityFrameworkCore;

namespace SessionManagement.Persistence;

internal sealed class StoredChat
{
    public Guid ChatId { get; set; }
    public string OpenCodeSessionId { get; set; } = "";
}

internal sealed class SessionDbContext(DbContextOptions<SessionDbContext> options) : DbContext(options)
{
    public DbSet<StoredChat> Chats => Set<StoredChat>();
    public DbSet<StoredUserChatCreation> UserChatCreations => Set<StoredUserChatCreation>();
    public DbSet<StoredSessionCompletion> Completions => Set<StoredSessionCompletion>();
    public DbSet<SessionCompletionCheckpoint> CompletionCheckpoints => Set<SessionCompletionCheckpoint>();
    public DbSet<StoredExternalChat> ExternalChats => Set<StoredExternalChat>();
    public DbSet<StoredExternalChatSend> ExternalChatSends => Set<StoredExternalChatSend>();
    public DbSet<StoredCoordinatorChat> CoordinatorChats => Set<StoredCoordinatorChat>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var chat = modelBuilder.Entity<StoredChat>();
        chat.ToTable("chats");
        chat.HasKey(item => item.ChatId);
        chat.Property(item => item.OpenCodeSessionId).IsRequired();
        chat.HasIndex(item => item.OpenCodeSessionId).IsUnique();
        var creation = modelBuilder.Entity<StoredUserChatCreation>();
        creation.ToTable("user_chat_creations");
        creation.HasKey(item => item.RequestId);
        creation.HasIndex(item => item.NativeId).IsUnique();
        creation.HasIndex(item => item.ChatId).IsUnique();
        var completion = modelBuilder.Entity<StoredSessionCompletion>();
        completion.ToTable("session_completions");
        completion.HasKey(item => item.Id);
        completion.HasIndex(item => new { item.SessionId, item.IdleMessageId }).IsUnique();
        completion.HasIndex(item => item.NotificationId).IsUnique();
        var checkpoint = modelBuilder.Entity<SessionCompletionCheckpoint>();
        checkpoint.ToTable("session_completion_checkpoint");
        checkpoint.HasKey(item => item.Id);
        checkpoint.Property(item => item.Id).ValueGeneratedNever();
        var external = modelBuilder.Entity<StoredExternalChat>();
        external.ToTable("external_chat_links");
        external.HasKey(item => item.Id);
        external.HasIndex(item => new { item.Consumer, item.ProjectId, item.DirectoryKey, item.SessionId }).IsUnique();
        var send = modelBuilder.Entity<StoredExternalChatSend>();
        send.ToTable("external_chat_sends");
        send.HasKey(item => item.RequestId);
        send.HasIndex(item => item.LinkId);
        var coordinator = modelBuilder.Entity<StoredCoordinatorChat>();
        coordinator.ToTable("coordinator_chat_bindings");
        coordinator.HasKey(item => item.OwnerId);
        coordinator.HasIndex(item => item.SessionId).IsUnique();
        coordinator.HasIndex(item => item.RequestId).IsUnique();
    }
}
