using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ludus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProwlarrIndexerSync : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ScheduledTasks_Kind",
                table: "ScheduledTasks");

            migrationBuilder.AddColumn<int>(
                name: "ProwlarrIndexerId",
                table: "Indexers",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ProwlarrSettings",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    BaseUrl = table.Column<string>(type: "TEXT", maxLength: 2048, nullable: false),
                    ApiKey = table.Column<string>(type: "TEXT", nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "TEXT", nullable: false),
                    Version = table.Column<Guid>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProwlarrSettings", x => x.Id);
                    table.CheckConstraint("CK_ProwlarrSettings_Singleton", "\"Id\" = 1");
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_ScheduledTasks_Kind",
                table: "ScheduledTasks",
                sql: "\"Kind\" IN ('RssSync', 'DownloadRefresh', 'LibraryScan', 'HealthCheck', 'Backup', 'RecyclingCleanup', 'ProwlarrSync')");

            migrationBuilder.CreateIndex(
                name: "IX_Indexers_ProwlarrIndexerId",
                table: "Indexers",
                column: "ProwlarrIndexerId",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM TaskRuns WHERE ScheduledTaskId IN (SELECT Id FROM ScheduledTasks WHERE Kind = 'ProwlarrSync')");
            migrationBuilder.Sql("DELETE FROM ScheduledTasks WHERE Kind = 'ProwlarrSync'");

            migrationBuilder.DropTable(
                name: "ProwlarrSettings");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ScheduledTasks_Kind",
                table: "ScheduledTasks");

            migrationBuilder.DropIndex(
                name: "IX_Indexers_ProwlarrIndexerId",
                table: "Indexers");

            migrationBuilder.DropColumn(
                name: "ProwlarrIndexerId",
                table: "Indexers");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ScheduledTasks_Kind",
                table: "ScheduledTasks",
                sql: "\"Kind\" IN ('RssSync', 'DownloadRefresh', 'LibraryScan', 'HealthCheck', 'Backup', 'RecyclingCleanup')");
        }
    }
}
