using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
internal sealed class SessionDbContextModelSnapshot : ModelSnapshot
{
    protected override void BuildModel(ModelBuilder modelBuilder)
    {
        modelBuilder.HasAnnotation("ProductVersion", "10.0.10");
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
