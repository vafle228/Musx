using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Musx.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TasteImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImportedFrom",
                table: "Playlists",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ImportedFrom",
                table: "CollectionTracks",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TasteImports",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Source = table.Column<string>(type: "text", nullable: false),
                    Revision = table.Column<long>(type: "bigint", nullable: false),
                    Collection = table.Column<string>(type: "jsonb", nullable: true),
                    History = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TasteImports", x => new { x.UserId, x.Source });
                    table.ForeignKey(
                        name: "FK_TasteImports_Accounts_UserId",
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
                name: "TasteImports");

            migrationBuilder.DropColumn(
                name: "ImportedFrom",
                table: "Playlists");

            migrationBuilder.DropColumn(
                name: "ImportedFrom",
                table: "CollectionTracks");
        }
    }
}
