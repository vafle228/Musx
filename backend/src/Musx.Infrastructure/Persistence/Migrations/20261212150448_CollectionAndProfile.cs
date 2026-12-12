using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace Musx.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CollectionAndProfile : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Accent",
                table: "Accounts",
                type: "text",
                nullable: false,
                defaultValue: "wave");

            migrationBuilder.AddColumn<string>(
                name: "Material",
                table: "Accounts",
                type: "text",
                nullable: false,
                defaultValue: "auto");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ResetExpiresAt",
                table: "Accounts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ResetHash",
                table: "Accounts",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Theme",
                table: "Accounts",
                type: "text",
                nullable: false,
                defaultValue: "system");

            migrationBuilder.CreateTable(
                name: "Playlists",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Playlists", x => new { x.UserId, x.Id });
                    table.ForeignKey(
                        name: "FK_Playlists_Accounts_UserId",
                        column: x => x.UserId,
                        principalTable: "Accounts",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SavedAlbums",
                columns: table => new
                {
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    AlbumKey = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SavedAlbums", x => new { x.UserId, x.AlbumKey });
                    table.ForeignKey(
                        name: "FK_SavedAlbums_Accounts_UserId",
                        column: x => x.UserId,
                        principalTable: "Accounts",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "CollectionTracks",
                columns: table => new
                {
                    Sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    PlaylistId = table.Column<Guid>(type: "uuid", nullable: true),
                    TrackId = table.Column<string>(type: "text", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Artist = table.Column<string>(type: "text", nullable: false),
                    Kind = table.Column<string>(type: "text", nullable: false),
                    DurationMs = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CollectionTracks", x => x.Sequence);
                    table.ForeignKey(
                        name: "FK_CollectionTracks_Accounts_UserId",
                        column: x => x.UserId,
                        principalTable: "Accounts",
                        principalColumn: "UserId",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CollectionTracks_Playlists_UserId_PlaylistId",
                        columns: x => new { x.UserId, x.PlaylistId },
                        principalTable: "Playlists",
                        principalColumns: new[] { "UserId", "Id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Accounts_ResetHash",
                table: "Accounts",
                column: "ResetHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CollectionTracks_UserId_PlaylistId_TrackId",
                table: "CollectionTracks",
                columns: new[] { "UserId", "PlaylistId", "TrackId" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CollectionTracks");

            migrationBuilder.DropTable(
                name: "SavedAlbums");

            migrationBuilder.DropTable(
                name: "Playlists");

            migrationBuilder.DropIndex(
                name: "IX_Accounts_ResetHash",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "Accent",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "Material",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "ResetExpiresAt",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "ResetHash",
                table: "Accounts");

            migrationBuilder.DropColumn(
                name: "Theme",
                table: "Accounts");
        }
    }
}
