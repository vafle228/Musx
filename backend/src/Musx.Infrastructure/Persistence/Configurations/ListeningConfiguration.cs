using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;
using Musx.Core.Playback;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class ListeningConfiguration : IEntityTypeConfiguration<Listening>
{
    public const string PrimaryKey = "PK_Listenings";

    public void Configure(EntityTypeBuilder<Listening> builder)
    {
        builder.HasKey(row => new { row.UserId, row.PlayId }).HasName(PrimaryKey);
        builder.HasOne<Account>().WithMany().HasForeignKey(row => row.UserId);
        builder.HasIndex(row => new { row.UserId, row.StartedAt, row.PlayId });
        builder.HasIndex(row => new { row.UserId, row.EntryId });
        builder.HasIndex(row => new { row.UserId, row.LastSoundAt });
        builder.HasIndex(row => new { row.UserId, row.SessionStartedAt }).HasFilter("\"SessionStartedAt\" IS NOT NULL");
        builder.Property(row => row.Sample).IsConcurrencyToken();
        builder.Property(row => row.CatalogRecording).HasColumnType("jsonb").HasConversion(
            value => JsonSerializer.Serialize(value, JsonSerializerOptions.Default),
            value => JsonSerializer.Deserialize<Recording>(value, JsonSerializerOptions.Default));
        builder.Property(row => row.Kind).HasDefaultValue(TrackKinds.Uncertain);
    }
}
