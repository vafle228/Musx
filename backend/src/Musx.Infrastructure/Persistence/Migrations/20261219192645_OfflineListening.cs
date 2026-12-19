using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Musx.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OfflineListening : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "Offline",
                table: "Listenings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "DownloadMetadata",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    TrackId = table.Column<string>(type: "text", nullable: false),
                    Track = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DownloadMetadata", x => new { x.UserId, x.TrackId });
                    table.ForeignKey(
                        name: "FK_DownloadMetadata_Accounts_UserId",
                        column: x => x.UserId,
                        principalTable: "Accounts",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "DownloadMetadata");

            migrationBuilder.DropColumn(
                name: "Offline",
                table: "Listenings");
        }
    }
}
