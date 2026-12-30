using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using System.Text.Json;
using System.Collections.Generic;
using TexasAccountsPortal.Domain.Entities;
using TexasAccountsPortal.Domain.Enums;

namespace TexasAccountsPortal.Infrastructure.Data.Configurations
{
    public class AccountsUserConfiguration : IEntityTypeConfiguration<AccountsUser>
    {
        public void Configure(EntityTypeBuilder<AccountsUser> builder)
        {
            builder.ToTable("users");
            builder.HasKey(u => u.Id);
            builder.Property(u => u.Email).IsRequired().HasMaxLength(255);
            builder.HasIndex(u => u.Email).IsUnique();
            builder.Property(u => u.PasswordHash).IsRequired().HasMaxLength(255);
            builder.Property(u => u.UserType).HasMaxLength(255);

            builder.Property(u => u.PortalPermissions)
                .HasConversion(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>()
                );
        }
    }

    public class OtherStaffConfiguration : IEntityTypeConfiguration<OtherStaff>
    {
        public void Configure(EntityTypeBuilder<OtherStaff> builder)
        {
            builder.ToTable("other_staffs");
            builder.HasKey(o => o.Id);
            builder.Property(o => o.Name).IsRequired().HasMaxLength(255);
            builder.Property(o => o.Email).HasMaxLength(255);
            builder.Property(o => o.Role).IsRequired().HasMaxLength(100);
            builder.Property(o => o.IsActive).HasDefaultValue(true);
            builder.HasIndex(o => o.IsActive);
            builder.HasIndex(o => o.Name);
        }
    }

    public class HeadDiscountConfiguration : IEntityTypeConfiguration<HeadDiscount>
    {
        public void Configure(EntityTypeBuilder<HeadDiscount> builder)
        {
            builder.ToTable("head_discounts");
            builder.HasKey(d => d.Id);
            builder.Property(d => d.DocumentNumber).IsRequired().HasMaxLength(30);
            builder.HasIndex(d => d.DocumentNumber).IsUnique();

            builder.Property(d => d.RecipientType)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (RecipientType)System.Enum.Parse(typeof(RecipientType), v, true)
                ).HasMaxLength(30);

            builder.Property(d => d.RecipientName).IsRequired().HasMaxLength(255);
            builder.Property(d => d.Amount).HasColumnType("decimal(19,3)");
            builder.Property(d => d.Description).IsRequired().HasMaxLength(500);
            builder.Property(d => d.Reference).HasMaxLength(150);
            builder.Property(d => d.Notes).HasMaxLength(500);
            builder.Property(d => d.RejectionReason).HasMaxLength(500);
            builder.Property(d => d.CorrelationId).HasMaxLength(100);

            builder.Property(d => d.Status)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (FinancialTransactionStatus)System.Enum.Parse(typeof(FinancialTransactionStatus), v, true)
                ).HasMaxLength(30);

            builder.Property(d => d.RowVersion)
                .IsRowVersion()
                .IsConcurrencyToken();

            builder.HasIndex(d => new { d.Status, d.CreatedAt });
            builder.HasIndex(d => new { d.RecipientType, d.RecipientId });
        }
    }

    public class BankConfiguration : IEntityTypeConfiguration<Bank>
    {
        public void Configure(EntityTypeBuilder<Bank> builder)
        {
            builder.ToTable("banks");
            builder.HasKey(b => b.Id);
            builder.Property(b => b.BankName).IsRequired().HasMaxLength(255);
            builder.Property(b => b.AccountNumber).IsRequired().HasMaxLength(255);
            builder.HasIndex(b => b.AccountNumber).IsUnique();
            
            builder.Property(b => b.Balance).HasColumnType("decimal(19,3)");
            builder.Property(b => b.CurrentBalance).HasColumnType("decimal(19,3)");
            builder.Property(b => b.ShowInOperationsPortal).HasDefaultValue(false);
            
            builder.Property(b => b.RowVersion)
                .IsRowVersion()
                .IsConcurrencyToken();

            builder.HasQueryFilter(b => b.DeletedAt == null);
        }
    }

    public class AccountConfiguration : IEntityTypeConfiguration<Account>
    {
        public void Configure(EntityTypeBuilder<Account> builder)
        {
            builder.ToTable("accounts");
            builder.HasKey(a => a.Id);
            builder.Property(a => a.Name).IsRequired().HasMaxLength(255);
            
            builder.Property(a => a.Type)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (AccountType)System.Enum.Parse(typeof(AccountType), v, true)
                ).HasMaxLength(50);

            builder.Property(a => a.LedgerType)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (LedgerType)System.Enum.Parse(typeof(LedgerType), v, true)
                ).HasMaxLength(50);

            builder.Property(a => a.Balance).HasColumnType("decimal(19,3)");
            builder.Property(a => a.CurrentBalance).HasColumnType("decimal(19,3)");

            builder.Property(a => a.RowVersion)
                .IsRowVersion()
                .IsConcurrencyToken();

            builder.HasQueryFilter(a => a.DeletedAt == null);
        }
    }

    public class FinancialTransactionConfiguration : IEntityTypeConfiguration<FinancialTransaction>
    {
        public void Configure(EntityTypeBuilder<FinancialTransaction> builder)
        {
            builder.ToTable("transactions");
            builder.HasKey(t => t.Id);
            builder.Property(t => t.DocumentNumber).HasMaxLength(30);
            builder.HasIndex(t => t.DocumentNumber).IsUnique();

            builder.Property(t => t.TransactionType)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (FinancialTransactionType)System.Enum.Parse(typeof(FinancialTransactionType), v, true)
                ).HasMaxLength(50);

            builder.Property(t => t.PaymentMethod)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (PaymentMethod)System.Enum.Parse(typeof(PaymentMethod), v, true)
                ).HasMaxLength(50);

            builder.Property(t => t.Status)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (FinancialTransactionStatus)System.Enum.Parse(typeof(FinancialTransactionStatus), v, true)
                ).HasMaxLength(50);

            builder.Property(t => t.ReferenceType)
                .HasConversion(
                    v => v.HasValue ? v.Value.ToString().ToLower() : null,
                    v => v != null ? (TransactionReferenceType)System.Enum.Parse(typeof(TransactionReferenceType), v, true) : null
                ).HasMaxLength(50);

            builder.Property(t => t.RecipientType)
                .HasConversion(
                    v => v.HasValue ? v.Value.ToString().ToLower() : null,
                    v => v != null ? (RecipientType)System.Enum.Parse(typeof(RecipientType), v, true) : null
                ).HasMaxLength(50);

            builder.Property(t => t.ReceiptOrigin)
                .HasColumnName("receipt_origin")
                .HasConversion(
                    v => v.HasValue ? v.Value.ToString() : null,
                    v => !string.IsNullOrEmpty(v) ? (ReceiptOrigin)System.Enum.Parse(typeof(ReceiptOrigin), v, true) : null
                ).HasMaxLength(50);

            builder.Property(t => t.Amount).HasColumnType("decimal(19,3)");
            builder.Property(t => t.BalanceAfter).HasColumnType("decimal(19,3)");

            builder.HasIndex(t => t.Status);
            builder.HasIndex(t => t.TransactionType);
            builder.HasIndex(t => new { t.ReferenceType, t.ReferenceId });
            builder.HasIndex(t => new { t.Status, t.TransactionType, t.CreatedAt });
        }
    }

    public class SupplierConfiguration : IEntityTypeConfiguration<Supplier>
    {
        public void Configure(EntityTypeBuilder<Supplier> builder)
        {
            builder.ToTable("suppliers");
            builder.HasKey(s => s.Id);
            builder.Property(s => s.Name).IsRequired().HasMaxLength(255);
            builder.Property(s => s.Code).IsRequired().HasMaxLength(255);
            builder.HasIndex(s => s.Code).IsUnique();

            builder.Property(s => s.Wallet).HasColumnType("decimal(19,3)");
            builder.Property(s => s.IsActive).HasDefaultValue(true);

            builder.Property(s => s.Categories)
                .HasConversion(
                    v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
                    v => JsonSerializer.Deserialize<List<string>>(v, (JsonSerializerOptions?)null) ?? new List<string>()
                );

            builder.Property(s => s.RowVersion)
                .IsRowVersion()
                .IsConcurrencyToken();

            builder.HasQueryFilter(s => s.DeletedAt == null);
        }
    }

    public class AgentConfiguration : IEntityTypeConfiguration<Agent>
    {
        public void Configure(EntityTypeBuilder<Agent> builder)
        {
            builder.ToTable("agents");
            builder.HasKey(a => a.Id);
            builder.Property(a => a.FirstName).IsRequired().HasMaxLength(255);
            builder.Property(a => a.LastName).IsRequired().HasMaxLength(255);
            builder.HasIndex(a => a.SalesmanId);

            builder.Property(a => a.Wallet).HasColumnType("decimal(19,3)");

            builder.Property(a => a.RowVersion)
                .IsRowVersion()
                .IsConcurrencyToken();
        }
    }

    public class BalanceCorrectionConfiguration : IEntityTypeConfiguration<BalanceCorrection>
    {
        public void Configure(EntityTypeBuilder<BalanceCorrection> builder)
        {
            builder.ToTable("balance_corrections");
            builder.HasKey(bc => bc.Id);
            builder.Property(bc => bc.DocumentNumber).HasMaxLength(30);
            builder.HasIndex(bc => bc.DocumentNumber).IsUnique();
            builder.Property(bc => bc.Amount).HasColumnType("decimal(19,3)");
            builder.Property(bc => bc.BalanceAfter).HasColumnType("decimal(19,3)");
            builder.Property(bc => bc.Reason).IsRequired();
        }
    }

    public class ExpenseHeaderConfiguration : IEntityTypeConfiguration<ExpenseHeader>
    {
        public void Configure(EntityTypeBuilder<ExpenseHeader> builder)
        {
            builder.ToTable("payment_categories");
            builder.HasKey(e => e.Id);
            builder.Property(e => e.Name).IsRequired().HasMaxLength(255);
        }
    }

    public class JournalConfiguration : IEntityTypeConfiguration<Journal>
    {
        public void Configure(EntityTypeBuilder<Journal> builder)
        {
            builder.ToTable("journals");
            builder.HasKey(j => j.Id);
            builder.Property(j => j.JournalNumber).IsRequired().HasMaxLength(100);
            builder.Property(j => j.TransferReference).HasMaxLength(255);
            builder.Property(j => j.Amount).HasColumnType("decimal(19,3)");
            builder.Property(j => j.DebitPartyType).IsRequired().HasMaxLength(100);
            builder.Property(j => j.CreditPartyType).IsRequired().HasMaxLength(100);
            builder.Property(j => j.RowVersion).IsRowVersion();
            
            builder.Property(j => j.Status)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (FinancialTransactionStatus)System.Enum.Parse(typeof(FinancialTransactionStatus), v, true)
                ).HasMaxLength(50);

            builder.HasIndex(j => new { j.Status, j.CreatedAt });
        }
    }

    public class SupplierPaymentStatusConfiguration : IEntityTypeConfiguration<SupplierPaymentStatus>
    {
        public void Configure(EntityTypeBuilder<SupplierPaymentStatus> builder)
        {
            builder.ToTable("supplier_payment_statuses");
            builder.HasKey(s => s.Id);
            builder.Property(s => s.ServiceType).IsRequired().HasMaxLength(255);
            builder.Property(s => s.ServiceId).IsRequired().HasMaxLength(255);
        }
    }

    public class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
    {
        public void Configure(EntityTypeBuilder<OutboxMessage> builder)
        {
            builder.ToTable("outbox_messages");
            builder.HasKey(o => o.Id);
            builder.Property(o => o.MessageType).IsRequired().HasMaxLength(255);
            builder.Property(o => o.AggregateType).IsRequired().HasMaxLength(255);
            builder.Property(o => o.AggregateId).IsRequired().HasMaxLength(255);
            builder.Property(o => o.Payload).IsRequired();
            builder.Property(o => o.Status).IsRequired().HasMaxLength(50);
            builder.Property(o => o.CorrelationId).HasMaxLength(255);

            builder.HasIndex(o => new { o.Status, o.AvailableAt });
        }
    }

    public class IdempotencyRecordConfiguration : IEntityTypeConfiguration<IdempotencyRecord>
    {
        public void Configure(EntityTypeBuilder<IdempotencyRecord> builder)
        {
            builder.ToTable("idempotency_records");
            builder.HasKey(i => i.Id);
            builder.Property(i => i.Scope).IsRequired().HasMaxLength(255);
            builder.Property(i => i.Key).IsRequired().HasMaxLength(255);
            builder.Property(i => i.RequestHash).IsRequired().HasMaxLength(255);
            builder.Property(i => i.Status).IsRequired().HasMaxLength(50);

            builder.HasIndex(i => new { i.Scope, i.Key }).IsUnique();
        }
    }

    public class AuditLogConfiguration : IEntityTypeConfiguration<AuditLog>
    {
        public void Configure(EntityTypeBuilder<AuditLog> builder)
        {
            builder.ToTable("audit_logs");
            builder.HasKey(a => a.Id);
            builder.Property(a => a.Action).IsRequired().HasMaxLength(255);
            builder.Property(a => a.EntityType).IsRequired().HasMaxLength(255);
            builder.Property(a => a.EntityId).IsRequired().HasMaxLength(255);
            builder.Property(a => a.CorrelationId).HasMaxLength(255);
        }
    }

    public class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
    {
        public void Configure(EntityTypeBuilder<RefreshToken> builder)
        {
            builder.ToTable("refresh_tokens");
            builder.HasKey(r => r.Id);
            builder.Property(r => r.TokenHash).IsRequired().HasMaxLength(255);
            builder.HasIndex(r => r.TokenHash).IsUnique();
            builder.HasIndex(r => r.UserId);
        }
    }

    public class SupplierPaymentConfiguration : IEntityTypeConfiguration<SupplierPayment>
    {
        public void Configure(EntityTypeBuilder<SupplierPayment> builder)
        {
            builder.ToTable("supplier_payments");
            builder.HasKey(s => s.Id);
            builder.Property(s => s.DocumentNumber).HasMaxLength(30);
            builder.HasIndex(s => s.DocumentNumber).IsUnique();
            builder.Property(s => s.SupplierId).IsRequired(false);
            builder.Property(s => s.IsWalkIn).HasDefaultValue(false);
            builder.Property(s => s.SupplierName).HasMaxLength(200);
            builder.Property(s => s.Amount).HasColumnType("decimal(19,3)");
            builder.Property(s => s.Currency).IsRequired().HasMaxLength(10);
            builder.Property(s => s.SourceType).HasMaxLength(100);
            builder.Property(s => s.ReferenceNumber).HasMaxLength(255);
            builder.Property(s => s.ExternalReference).HasMaxLength(255);
            builder.Property(s => s.ServiceType).HasMaxLength(255);
            builder.Property(s => s.Description).HasMaxLength(500);
            builder.Property(s => s.RejectionReason).HasMaxLength(500);
            builder.Property(s => s.CancellationReason).HasMaxLength(500);
            builder.Property(s => s.CorrelationId).HasMaxLength(255);
            builder.Property(s => s.SalesFeeRowKey).HasMaxLength(36);
            builder.HasIndex(s => s.SalesFeeRowKey).IsUnique().HasDatabaseName("uq_supplier_payments_row_key");
            builder.Property(s => s.NeedsManualReconciliation).HasDefaultValue(false);
            builder.Property(s => s.ReconciliationNote).HasMaxLength(500);

            builder.Property(s => s.PaymentMethod)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (PaymentMethod)System.Enum.Parse(typeof(PaymentMethod), v, true)
                ).HasMaxLength(50);

            builder.Property(s => s.Status)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (FinancialTransactionStatus)System.Enum.Parse(typeof(FinancialTransactionStatus), v, true)
                ).HasMaxLength(50);

            builder.Property(s => s.RowVersion)
                .IsRowVersion()
                .IsConcurrencyToken();

            builder.HasIndex(s => new { s.Status, s.ExternalReference, s.CreatedAt });
        }
    }

    public class PurchaseReturnConfiguration : IEntityTypeConfiguration<PurchaseReturn>
    {
        public void Configure(EntityTypeBuilder<PurchaseReturn> builder)
        {
            builder.ToTable("purchase_returns");
            builder.HasKey(p => p.Id);
            builder.Property(p => p.DocumentNumber).HasMaxLength(30);
            builder.HasIndex(p => p.DocumentNumber).IsUnique();
            builder.Property(p => p.Amount).HasColumnType("decimal(19,3)");
            builder.Property(p => p.Currency).IsRequired().HasMaxLength(10);
            builder.Property(p => p.OriginalPurchaseReference).IsRequired().HasMaxLength(255);
            builder.Property(p => p.ExternalReference).HasMaxLength(255);
            builder.Property(p => p.ServiceType).HasMaxLength(255);
            builder.Property(p => p.Reason).IsRequired().HasMaxLength(500);
            builder.Property(p => p.RejectionReason).HasMaxLength(500);
            builder.Property(p => p.CorrelationId).HasMaxLength(255);
            builder.Property(p => p.DestinationType).HasMaxLength(100);

            builder.Property(p => p.Status)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (FinancialTransactionStatus)System.Enum.Parse(typeof(FinancialTransactionStatus), v, true)
                ).HasMaxLength(50);

            builder.Property(p => p.RowVersion)
                .IsRowVersion()
                .IsConcurrencyToken();

            builder.HasIndex(p => new { p.Status, p.CreatedAt });
        }
    }

    public class SalesReturnConfiguration : IEntityTypeConfiguration<SalesReturn>
    {
        public void Configure(EntityTypeBuilder<SalesReturn> builder)
        {
            builder.ToTable("sales_returns");
            builder.HasKey(s => s.Id);
            builder.Property(s => s.DocumentNumber).HasMaxLength(30);
            builder.HasIndex(s => s.DocumentNumber).IsUnique();
            builder.Property(s => s.Amount).HasColumnType("decimal(19,3)");
            builder.Property(s => s.Currency).IsRequired().HasMaxLength(10);
            builder.Property(s => s.OriginalSaleReference).IsRequired().HasMaxLength(255);
            builder.Property(s => s.ExternalReference).HasMaxLength(255);
            builder.Property(s => s.ServiceType).HasMaxLength(255);
            builder.Property(s => s.Reason).IsRequired().HasMaxLength(500);
            builder.Property(s => s.RejectionReason).HasMaxLength(500);
            builder.Property(s => s.CorrelationId).HasMaxLength(255);
            builder.Property(s => s.SourceType).HasMaxLength(100);

            builder.Property(s => s.RecipientType)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (RecipientType)System.Enum.Parse(typeof(RecipientType), v, true)
                ).HasMaxLength(50);

            builder.Property(s => s.Status)
                .HasConversion(
                    v => v.ToString().ToLower(),
                    v => (FinancialTransactionStatus)System.Enum.Parse(typeof(FinancialTransactionStatus), v, true)
                ).HasMaxLength(50);

            builder.Property(s => s.RowVersion)
                .IsRowVersion()
                .IsConcurrencyToken();

            builder.HasIndex(s => new { s.Status, s.CreatedAt });
        }
    }

    public class PendingApprovalConfiguration : IEntityTypeConfiguration<PendingApproval>
    {
        public void Configure(EntityTypeBuilder<PendingApproval> builder)
        {
            builder.ToTable("pending_approvals");
            builder.HasKey(p => p.Id);
            builder.Property(p => p.DocumentNumber).HasMaxLength(30);
            builder.HasIndex(p => p.DocumentNumber).IsUnique();
            builder.Property(p => p.EntityType).IsRequired().HasMaxLength(50);
            builder.Property(p => p.PayloadJson).IsRequired();
            builder.Property(p => p.SubmittedByName).IsRequired().HasMaxLength(255);
            builder.Property(p => p.Status).IsRequired().HasMaxLength(20);
            builder.Property(p => p.ReviewedByName).HasMaxLength(255);
            
            builder.HasIndex(p => new { p.EntityType, p.Status });
            builder.HasIndex(p => new { p.Status, p.SubmittedAt });
        }
    }

    public class DealCancellationRequestConfiguration : IEntityTypeConfiguration<DealCancellationRequest>
    {
        public void Configure(EntityTypeBuilder<DealCancellationRequest> builder)
        {
            builder.ToTable("deal_cancellation_requests");
            builder.HasKey(d => d.Id);
            builder.Property(d => d.ServiceType).IsRequired().HasMaxLength(50);
            builder.Property(d => d.DocumentNumber).HasMaxLength(100);
            builder.Property(d => d.ClientType).IsRequired().HasMaxLength(30);
            builder.Property(d => d.RecipientName).IsRequired().HasMaxLength(255);
            builder.Property(d => d.SalesmanName).HasMaxLength(255);
            builder.Property(d => d.PayableAmount).HasColumnType("decimal(19,3)");
            builder.Property(d => d.ApprovedSupplierCost).HasColumnType("decimal(19,3)");
            builder.Property(d => d.AdditionalDeduction).HasColumnType("decimal(19,3)");
            builder.Property(d => d.RecreditAmount).HasColumnType("decimal(19,3)");
            builder.Property(d => d.Reason).HasMaxLength(1000);
            builder.Property(d => d.Status).IsRequired().HasMaxLength(30);
            builder.Property(d => d.RequestedByName).IsRequired().HasMaxLength(255);
            builder.Property(d => d.ReviewedByName).HasMaxLength(255);
            builder.Property(d => d.ReviewNote).HasMaxLength(1000);
            builder.Property(d => d.RowVersion).IsRowVersion().IsConcurrencyToken();

            builder.HasIndex(d => new { d.Status, d.RequestedAt });
            builder.HasIndex(d => new { d.ServiceType, d.EntityId });
        }
    }

    public class SupplierPaymentCancellationRequestConfiguration : IEntityTypeConfiguration<SupplierPaymentCancellationRequest>
    {
        public void Configure(EntityTypeBuilder<SupplierPaymentCancellationRequest> builder)
        {
            builder.ToTable("supplier_payment_cancellation_requests");
            builder.HasKey(c => c.Id);
            builder.Property(c => c.DocumentNumber).IsRequired().HasMaxLength(40);
            builder.HasIndex(c => c.DocumentNumber).IsUnique();
            builder.Property(c => c.SupplierPaymentDocumentNumber).HasMaxLength(40);
            builder.Property(c => c.SupplierName).IsRequired().HasMaxLength(255);
            builder.Property(c => c.ServiceType).IsRequired().HasMaxLength(60);
            builder.Property(c => c.ExternalReference).IsRequired().HasMaxLength(255);
            builder.Property(c => c.BookingDocumentNumber).HasMaxLength(100);
            builder.Property(c => c.Amount).HasColumnType("decimal(19,3)");
            builder.Property(c => c.PaymentMethod).IsRequired().HasMaxLength(50);
            builder.Property(c => c.Reason).HasMaxLength(1000);
            builder.Property(c => c.Status).IsRequired().HasMaxLength(30);
            builder.Property(c => c.RequestedByName).IsRequired().HasMaxLength(255);
            builder.Property(c => c.ReviewedByName).HasMaxLength(255);
            builder.Property(c => c.ReviewNote).HasMaxLength(1000);
            builder.Property(c => c.RowVersion).IsRowVersion().IsConcurrencyToken();

            builder.HasIndex(c => new { c.Status, c.RequestedAt });
            builder.HasIndex(c => new { c.SupplierPaymentId, c.Status });
            builder.HasIndex(c => new { c.ServiceType, c.ExternalReference });
        }
    }

    public class AccountsReceiptConfiguration : IEntityTypeConfiguration<AccountsReceipt>
    {
        public void Configure(EntityTypeBuilder<AccountsReceipt> builder)
        {
            builder.ToTable("accounts_receipts");
            builder.HasKey(r => r.Id);
            builder.Property(r => r.ReceiptNumber).HasColumnName("receipt_number").IsRequired().HasMaxLength(100);
            builder.HasIndex(r => r.ReceiptNumber).IsUnique();

            builder.Property(r => r.ReferenceId).HasColumnName("reference_id").IsRequired().HasMaxLength(100);
            builder.HasIndex(r => r.ReferenceId).IsUnique();

            builder.Property(r => r.DestinationType).HasColumnName("destination_type").IsRequired().HasMaxLength(20);
            builder.Property(r => r.DestinationAccountId).HasColumnName("destination_account_id");
            builder.Property(r => r.DestinationBankId).HasColumnName("destination_bank_id");
            builder.Property(r => r.Amount).HasColumnName("amount").HasColumnType("decimal(18,3)");
            builder.Property(r => r.Narration).HasColumnName("narration");
            builder.Property(r => r.PaymentProof).HasColumnName("payment_proof");
            builder.Property(r => r.CreatedByUserId).HasColumnName("created_by_user_id");
            builder.Property(r => r.CreatedAt).HasColumnName("created_at");
            builder.Property(r => r.Status).HasColumnName("status").HasMaxLength(50);
            builder.Property(r => r.ReceiptCategory)
                .HasColumnName("receipt_category")
                .HasMaxLength(50)
                .HasDefaultValue(ReceiptCategory.General)
                .HasConversion(
                    v => v.ToString(),
                    v => (ReceiptCategory)System.Enum.Parse(typeof(ReceiptCategory), v, true));
            builder.Property(r => r.SalesmanId).HasColumnName("salesman_id");
            builder.Property(r => r.SalesmanName).HasColumnName("salesman_name").HasMaxLength(200);
            builder.Property(r => r.ClientType).HasColumnName("client_type").HasMaxLength(50).HasDefaultValue("general");
            builder.Property(r => r.HeadId).HasColumnName("head_id");
            builder.Property(r => r.AgentId).HasColumnName("agent_id");
            builder.Property(r => r.ClientName).HasColumnName("client_name").HasMaxLength(200);
            builder.Property(r => r.SyncStatus).HasColumnName("sync_status").HasMaxLength(50).HasDefaultValue("Synced");
            builder.Property(r => r.SalesPortalReceiptId).HasColumnName("sales_portal_receipt_id").HasMaxLength(100);
            builder.Property(r => r.SalesPortalDocumentNumber).HasColumnName("sales_portal_document_number").HasMaxLength(100);
            builder.Property(r => r.FailureReason).HasColumnName("failure_reason");
            builder.Property(r => r.ReceiptDate).HasColumnName("receipt_date");

            builder.HasOne(r => r.DestinationAccount)
                .WithMany()
                .HasForeignKey(r => r.DestinationAccountId)
                .OnDelete(DeleteBehavior.SetNull);

            builder.HasOne(r => r.DestinationBank)
                .WithMany()
                .HasForeignKey(r => r.DestinationBankId)
                .OnDelete(DeleteBehavior.SetNull);
        }
    }
}

