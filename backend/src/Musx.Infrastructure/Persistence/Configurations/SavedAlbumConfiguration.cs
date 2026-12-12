using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class SavedAlbumConfiguration : IEntityTypeConfiguration<SavedAlbum>
{
    public void Configure(EntityTypeBuilder<SavedAlbum> builder)
    {
        builder.HasKey(row => new { row.UserId, row.AlbumKey });
        builder.HasOne<Account>().WithMany().HasForeignKey(row => row.UserId);
        builder.Property(row => row.Sequence).UseIdentityByDefaultColumn();
        builder.Property(row => row.AlbumKey).HasMaxLength(128);
        builder.Property(row => row.Metadata).HasColumnType("jsonb");
    }
}
