using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ludus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveAppearanceSetting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AppSettings_Theme",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "Theme",
                table: "AppSettings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Theme",
                table: "AppSettings",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "Dark");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AppSettings_Theme",
                table: "AppSettings",
                sql: "\"Theme\" IN ('Light', 'Dark', 'Auto')");
        }
    }
}
