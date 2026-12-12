using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class WaveFeedbackConfiguration : IEntityTypeConfiguration<WaveFeedback>
{
    public void Configure(EntityTypeBuilder<WaveFeedback> builder)
    {
        builder.HasKey(row => new { row.UserId, row.FeedbackId });
        builder.HasOne<Account>().WithMany().HasForeignKey(row => row.UserId);
    }
}
