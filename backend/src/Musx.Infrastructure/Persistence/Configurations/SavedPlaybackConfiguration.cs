using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class SavedPlaybackConfiguration : IEntityTypeConfiguration<SavedPlayback>
{
    public const string PrimaryKey = "PK_SavedPlaybacks";

    public void Configure(EntityTypeBuilder<SavedPlayback> builder)
    {
        builder.HasKey(row => row.UserId).HasName(PrimaryKey);
        builder.HasOne<Account>().WithOne().HasForeignKey<SavedPlayback>(row => row.UserId);
        builder.Property(row => row.Snapshot).HasColumnType("jsonb");
    }
}
