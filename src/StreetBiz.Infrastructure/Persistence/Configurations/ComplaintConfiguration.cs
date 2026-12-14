using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>
/// Mapping for complaints against sanction and revocation decisions, the fines given back through
/// the State Treasury, the two-step revocation of a permit and the trail of each evidence upload.
/// Tables and constraints are defined in db/StreetBiz_SQL_Server.sql.
/// </summary>
public partial class StreetBizDbContext
{
    private const string WardType = "(CONVERT([nvarchar](20),N'WARD'))";
    private const string WardAuthorityRole = "(CONVERT([nvarchar](30),N'WARD_AUTHORITY'))";

    private static void ConfigureComplaints(ModelBuilder builder)
    {


        builder.Entity<Violation>(entity =>
        {
            entity.Property(e => e.verification_note).HasMaxLength(2000);
            entity.HasOne(e => e.inspection_scan).WithMany()
                .HasForeignKey(e => e.inspection_scan_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_Violations_InspectionScan");
        });

        builder.Entity<EvidenceCapture>(entity =>
        {
            // INSTEAD OF UPDATE, DELETE: EF only inserts; the declared trigger also keeps EF from a
            // bare OUTPUT clause on the insert.
            entity.ToTable("EvidenceCaptures", table => table.HasTrigger("TR_EvidenceCaptures_AppendOnly"));
            entity.HasKey(e => e.capture_id);
            entity.HasIndex(e => e.file_url, "UQ_EvidenceCaptures_File").IsUnique();
            entity.HasIndex(e => new { e.uploaded_by, e.received_at }, "IX_EvidenceCaptures_Uploader");
            entity.Property(e => e.file_url).HasMaxLength(500);
            entity.Property(e => e.original_sha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            entity.Property(e => e.sha256).HasMaxLength(64).IsUnicode(false).IsFixedLength();
            entity.Property(e => e.uploader_role).HasMaxLength(30);
            entity.Property(e => e.capture_method).HasMaxLength(20);
            entity.Property(e => e.latitude).HasColumnType("decimal(9, 6)");
            entity.Property(e => e.longitude).HasColumnType("decimal(9, 6)");
            entity.Property(e => e.accuracy_meters).HasColumnType("decimal(9, 2)");
            entity.Property(e => e.received_at).HasDefaultValueSql("(sysutcdatetime())");
        });

        builder.Entity<PermitRevocation>(entity =>
        {
            entity.ToTable("PermitRevocations");
            entity.HasKey(e => e.revocation_id);
            entity.HasIndex(e => e.contract_id, "UQ_PermitRevocations_OneOpenPerContract")
                .IsUnique()
                .HasFilter("([revocation_status] IN ('NOTICED','DECIDED'))");
            entity.HasIndex(e => new { e.ward_unit_id, e.revocation_status }, "IX_PermitRevocations_WardStatus");
            entity.Property(e => e.ward_unit_type).HasMaxLength(20).HasComputedColumnSql(WardType, true);
            entity.Property(e => e.noticer_role).HasMaxLength(30).HasComputedColumnSql(WardAuthorityRole, true);
            entity.Property(e => e.decider_role).HasMaxLength(30).HasComputedColumnSql(WardAuthorityRole, true);
            entity.Property(e => e.revocation_kind).HasMaxLength(20);
            entity.Property(e => e.grounds).HasMaxLength(1000);
            entity.Property(e => e.legal_basis).HasMaxLength(500);
            entity.Property(e => e.revocation_status).HasMaxLength(20).HasDefaultValue("NOTICED");
            entity.Property(e => e.noticed_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.explanation_method).HasMaxLength(20).HasDefaultValue("WRITTEN");
            entity.Property(e => e.explanation_text).HasMaxLength(2000);
            entity.Property(e => e.decision_number).HasMaxLength(50);
            entity.Property(e => e.signer_name).HasMaxLength(150);
            entity.Property(e => e.signer_title).HasMaxLength(100);
            entity.Property(e => e.decision_reasoning).HasMaxLength(2000);
            entity.Property(e => e.urgent_reason).HasMaxLength(500);
            entity.Property(e => e.rent_refund_amount).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.deposit_paid).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.outstanding_fees).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.rent_refund_reference).HasMaxLength(100);
            entity.Property(e => e.close_reason).HasMaxLength(1000);
            entity.HasOne(e => e.contract).WithMany()
                .HasForeignKey(e => e.contract_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_PermitRevocations_Contract");
            entity.HasOne(e => e.permit).WithMany()
                .HasForeignKey(e => e.permit_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_PermitRevocations_Permit");
        });

        builder.Entity<SanctionComplaint>(entity =>
        {
            entity.ToTable("SanctionComplaints");
            entity.HasKey(e => e.complaint_id);
            entity.HasIndex(e => e.penalty_id, "UQ_SanctionComplaints_OpenPerPenalty")
                .IsUnique()
                .HasFilter("([penalty_id] IS NOT NULL AND [complaint_status] IN ('SUBMITTED','ACCEPTED'))");
            entity.HasIndex(e => e.revocation_id, "UQ_SanctionComplaints_OpenPerRevocation")
                .IsUnique()
                .HasFilter("([revocation_id] IS NOT NULL AND [complaint_status] IN ('SUBMITTED','ACCEPTED'))");
            entity.HasIndex(e => new { e.ward_unit_id, e.complaint_status }, "IX_SanctionComplaints_WardStatus");
            entity.HasIndex(e => new { e.vendor_id, e.submitted_at }, "IX_SanctionComplaints_Vendor");
            entity.Property(e => e.target_type).HasMaxLength(20);
            entity.Property(e => e.ward_unit_type).HasMaxLength(20).HasComputedColumnSql(WardType, true);
            entity.Property(e => e.acceptor_role).HasMaxLength(30).HasComputedColumnSql(WardAuthorityRole, true);
            entity.Property(e => e.resolver_role).HasMaxLength(30).HasComputedColumnSql(WardAuthorityRole, true);
            entity.Property(e => e.content).HasMaxLength(2000);
            entity.Property(e => e.requested_outcome).HasMaxLength(20);
            entity.Property(e => e.requested_amount).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.attachment_urls).HasMaxLength(2000);
            entity.Property(e => e.complaint_status).HasMaxLength(20).HasDefaultValue("SUBMITTED");
            entity.Property(e => e.submitted_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.acceptance_note).HasMaxLength(1000);
            entity.Property(e => e.dialogue_minutes).HasMaxLength(2000);
            entity.Property(e => e.suspension_decision_number).HasMaxLength(50);
            entity.Property(e => e.outcome).HasMaxLength(20);
            entity.Property(e => e.resolution_decision_number).HasMaxLength(50);
            entity.Property(e => e.resolution_summary).HasMaxLength(2000);
            entity.Property(e => e.amended_amount).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.resolver_name).HasMaxLength(150);
            entity.Property(e => e.resolver_title).HasMaxLength(100);
            entity.HasOne(e => e.penalty).WithMany()
                .HasForeignKey(e => e.penalty_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_SanctionComplaints_Penalty");
            entity.HasOne(e => e.revocation).WithMany(r => r.SanctionComplaints)
                .HasForeignKey(e => e.revocation_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_SanctionComplaints_Revocation");
            entity.HasOne(e => e.vendor).WithMany()
                .HasForeignKey(e => e.vendor_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_SanctionComplaints_Vendor");
        });

        builder.Entity<PenaltyRefund>(entity =>
        {
            entity.ToTable("PenaltyRefunds");
            entity.HasKey(e => e.refund_id);
            entity.HasIndex(e => e.penalty_id, "UQ_PenaltyRefunds_OpenPerPenalty")
                .IsUnique()
                .HasFilter("([refund_status]<>'CONFIRMED')");
            entity.HasIndex(e => new { e.ward_unit_id, e.refund_status }, "IX_PenaltyRefunds_WardStatus");
            entity.HasIndex(e => new { e.vendor_id, e.created_at }, "IX_PenaltyRefunds_Vendor");
            entity.Property(e => e.ward_unit_type).HasMaxLength(20).HasComputedColumnSql(WardType, true);
            entity.Property(e => e.order_recorder_role).HasMaxLength(30).HasComputedColumnSql(WardAuthorityRole, true);
            entity.Property(e => e.treasury_recorder_role).HasMaxLength(30).HasComputedColumnSql(WardAuthorityRole, true);
            entity.Property(e => e.basis_decision_number).HasMaxLength(50);
            entity.Property(e => e.fine_amount).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.late_amount).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.refund_status).HasMaxLength(20).HasDefaultValue("AWAITING_ACCOUNT");
            entity.Property(e => e.account_holder).HasMaxLength(150);
            entity.Property(e => e.account_number).HasMaxLength(50);
            entity.Property(e => e.bank_name).HasMaxLength(150);
            entity.Property(e => e.order_number).HasMaxLength(50);
            entity.Property(e => e.treasury_reference).HasMaxLength(100);
            entity.Property(e => e.dispute_note).HasMaxLength(500);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne(e => e.penalty).WithMany()
                .HasForeignKey(e => e.penalty_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_PenaltyRefunds_Penalty");
            entity.HasOne(e => e.complaint).WithMany()
                .HasForeignKey(e => e.complaint_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_PenaltyRefunds_Complaint");
        });
    }

    public DbSet<EvidenceCapture> EvidenceCaptures => Set<EvidenceCapture>();

    public DbSet<PermitRevocation> PermitRevocations => Set<PermitRevocation>();

    public DbSet<SanctionComplaint> SanctionComplaints => Set<SanctionComplaint>();

    public DbSet<PenaltyRefund> PenaltyRefunds => Set<PenaltyRefund>();
}
