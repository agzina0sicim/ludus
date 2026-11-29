using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ludus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class QBittorrentOptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "QBittorrentFirstAndLastFirst",
                table: "DownloadClients",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "QBittorrentSequentialOrder",
                table: "DownloadClients",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "QBittorrentStartPaused",
                table: "DownloadClients",
                type: "INTEGER",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "QBittorrentFirstAndLastFirst",
                table: "DownloadClients");

            migrationBuilder.DropColumn(
                name: "QBittorrentSequentialOrder",
                table: "DownloadClients");

            migrationBuilder.DropColumn(
                name: "QBittorrentStartPaused",
                table: "DownloadClients");
        }
    }
}
