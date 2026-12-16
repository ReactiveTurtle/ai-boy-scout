using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoGraph.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddApplicationLaunchRecovery : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RecoveryJson",
                table: "application_launch_attempts",
                type: "TEXT",
                maxLength: 32768,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RecoveryPending",
                table: "application_launch_attempts",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RecoveryJson",
                table: "application_launch_attempts");

            migrationBuilder.DropColumn(
                name: "RecoveryPending",
                table: "application_launch_attempts");
        }
    }
}
