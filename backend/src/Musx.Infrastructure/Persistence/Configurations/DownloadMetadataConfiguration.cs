using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class DownloadMetadataConfiguration : IEntityTypeConfiguration<DownloadMetadata>
{
    public void Configure(EntityTypeBuilder<DownloadMetadata> builder)
    {
        builder.HasKey(row => new { row.UserId, row.TrackId });
        builder.HasOne<Account>().WithMany().HasForeignKey(row => row.UserId);
        builder.Property(row => row.Track).HasColumnType("jsonb");
    }
}
