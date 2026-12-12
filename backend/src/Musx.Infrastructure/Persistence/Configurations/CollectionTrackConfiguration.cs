using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class CollectionTrackConfiguration : IEntityTypeConfiguration<CollectionTrack>
{
    public void Configure(EntityTypeBuilder<CollectionTrack> builder)
    {
        builder.HasKey(row => row.Sequence);
        builder.HasOne<Account>().WithMany().HasForeignKey(row => row.UserId);
        builder.HasOne<Playlist>().WithMany()
            .HasForeignKey(row => new { row.UserId, row.PlaylistId })
            .OnDelete(DeleteBehavior.Cascade);

        // NULLS NOT DISTINCT в PostgreSQL не даёт дважды поставить лайк одному треку.
        builder.HasIndex(row => new { row.UserId, row.PlaylistId, row.TrackId })
            .IsUnique().AreNullsDistinct(false);
    }
}
