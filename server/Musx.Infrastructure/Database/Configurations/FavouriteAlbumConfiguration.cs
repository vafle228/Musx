using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities.M2M;

namespace Musx.Infrastructure.Database.Configurations;

public class FavouriteAlbumConfiguration : IEntityTypeConfiguration<FavouriteAlbum>
{
    public void Configure(EntityTypeBuilder<FavouriteAlbum> builder)
    {
        builder.HasKey(fa => new { fa.AlbumId, fa.UserId });
        
        builder.HasOne(fa => fa.User)
            .WithMany(u => u.FavouriteAlbums)
            .HasForeignKey(fa => fa.UserId)
            .OnDelete(DeleteBehavior.Cascade);
        
        builder.HasOne(fa => fa.Album)
            .WithMany(a => a.FavouriteFor)
            .HasForeignKey(fa => fa.AlbumId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}