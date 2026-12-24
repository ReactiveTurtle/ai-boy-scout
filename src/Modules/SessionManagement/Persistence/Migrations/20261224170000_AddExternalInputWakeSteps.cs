using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261224170000_AddExternalInputWakeSteps")]
public sealed class AddExternalInputWakeSteps : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("external_input_wake_steps", columns: table => new
        {
            SessionId = table.Column<string>("TEXT", maxLength: 200, nullable: false), InputId = table.Column<string>("TEXT", maxLength: 200, nullable: false),
            Step = table.Column<int>("INTEGER", nullable: false), Delivery = table.Column<string>("TEXT", maxLength: 8, nullable: false),
            Revision = table.Column<string>("TEXT", maxLength: 64, nullable: false), Fingerprint = table.Column<string>("TEXT", maxLength: 64, nullable: false),
            Phase = table.Column<string>("TEXT", maxLength: 16, nullable: false), CreatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false), UpdatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false)
        }, constraints: table =>
        {
            table.PrimaryKey("PK_external_input_wake_steps", row => new { row.SessionId, row.InputId, row.Step });
            table.CheckConstraint("CK_external_input_wake_steps_bounds", "Step IN (0,1) AND Delivery IN ('queue','steer')");
            table.ForeignKey("FK_external_input_wake_steps_external_input_wakes", row => new { row.SessionId, row.InputId }, "external_input_wakes", new[] { "SessionId", "InputId" }, onDelete: ReferentialAction.Restrict);
        });
        migrationBuilder.Sql("""
            CREATE TRIGGER external_input_wake_steps_immutable BEFORE UPDATE ON external_input_wake_steps
            WHEN NEW.SessionId IS NOT OLD.SessionId OR NEW.InputId IS NOT OLD.InputId OR NEW.Step IS NOT OLD.Step
            OR NEW.Delivery IS NOT OLD.Delivery OR NEW.Revision IS NOT OLD.Revision OR NEW.Fingerprint IS NOT OLD.Fingerprint OR NEW.CreatedAt IS NOT OLD.CreatedAt
            OR (OLD.Phase IN ('Accepted','NotSent','Unknown') AND NEW.Phase IS NOT OLD.Phase)
            BEGIN SELECT RAISE(ABORT, 'Original input wake step is immutable'); END;
            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("external_input_wake_steps");
}
