using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261221170000_AddExternalContinuations")]
public sealed class AddExternalContinuations : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("external_continuations", columns: table => new
        {
            RequestId = table.Column<Guid>("TEXT", nullable: false), Consumer = table.Column<string>("TEXT", maxLength: 64, nullable: false),
            ProjectId = table.Column<Guid>("TEXT", nullable: false), LinkId = table.Column<Guid>("TEXT", nullable: false),
            SessionId = table.Column<string>("TEXT", maxLength: 200, nullable: false), Directory = table.Column<string>("TEXT", maxLength: 4096, nullable: false),
            ExpectedIdleId = table.Column<string>("TEXT", maxLength: 200, nullable: false), ExpectedAssistantId = table.Column<string>("TEXT", maxLength: 200, nullable: false),
            Text = table.Column<string>("TEXT", maxLength: 8000, nullable: false), NativeMessageId = table.Column<string>("TEXT", maxLength: 80, nullable: false),
            Version = table.Column<string>("TEXT", maxLength: 80, nullable: false), Fingerprint = table.Column<string>("TEXT", maxLength: 64, nullable: false),
            Phase = table.Column<string>("TEXT", maxLength: 16, nullable: false), Code = table.Column<string>("TEXT", maxLength: 80, nullable: false),
            AckFingerprint = table.Column<string>("TEXT", maxLength: 64, nullable: true), AckSource = table.Column<string>("TEXT", maxLength: 16, nullable: true),
            AckAt = table.Column<long>("INTEGER", nullable: true), CreatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false), UpdatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_external_continuations", row => row.RequestId);
            table.CheckConstraint("CK_external_continuations_bounds", "length(Consumer) BETWEEN 1 AND 64 AND length(SessionId) BETWEEN 1 AND 200 AND length(Directory) BETWEEN 1 AND 4096 AND length(ExpectedIdleId) BETWEEN 1 AND 200 AND length(ExpectedAssistantId) BETWEEN 1 AND 200 AND length(Text) BETWEEN 1 AND 8000 AND length(NativeMessageId) BETWEEN 1 AND 80 AND length(Version) BETWEEN 1 AND 80 AND length(Fingerprint) = 64 AND Phase IN ('Recorded','Submitting','Sent','NotSent','Unknown') AND length(Code) BETWEEN 1 AND 80");
        });
        migrationBuilder.CreateIndex("IX_external_continuations_NativeMessageId", "external_continuations", "NativeMessageId", unique: true);
        migrationBuilder.CreateIndex("IX_external_continuations_SessionId_AckFingerprint", "external_continuations", new[] { "SessionId", "AckFingerprint" });
        migrationBuilder.CreateIndex("IX_external_continuations_SessionId_ExpectedIdleId_ExpectedAssistantId", "external_continuations", new[] { "SessionId", "ExpectedIdleId", "ExpectedAssistantId" }, unique: true, filter: "\"Phase\" <> 'NotSent'");
        // The operation tuple cannot be rebound, including by a later monotonic ACK update.
        migrationBuilder.Sql("""
            CREATE TRIGGER external_continuations_immutable BEFORE UPDATE ON external_continuations
            WHEN NEW.RequestId IS NOT OLD.RequestId OR NEW.Consumer IS NOT OLD.Consumer OR NEW.ProjectId IS NOT OLD.ProjectId
            OR NEW.LinkId IS NOT OLD.LinkId OR NEW.SessionId IS NOT OLD.SessionId OR NEW.Directory IS NOT OLD.Directory
            OR NEW.ExpectedIdleId IS NOT OLD.ExpectedIdleId OR NEW.ExpectedAssistantId IS NOT OLD.ExpectedAssistantId
            OR NEW.Text IS NOT OLD.Text OR NEW.NativeMessageId IS NOT OLD.NativeMessageId OR NEW.Version IS NOT OLD.Version
            OR NEW.Fingerprint IS NOT OLD.Fingerprint OR NEW.CreatedAt IS NOT OLD.CreatedAt
            OR (OLD.Phase = 'NotSent' AND (NEW.Phase IS NOT OLD.Phase OR NEW.Code IS NOT OLD.Code OR NEW.AckFingerprint IS NOT OLD.AckFingerprint OR NEW.AckSource IS NOT OLD.AckSource OR NEW.AckAt IS NOT OLD.AckAt))
            BEGIN SELECT RAISE(ABORT, 'Continuation tuple is immutable'); END;
            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("external_continuations");
}
