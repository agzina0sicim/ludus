using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ludus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RemoveInterfaceLanguage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AppSettings_Language",
                table: "AppSettings");

            migrationBuilder.DropColumn(
                name: "Language",
                table: "AppSettings");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AppSettings_MetadataLanguage",
                table: "AppSettings",
                sql: "length(trim(\"MetadataLanguage\")) BETWEEN 2 AND 16");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_AppSettings_MetadataLanguage",
                table: "AppSettings");

            migrationBuilder.AddColumn<string>(
                name: "Language",
                table: "AppSettings",
                type: "TEXT",
                nullable: false,
                defaultValue: "en");

            migrationBuilder.AddCheckConstraint(
                name: "CK_AppSettings_Language",
                table: "AppSettings",
                sql: "\"Language\" IN ('de', 'en') AND length(trim(\"MetadataLanguage\")) BETWEEN 2 AND 16");
        }
    }
}
