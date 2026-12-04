using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ludus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class LibraryAvailability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Games_Status",
                table: "Games");

            migrationBuilder.AddColumn<string>(
                name: "AvailabilityIssue",
                table: "GameFiles",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Games_Status",
                table: "Games",
                sql: "\"Status\" IN ('Missing', 'Downloading', 'Available', 'Incomplete')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("UPDATE \"Games\" SET \"Status\" = 'Missing' WHERE \"Status\" = 'Incomplete';");
            migrationBuilder.DropCheckConstraint(
                name: "CK_Games_Status",
                table: "Games");

            migrationBuilder.DropColumn(
                name: "AvailabilityIssue",
                table: "GameFiles");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Games_Status",
                table: "Games",
                sql: "\"Status\" IN ('Missing', 'Downloading', 'Available')");
        }
    }
}
