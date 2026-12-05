using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>
/// Mapping for the money-compliance columns added on top of the scaffold: refunds a household
/// makes by hand, the Treasury details of a fine and the Treasury statement it is checked against,
/// the approval of a ward's receiving account, tax policy calendar fields and the legal basis of
/// fees. Tables and constraints are defined in db/StreetBiz_SQL_Server.sql.
/// </summary>
public partial class StreetBizDbContext
{
    private static void ConfigureFinanceCompliance(ModelBuilder builder)
    {
        ConfigurePayoutChangeRequests(builder);

        builder.Entity<RefundTransaction>(entity =>
        {
            entity.Property(e => e.proof_url).HasMaxLength(500);
            entity.Property(e => e.dispute_note).HasMaxLength(500);
        });

        builder.Entity<PricingZone>(entity => entity.Property(e => e.fee_legal_basis).HasMaxLength(500));
        builder.Entity<ZoneFeeComponent>(entity => entity.Property(e => e.legal_basis).HasMaxLength(300));

        builder.Entity<AdministrativeUnit>(entity =>
        {
            entity.Property(e => e.treasury_account_number).HasMaxLength(50);
            entity.Property(e => e.treasury_account_name).HasMaxLength(150);
            entity.Property(e => e.treasury_bank_name).HasMaxLength(150);
        });

        builder.Entity<Penalty>(entity =>
        {
            entity.Property(e => e.treasury_account_number).HasMaxLength(50);
            entity.Property(e => e.treasury_account_name).HasMaxLength(150);
            entity.Property(e => e.treasury_bank_name).HasMaxLength(150);
            entity.Property(e => e.relief_decision_number).HasMaxLength(50);
            entity.Property(e => e.amount_before_relief).HasColumnType("decimal(18, 0)");
        });

        builder.Entity<PenaltyPaymentReceipt>(entity =>
        {
            entity.HasIndex(e => e.reference, "IX_PenaltyPaymentReceipts_Reference")
                .HasFilter("([reference] IS NOT NULL)");
        });

        builder.Entity<TreasuryStatementImport>(entity =>
        {
            entity.ToTable("TreasuryStatementImports");
            entity.HasKey(e => e.import_id);
            entity.HasIndex(e => new { e.ward_unit_id, e.imported_at }, "IX_TreasuryStatementImports_Ward");
            entity.Property(e => e.ward_unit_type)
                .HasMaxLength(20)
                .HasComputedColumnSql("(CONVERT([nvarchar](20),N'WARD'))", true);
            entity.Property(e => e.importer_role)
                .HasMaxLength(30)
                .HasComputedColumnSql("(CONVERT([nvarchar](30),N'WARD_AUTHORITY'))", true);
            entity.Property(e => e.file_name).HasMaxLength(200);
            entity.Property(e => e.imported_at).HasDefaultValueSql("(sysutcdatetime())");
        });

        builder.Entity<TreasuryStatementLine>(entity =>
        {
            entity.ToTable("TreasuryStatementLines");
            entity.HasKey(e => e.line_id);
            entity.HasIndex(e => new { e.import_id, e.line_no }, "UQ_TreasuryStatementLines_Line").IsUnique();
            entity.HasIndex(e => e.reference, "IX_TreasuryStatementLines_Reference");
            entity.Property(e => e.reference).HasMaxLength(100);
            entity.Property(e => e.decision_number).HasMaxLength(50);
            entity.Property(e => e.amount).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.payer_name).HasMaxLength(150);
            entity.HasOne(e => e.import).WithMany(p => p.TreasuryStatementLines)
                .HasForeignKey(e => e.import_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_TreasuryStatementLines_Import");
        });
    }

    private static void ConfigurePayoutChangeRequests(ModelBuilder builder) =>
        builder.Entity<PayeeAccountChangeRequest>(entity =>
        {
            entity.ToTable("PayeeAccountChangeRequests");
            entity.HasKey(e => e.request_id);
            entity.HasIndex(e => e.ward_unit_id, "UX_PayeeAccountChangeRequests_OnePending")
                .IsUnique()
                .HasFilter("([status]='PENDING')");
            entity.Property(e => e.ward_unit_type)
                .HasMaxLength(20)
                .HasComputedColumnSql("(CONVERT([nvarchar](20),N'WARD'))", true);
            entity.Property(e => e.client_id).HasMaxLength(100);
            entity.Property(e => e.api_key_protected).HasMaxLength(1000);
            entity.Property(e => e.checksum_key_protected).HasMaxLength(1000);
            entity.Property(e => e.bank_name).HasMaxLength(100);
            entity.Property(e => e.account_number).HasMaxLength(50);
            entity.Property(e => e.account_name).HasMaxLength(150);
            entity.Property(e => e.status).HasMaxLength(20).HasDefaultValue("PENDING");
            entity.Property(e => e.requested_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.decision_note).HasMaxLength(500);
        });

    public DbSet<PayeeAccountChangeRequest> PayeeAccountChangeRequests => Set<PayeeAccountChangeRequest>();

    public DbSet<TreasuryStatementImport> TreasuryStatementImports => Set<TreasuryStatementImport>();

    public DbSet<TreasuryStatementLine> TreasuryStatementLines => Set<TreasuryStatementLine>();
}
