using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Musx.Core.Entities;

namespace Musx.Infrastructure.Persistence.Configurations;

public sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public const string EmailIndex = "IX_Accounts_Email";

    public void Configure(EntityTypeBuilder<Account> builder)
    {
        builder.HasKey(account => account.UserId);
        builder.HasOne(account => account.User).WithOne().HasForeignKey<Account>(account => account.UserId);
        builder.Property(account => account.Email).HasMaxLength(254);
        builder.HasIndex(account => account.Email).IsUnique().HasDatabaseName(EmailIndex);
        builder.Property(account => account.ResetHash).HasMaxLength(64);
        builder.HasIndex(account => account.ResetHash).IsUnique();
        builder.Property(account => account.Theme).HasDefaultValue(Account.DefaultTheme);
        builder.Property(account => account.Material).HasDefaultValue(Account.DefaultMaterial);
        builder.Property(account => account.Accent).HasDefaultValue(Account.DefaultAccent);
    }
}
