using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Musx.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class TrackCovers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "CoverUrl",
                table: "Listenings",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CoverUrl",
                table: "CollectionTracks",
                type: "text",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CoverUrl",
                table: "Listenings");

            migrationBuilder.DropColumn(
                name: "CoverUrl",
                table: "CollectionTracks");
        }
    }
}
