using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class PlaylistConfiguration : IEntityTypeConfiguration<Playlist>
{
    public void Configure(EntityTypeBuilder<Playlist> builder)
    {
        builder.HasKey(row => new { row.UserId, row.Id });
        builder.HasOne<Account>().WithMany().HasForeignKey(row => row.UserId);
        builder.Property(row => row.Sequence).UseIdentityByDefaultColumn();
        builder.Property(row => row.Name).HasMaxLength(Playlist.NameLimit);
    }
}
