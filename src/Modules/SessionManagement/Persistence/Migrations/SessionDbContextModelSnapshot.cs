using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
internal sealed class SessionDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.10");
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalInputWakeRetry", entity =>
        {
            foreach (var (name, length) in new[] { ("SessionId", 200), ("InputId", 200), ("Consumer", 64), ("Directory", 4096), ("Revision", 64), ("OriginalFingerprint", 64), ("ApprovalReference", 1024), ("Fingerprint", 64), ("Phase", 16), ("Code", 80) })
                entity.Property<string>(name).IsRequired().HasMaxLength(length).HasColumnType("TEXT");
            entity.Property<Guid>("ProjectId").HasColumnType("TEXT"); entity.Property<Guid>("LinkId").HasColumnType("TEXT");
            entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("TEXT"); entity.Property<DateTimeOffset>("UpdatedAt").HasColumnType("TEXT");
            entity.HasKey("SessionId", "InputId"); entity.ToTable("external_input_wake_retries");
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalInputWakeRetryStep", entity =>
        {
            foreach (var (name, length) in new[] { ("SessionId", 200), ("InputId", 200), ("Delivery", 8), ("Revision", 64), ("Fingerprint", 64), ("Phase", 16) })
                entity.Property<string>(name).IsRequired().HasMaxLength(length).HasColumnType("TEXT");
            entity.Property<int>("Step").HasColumnType("INTEGER"); entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("TEXT"); entity.Property<DateTimeOffset>("UpdatedAt").HasColumnType("TEXT");
            entity.HasKey("SessionId", "InputId", "Step");
            entity.ToTable("external_input_wake_retry_steps", table => table.HasCheckConstraint("CK_external_input_wake_retry_steps_bounds", "Step IN (0,1) AND Delivery IN ('queue','steer')"));
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalInputWakeRetry", entity =>
        {
            entity.HasOne("SessionManagement.Persistence.StoredExternalInputWake", null).WithOne().HasForeignKey("SessionManagement.Persistence.StoredExternalInputWakeRetry", "SessionId", "InputId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalInputWakeRetryStep", entity =>
        {
            entity.HasOne("SessionManagement.Persistence.StoredExternalInputWakeRetry", null).WithMany().HasForeignKey("SessionId", "InputId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalInputWakeStep", entity =>
        {
            foreach (var (name, length) in new[] { ("SessionId", 200), ("InputId", 200), ("Delivery", 8), ("Revision", 64), ("Fingerprint", 64), ("Phase", 16) })
                entity.Property<string>(name).IsRequired().HasMaxLength(length).HasColumnType("TEXT");
            entity.Property<int>("Step").HasColumnType("INTEGER");
            entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("TEXT"); entity.Property<DateTimeOffset>("UpdatedAt").HasColumnType("TEXT");
            entity.HasKey("SessionId", "InputId", "Step");
            entity.ToTable("external_input_wake_steps", table => table.HasCheckConstraint("CK_external_input_wake_steps_bounds", "Step IN (0,1) AND Delivery IN ('queue','steer')"));
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalInputWakeStep", entity =>
        {
            entity.HasOne("SessionManagement.Persistence.StoredExternalInputWake", null).WithMany().HasForeignKey("SessionId", "InputId").OnDelete(DeleteBehavior.Restrict).IsRequired();
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalInputWake", entity =>
        {
            foreach (var (name, length) in new[] { ("SessionId", 200), ("InputId", 200), ("Consumer", 64), ("Directory", 4096), ("Revision", 64), ("Fingerprint", 64), ("Phase", 16), ("Code", 80) })
                entity.Property<string>(name).IsRequired().HasMaxLength(length).HasColumnType("TEXT");
            entity.Property<Guid>("ProjectId").HasColumnType("TEXT"); entity.Property<Guid>("LinkId").HasColumnType("TEXT");
            entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("TEXT"); entity.Property<DateTimeOffset>("UpdatedAt").HasColumnType("TEXT");
            entity.HasKey("SessionId", "InputId"); entity.ToTable("external_input_wakes");
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalContinuation", entity =>
        {
            entity.Property<Guid>("RequestId").ValueGeneratedOnAdd().HasColumnType("TEXT");
            entity.Property<Guid>("ProjectId").HasColumnType("TEXT"); entity.Property<Guid>("LinkId").HasColumnType("TEXT");
            foreach (var (name, length) in new[] { ("Consumer", 64), ("SessionId", 200), ("Directory", 4096), ("ExpectedIdleId", 200), ("ExpectedAssistantId", 200), ("Text", 8000), ("NativeMessageId", 80), ("Version", 80), ("Fingerprint", 64), ("Phase", 16), ("Code", 80) })
                entity.Property<string>(name).IsRequired().HasMaxLength(length).HasColumnType("TEXT");
            entity.Property<string>("AckFingerprint").HasMaxLength(64).HasColumnType("TEXT"); entity.Property<string>("AckSource").HasMaxLength(16).HasColumnType("TEXT");
            entity.Property<long?>("AckAt").HasColumnType("INTEGER"); entity.Property<DateTimeOffset>("CreatedAt").HasColumnType("TEXT"); entity.Property<DateTimeOffset>("UpdatedAt").HasColumnType("TEXT");
            entity.HasKey("RequestId"); entity.HasIndex("NativeMessageId").IsUnique(); entity.HasIndex("SessionId", "AckFingerprint");
            entity.HasIndex("SessionId", "ExpectedIdleId", "ExpectedAssistantId").IsUnique().HasFilter("\"Phase\" <> 'NotSent'");
            entity.ToTable("external_continuations", table => table.HasCheckConstraint("CK_external_continuations_bounds", "length(Consumer) BETWEEN 1 AND 64 AND length(SessionId) BETWEEN 1 AND 200 AND length(Directory) BETWEEN 1 AND 4096 AND length(ExpectedIdleId) BETWEEN 1 AND 200 AND length(ExpectedAssistantId) BETWEEN 1 AND 200 AND length(Text) BETWEEN 1 AND 8000 AND length(NativeMessageId) BETWEEN 1 AND 80 AND length(Version) BETWEEN 1 AND 80 AND length(Fingerprint) = 64 AND Phase IN ('Recorded','Submitting','Sent','NotSent','Unknown') AND length(Code) BETWEEN 1 AND 80"));
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredCoordinatorChat", entity =>
        {
            entity.Property<Guid>("OwnerId").ValueGeneratedOnAdd().HasColumnType("TEXT");
            entity.Property<string>("Consumer").IsRequired().HasColumnType("TEXT");
            entity.Property<Guid>("ProjectId").HasColumnType("TEXT");
            entity.Property<Guid>("RequestId").HasColumnType("TEXT");
            entity.Property<Guid>("ChatId").HasColumnType("TEXT");
            entity.Property<Guid>("LinkId").HasColumnType("TEXT");
            entity.Property<string>("SessionId").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Directory").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Title").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("OriginalPermissions").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("HistoryThroughId").HasColumnType("TEXT");
            entity.Property<string>("InstructionKey").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Instructions").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("State").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Error").HasColumnType("TEXT");
            entity.Property<long?>("DecisionId").HasColumnType("INTEGER");
            entity.Property<int>("DecisionGeneration").HasColumnType("INTEGER");
            entity.Property<bool>("DecisionUndelivered").HasColumnType("INTEGER");
            entity.HasKey("OwnerId"); entity.HasIndex("SessionId").IsUnique(); entity.HasIndex("RequestId").IsUnique();
            entity.ToTable("coordinator_chat_bindings");
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalChat", entity =>
        {
            entity.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("TEXT");
            entity.Property<string>("Consumer").IsRequired().HasColumnType("TEXT");
            entity.Property<Guid>("ProjectId").HasColumnType("TEXT");
            entity.Property<string>("Directory").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("DirectoryKey").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("SessionId").IsRequired().HasColumnType("TEXT");
            entity.HasKey("Id");
            entity.HasIndex("Consumer", "ProjectId", "DirectoryKey", "SessionId").IsUnique();
            entity.ToTable("external_chat_links");
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredExternalChatSend", entity =>
        {
            entity.Property<Guid>("RequestId").ValueGeneratedOnAdd().HasColumnType("TEXT");
            entity.Property<Guid>("LinkId").HasColumnType("TEXT");
            entity.Property<string>("Text").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("State").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Error").HasColumnType("TEXT");
            entity.Property<int>("DecisionGeneration").HasColumnType("INTEGER");
            entity.Property<long?>("DecisionId").HasColumnType("INTEGER");
            entity.Property<bool>("DecisionUndelivered").HasColumnType("INTEGER");
            entity.HasKey("RequestId"); entity.HasIndex("LinkId");
            entity.ToTable("external_chat_sends");
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredChat", entity =>
        {
            entity.Property<Guid>("ChatId").ValueGeneratedOnAdd().HasColumnType("TEXT");
            entity.Property<string>("OpenCodeSessionId").IsRequired().HasColumnType("TEXT");
            entity.HasKey("ChatId");
            entity.HasIndex("OpenCodeSessionId").IsUnique();
            entity.ToTable("chats");
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredSessionCompletion", entity =>
        {
            entity.Property<Guid>("Id").ValueGeneratedOnAdd().HasColumnType("TEXT");
            entity.Property<string>("SessionId").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("IdleMessageId").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Title").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Directory").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Outcome").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Message").IsRequired().HasColumnType("TEXT");
            entity.Property<long>("CompletedAt").HasColumnType("INTEGER");
            entity.Property<Guid?>("NotificationId").HasColumnType("TEXT");
            entity.Property<string>("ReplyText").HasColumnType("TEXT");
            entity.Property<string>("ReplyMessageId").HasColumnType("TEXT");
            entity.Property<long?>("RepliedAt").HasColumnType("INTEGER");
            entity.HasKey("Id");
            entity.HasIndex("SessionId", "IdleMessageId").IsUnique();
            entity.HasIndex("NotificationId").IsUnique();
            entity.ToTable("session_completions");
        });
        modelBuilder.Entity("SessionManagement.Persistence.SessionCompletionCheckpoint", entity =>
        {
            entity.Property<int>("Id").HasColumnType("INTEGER");
            entity.Property<long>("ScannedAt").HasColumnType("INTEGER");
            entity.Property<long>("EnabledAt").HasColumnType("INTEGER");
            entity.HasKey("Id");
            entity.ToTable("session_completion_checkpoint");
        });
        modelBuilder.Entity("SessionManagement.Persistence.StoredUserChatCreation", entity =>
        {
            entity.Property<Guid>("RequestId").ValueGeneratedOnAdd().HasColumnType("TEXT");
            entity.Property<string>("Consumer").IsRequired().HasColumnType("TEXT");
            entity.Property<Guid>("ProjectId").HasColumnType("TEXT");
            entity.Property<string>("Title").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Directory").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Model").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Variant").HasColumnType("TEXT");
            entity.Property<string>("NativeId").IsRequired().HasColumnType("TEXT");
            entity.Property<Guid?>("ChatId").HasColumnType("TEXT");
            entity.Property<string>("State").IsRequired().HasColumnType("TEXT");
            entity.Property<string>("Error").HasColumnType("TEXT");
            entity.Property<int>("DecisionGeneration").HasColumnType("INTEGER");
            entity.Property<long?>("DecisionId").HasColumnType("INTEGER");
            entity.Property<bool>("DecisionUndelivered").HasColumnType("INTEGER");
            entity.Property<bool>("DecisionResolved").HasColumnType("INTEGER");
            entity.HasKey("RequestId");
            entity.HasIndex("NativeId").IsUnique();
            entity.HasIndex("ChatId").IsUnique();
            entity.ToTable("user_chat_creations");
        });
    }
}
