using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class TasteImportConfiguration : IEntityTypeConfiguration<TasteImport>
{
    public void Configure(EntityTypeBuilder<TasteImport> builder)
    {
        builder.HasKey(row => new { row.UserId, row.Source });
        builder.HasOne<Account>().WithMany().HasForeignKey(row => row.UserId);
        builder.Property(row => row.Collection).HasColumnType("jsonb");
        builder.Property(row => row.History).HasColumnType("jsonb");
    }
}
