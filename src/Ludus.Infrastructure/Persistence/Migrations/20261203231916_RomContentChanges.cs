using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ludus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class RomContentChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTime>(
                name: "ContentChangedAtUtc",
                table: "GameFiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PreviousSha1",
                table: "GameFiles",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_GameFile_PreviousSha1",
                table: "GameFiles",
                sql: "\"PreviousSha1\" IS NULL OR (length(\"PreviousSha1\") = 40 AND \"PreviousSha1\" NOT GLOB '*[^0-9a-fA-F]*')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_GameFile_PreviousSha1",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "ContentChangedAtUtc",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "PreviousSha1",
                table: "GameFiles");
        }
    }
}
