using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class TastePreferenceConfiguration : IEntityTypeConfiguration<TastePreference>
{
    public void Configure(EntityTypeBuilder<TastePreference> builder)
    {
        builder.HasKey(row => row.UserId);
        builder.HasOne<Account>().WithOne().HasForeignKey<TastePreference>(row => row.UserId);
        builder.Property(row => row.Revision).IsConcurrencyToken();
        builder.Property(row => row.Confirmed).HasColumnType("jsonb");
        builder.Property(row => row.Draft).HasColumnType("jsonb");
    }
}
