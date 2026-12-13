using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TexasAccountsPortal.Domain.Entities;

namespace TexasAccountsPortal.Infrastructure.Data.Configurations
{
    public class UserEmailAccountConfiguration : IEntityTypeConfiguration<UserEmailAccount>
    {
        public void Configure(EntityTypeBuilder<UserEmailAccount> builder)
        {
            builder.ToTable("user_email_accounts");
            builder.HasKey(e => e.Id);

            builder.Property(e => e.Provider).IsRequired().HasMaxLength(32);
            builder.Property(e => e.Preset).IsRequired().HasMaxLength(32);
            builder.Property(e => e.EmailAddress).IsRequired().HasMaxLength(255);
            builder.Property(e => e.DisplayName).HasMaxLength(255);
            builder.Property(e => e.ImapHost).HasMaxLength(255);
            builder.Property(e => e.SmtpHost).HasMaxLength(255);

            builder.HasIndex(e => new { e.UserId, e.EmailAddress }).IsUnique();

            builder.HasOne(e => e.User)
                .WithMany()
                .HasForeignKey(e => e.UserId)
                .OnDelete(DeleteBehavior.Cascade);
        }
    }
}
