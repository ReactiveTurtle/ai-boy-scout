using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace SessionManagement.Persistence.Migrations;

[DbContext(typeof(SessionDbContext))]
[Migration("20261224160000_AddExternalInputWakes")]
public sealed class AddExternalInputWakes : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable("external_input_wakes", columns: table => new
        {
            SessionId = table.Column<string>("TEXT", maxLength: 200, nullable: false), InputId = table.Column<string>("TEXT", maxLength: 200, nullable: false),
            Consumer = table.Column<string>("TEXT", maxLength: 64, nullable: false), ProjectId = table.Column<Guid>("TEXT", nullable: false), LinkId = table.Column<Guid>("TEXT", nullable: false),
            Directory = table.Column<string>("TEXT", maxLength: 4096, nullable: false), Revision = table.Column<string>("TEXT", maxLength: 64, nullable: false),
            Fingerprint = table.Column<string>("TEXT", maxLength: 64, nullable: false), Phase = table.Column<string>("TEXT", maxLength: 16, nullable: false), Code = table.Column<string>("TEXT", maxLength: 80, nullable: false),
            CreatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false), UpdatedAt = table.Column<DateTimeOffset>("TEXT", nullable: false)
        }, constraints: table => table.PrimaryKey("PK_external_input_wakes", row => new { row.SessionId, row.InputId }));
        migrationBuilder.Sql("""
            CREATE TRIGGER external_input_wakes_immutable BEFORE UPDATE ON external_input_wakes
            WHEN NEW.SessionId IS NOT OLD.SessionId OR NEW.InputId IS NOT OLD.InputId OR NEW.Consumer IS NOT OLD.Consumer
            OR NEW.ProjectId IS NOT OLD.ProjectId OR NEW.LinkId IS NOT OLD.LinkId OR NEW.Directory IS NOT OLD.Directory
            OR NEW.Revision IS NOT OLD.Revision OR NEW.Fingerprint IS NOT OLD.Fingerprint OR NEW.CreatedAt IS NOT OLD.CreatedAt
            OR (OLD.Phase IN ('Accepted','NotSent','Unknown') AND (NEW.Phase IS NOT OLD.Phase OR NEW.Code IS NOT OLD.Code))
            BEGIN SELECT RAISE(ABORT, 'Original input wake is immutable'); END;
            """);
    }
    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable("external_input_wakes");
}
