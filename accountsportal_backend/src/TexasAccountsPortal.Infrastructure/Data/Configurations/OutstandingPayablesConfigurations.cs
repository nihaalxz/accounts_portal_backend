using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TexasAccountsPortal.Domain.Entities;

namespace TexasAccountsPortal.Infrastructure.Data.Configurations
{
    public class OutstandingPayableProfileConfiguration : IEntityTypeConfiguration<OutstandingPayableProfile>
    {
        public void Configure(EntityTypeBuilder<OutstandingPayableProfile> builder)
        {
            builder.ToTable("outstanding_payable_profiles");
            builder.HasKey(p => p.Id);

            builder.Property(p => p.PayableType).IsRequired().HasMaxLength(50);
            builder.Property(p => p.TotalDueAmount).HasColumnType("decimal(19,3)");
            builder.Property(p => p.OpeningPaidAmount).HasColumnType("decimal(19,3)");
            builder.Property(p => p.InstallmentAmount).HasColumnType("decimal(19,3)");
            builder.Property(p => p.Frequency).IsRequired().HasMaxLength(32);
            builder.Property(p => p.Notes).HasMaxLength(1000);
            builder.Property(p => p.RowVersion).IsRowVersion().IsConcurrencyToken();

            builder.HasIndex(p => p.ExpenseHeaderId).IsUnique();
            builder.HasIndex(p => p.PayableType);
            builder.HasIndex(p => p.NextDueDate);

            builder.HasOne(p => p.ExpenseHeader)
                .WithMany()
                .HasForeignKey(p => p.ExpenseHeaderId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }

    public class OutstandingPayableAdjustmentConfiguration : IEntityTypeConfiguration<OutstandingPayableAdjustment>
    {
        public void Configure(EntityTypeBuilder<OutstandingPayableAdjustment> builder)
        {
            builder.ToTable("outstanding_payable_adjustments");
            builder.HasKey(a => a.Id);

            builder.Property(a => a.AdjustmentType).IsRequired().HasMaxLength(32);
            builder.Property(a => a.PreviousDueAmount).HasColumnType("decimal(19,3)");
            builder.Property(a => a.NewDueAmount).HasColumnType("decimal(19,3)");
            builder.Property(a => a.DeltaAmount).HasColumnType("decimal(19,3)");
            builder.Property(a => a.Reason).IsRequired().HasMaxLength(500);

            builder.HasIndex(a => new { a.ExpenseHeaderId, a.CreatedAt });

            builder.HasOne(a => a.ExpenseHeader)
                .WithMany()
                .HasForeignKey(a => a.ExpenseHeaderId)
                .OnDelete(DeleteBehavior.Restrict);
        }
    }
}
