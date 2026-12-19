using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Musx.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WavePlaybackTiming : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ActivatedAt",
                table: "Listenings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CatalogRecording",
                table: "Listenings",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "MediaDurationMs",
                table: "Listenings",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<long[]>(
                name: "PlayedRangesMs",
                table: "Listenings",
                type: "bigint[]",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ActivatedAt",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "CatalogRecording",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "MediaDurationMs",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "PlayedRangesMs",
                table: "Listenings");
        }
    }
}
