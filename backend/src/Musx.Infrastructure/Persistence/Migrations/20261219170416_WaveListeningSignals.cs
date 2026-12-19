using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Musx.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WaveListeningSignals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Listenings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Ended",
                table: "Listenings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "EntryId",
                table: "Listenings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Explicit",
                table: "Listenings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "LastSoundAt",
                table: "Listenings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "SessionStartedAt",
                table: "Listenings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "Skipped",
                table: "Listenings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_Listenings_UserId_EntryId",
                table: "Listenings",
                columns: new[] { "UserId", "EntryId" });

            migrationBuilder.CreateIndex(
                name: "IX_Listenings_UserId_LastSoundAt",
                table: "Listenings",
                columns: new[] { "UserId", "LastSoundAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Listenings_UserId_SessionStartedAt",
                table: "Listenings",
                columns: new[] { "UserId", "SessionStartedAt" },
                filter: "\"SessionStartedAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Listenings_UserId_EntryId",
                table: "Listenings");

            migrationBuilder.DropIndex(
                name: "IX_Listenings_UserId_LastSoundAt",
                table: "Listenings");

            migrationBuilder.DropIndex(
                name: "IX_Listenings_UserId_SessionStartedAt",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "Category",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "Ended",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "EntryId",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "Explicit",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "LastSoundAt",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "SessionStartedAt",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "Skipped",
                table: "Listenings");
        }
    }
}
