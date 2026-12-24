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
    public DbSet<StoredExternalContinuation> ExternalContinuations => Set<StoredExternalContinuation>();
    public DbSet<StoredExternalInputWake> ExternalInputWakes => Set<StoredExternalInputWake>();
    public DbSet<StoredExternalInputWakeStep> ExternalInputWakeSteps => Set<StoredExternalInputWakeStep>();
    public DbSet<StoredExternalInputWakeRetry> ExternalInputWakeRetries => Set<StoredExternalInputWakeRetry>();
    public DbSet<StoredExternalInputWakeRetryStep> ExternalInputWakeRetrySteps => Set<StoredExternalInputWakeRetryStep>();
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
        var continuation = modelBuilder.Entity<StoredExternalContinuation>();
        continuation.ToTable("external_continuations", table => table.HasCheckConstraint("CK_external_continuations_bounds",
            "length(Consumer) BETWEEN 1 AND 64 AND length(SessionId) BETWEEN 1 AND 200 AND length(Directory) BETWEEN 1 AND 4096 AND length(ExpectedIdleId) BETWEEN 1 AND 200 AND length(ExpectedAssistantId) BETWEEN 1 AND 200 AND length(Text) BETWEEN 1 AND 8000 AND length(NativeMessageId) BETWEEN 1 AND 80 AND length(Version) BETWEEN 1 AND 80 AND length(Fingerprint) = 64 AND Phase IN ('Recorded','Submitting','Sent','NotSent','Unknown') AND length(Code) BETWEEN 1 AND 80"));
        continuation.HasKey(item => item.RequestId);
        foreach (var (name, length) in new[] { ("Consumer", 64), ("SessionId", 200), ("Directory", 4096), ("ExpectedIdleId", 200), ("ExpectedAssistantId", 200), ("Text", 8000), ("NativeMessageId", 80), ("Version", 80), ("Fingerprint", 64), ("Phase", 16), ("Code", 80) })
            continuation.Property<string>(name).HasMaxLength(length).IsRequired();
        continuation.Property(item => item.AckFingerprint).HasMaxLength(64);
        continuation.Property(item => item.AckSource).HasMaxLength(16);
        continuation.HasIndex(item => item.NativeMessageId).IsUnique();
        continuation.HasIndex(item => new { item.SessionId, item.ExpectedIdleId, item.ExpectedAssistantId }).IsUnique().HasFilter("\"Phase\" <> 'NotSent'");
        continuation.HasIndex(item => new { item.SessionId, item.AckFingerprint });
        var wake = modelBuilder.Entity<StoredExternalInputWake>();
        wake.ToTable("external_input_wakes");
        wake.HasKey(item => new { item.SessionId, item.InputId });
        var wakeStep = modelBuilder.Entity<StoredExternalInputWakeStep>();
        wakeStep.ToTable("external_input_wake_steps", table => table.HasCheckConstraint("CK_external_input_wake_steps_bounds", "Step IN (0,1) AND Delivery IN ('queue','steer')"));
        wakeStep.HasKey(item => new { item.SessionId, item.InputId, item.Step });
        wakeStep.HasOne<StoredExternalInputWake>().WithMany().HasForeignKey(item => new { item.SessionId, item.InputId }).OnDelete(DeleteBehavior.Restrict);
        foreach (var (name, length) in new[] { ("SessionId", 200), ("InputId", 200), ("Delivery", 8), ("Revision", 64), ("Fingerprint", 64), ("Phase", 16) })
            wakeStep.Property<string>(name).HasMaxLength(length).IsRequired();
        foreach (var (name, length) in new[] { ("SessionId", 200), ("InputId", 200), ("Consumer", 64), ("Directory", 4096), ("Revision", 64), ("Fingerprint", 64), ("Phase", 16), ("Code", 80) })
            wake.Property<string>(name).HasMaxLength(length).IsRequired();
        var retry = modelBuilder.Entity<StoredExternalInputWakeRetry>();
        retry.ToTable("external_input_wake_retries"); retry.HasKey(item => new { item.SessionId, item.InputId });
        retry.HasOne<StoredExternalInputWake>().WithOne().HasForeignKey<StoredExternalInputWakeRetry>(item => new { item.SessionId, item.InputId }).OnDelete(DeleteBehavior.Restrict);
        foreach (var (name, length) in new[] { ("SessionId", 200), ("InputId", 200), ("Consumer", 64), ("Directory", 4096), ("Revision", 64), ("OriginalFingerprint", 64), ("ApprovalReference", 1024), ("Fingerprint", 64), ("Phase", 16), ("Code", 80) })
            retry.Property<string>(name).HasMaxLength(length).IsRequired();
        var retryStep = modelBuilder.Entity<StoredExternalInputWakeRetryStep>();
        retryStep.ToTable("external_input_wake_retry_steps", table => table.HasCheckConstraint("CK_external_input_wake_retry_steps_bounds", "Step IN (0,1) AND Delivery IN ('queue','steer')"));
        retryStep.HasKey(item => new { item.SessionId, item.InputId, item.Step });
        retryStep.HasOne<StoredExternalInputWakeRetry>().WithMany().HasForeignKey(item => new { item.SessionId, item.InputId }).OnDelete(DeleteBehavior.Restrict);
        foreach (var (name, length) in new[] { ("SessionId", 200), ("InputId", 200), ("Delivery", 8), ("Revision", 64), ("Fingerprint", 64), ("Phase", 16) })
            retryStep.Property<string>(name).HasMaxLength(length).IsRequired();
    }
}
