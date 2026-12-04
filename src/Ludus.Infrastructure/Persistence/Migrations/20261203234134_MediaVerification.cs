using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ludus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class MediaVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_DatRoms_DatGameId_Name",
                table: "DatRoms");

            migrationBuilder.AddColumn<string>(
                name: "ContainerIntegrity",
                table: "GameFiles",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ContentSha1",
                table: "GameFiles",
                type: "TEXT",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "DiscCount",
                table: "GameFiles",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "FileVerificationStatus",
                table: "GameFiles",
                type: "TEXT",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MediaCachePolicy",
                table: "GameFiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MediaEvidence",
                table: "GameFiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ObservedCreationTimeUtc",
                table: "GameFiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ObservedWriteTimeUtc",
                table: "GameFiles",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                table: "DatRoms",
                type: "TEXT",
                maxLength: 64,
                nullable: false,
                defaultValue: "Rom");

            migrationBuilder.CreateIndex(
                name: "IX_GameFiles_ContentSha1",
                table: "GameFiles",
                column: "ContentSha1");

            migrationBuilder.CreateIndex(
                name: "IX_GameFiles_Sha1_Missing",
                table: "GameFiles",
                columns: new[] { "Sha1", "Missing" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_GameFile_ContentSha1",
                table: "GameFiles",
                sql: "\"ContentSha1\" IS NULL OR (length(\"ContentSha1\") = 40 AND \"ContentSha1\" NOT GLOB '*[^0-9a-fA-F]*')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GameFiles_ContainerIntegrity",
                table: "GameFiles",
                sql: "\"ContainerIntegrity\" IN ('Valid', 'Readable', 'Invalid', 'Unchecked', 'Unsupported')");

            migrationBuilder.AddCheckConstraint(
                name: "CK_GameFiles_FileVerificationStatus",
                table: "GameFiles",
                sql: "\"FileVerificationStatus\" IN ('Unverified', 'VerifiedGoodDump', 'Modified')");

            migrationBuilder.CreateIndex(
                name: "IX_DatRoms_DatGameId_Kind_Name",
                table: "DatRoms",
                columns: new[] { "DatGameId", "Kind", "Name" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_DatRoms_Kind",
                table: "DatRoms",
                sql: "\"Kind\" IN ('Rom', 'Disk')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM \"DatRoms\" WHERE \"Kind\" = 'Disk';");
            migrationBuilder.DropIndex(
                name: "IX_GameFiles_ContentSha1",
                table: "GameFiles");

            migrationBuilder.DropIndex(
                name: "IX_GameFiles_Sha1_Missing",
                table: "GameFiles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GameFile_ContentSha1",
                table: "GameFiles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GameFiles_ContainerIntegrity",
                table: "GameFiles");

            migrationBuilder.DropCheckConstraint(
                name: "CK_GameFiles_FileVerificationStatus",
                table: "GameFiles");

            migrationBuilder.DropIndex(
                name: "IX_DatRoms_DatGameId_Kind_Name",
                table: "DatRoms");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DatRoms_Kind",
                table: "DatRoms");

            migrationBuilder.DropColumn(
                name: "ContainerIntegrity",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "ContentSha1",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "DiscCount",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "FileVerificationStatus",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "MediaCachePolicy",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "MediaEvidence",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "ObservedCreationTimeUtc",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "ObservedWriteTimeUtc",
                table: "GameFiles");

            migrationBuilder.DropColumn(
                name: "Kind",
                table: "DatRoms");

            migrationBuilder.CreateIndex(
                name: "IX_DatRoms_DatGameId_Name",
                table: "DatRoms",
                columns: new[] { "DatGameId", "Name" },
                unique: true);
        }
    }
}
