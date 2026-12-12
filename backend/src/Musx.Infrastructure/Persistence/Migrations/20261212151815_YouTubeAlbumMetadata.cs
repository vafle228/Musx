using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Musx.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class YouTubeAlbumMetadata : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Metadata",
                table: "SavedAlbums",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Metadata",
                table: "SavedAlbums");
        }
    }
}
