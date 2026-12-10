using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>Bước 9: change, suspension, termination, re-issue and withdrawal requests; the registration's history.</summary>
public partial class StreetBizDbContext
{
    public DbSet<RegistrationChangeRequest> RegistrationChangeRequests => Set<RegistrationChangeRequest>();
    public DbSet<RegistrationHistory> RegistrationHistories => Set<RegistrationHistory>();

    private static void ConfigureRegistrationChanges(ModelBuilder builder)
    {
        builder.Entity<BusinessRegistration>(entity =>
        {
            entity.Property(e => e.certificate_change_count).HasDefaultValue(0);
            entity.Property(e => e.certificate_reissue_count).HasDefaultValue(0);
            entity.Property(e => e.owner_name).HasMaxLength(150);
        });

        builder.Entity<RegistrationReview>(entity =>
        {
            entity.HasIndex(e => e.change_request_id, "IX_RegistrationReviews_ChangeRequest").HasFilter("([change_request_id] IS NOT NULL)");
            entity.HasOne<RegistrationChangeRequest>().WithMany().HasForeignKey(e => e.change_request_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_RegistrationReviews_ChangeRequest");
        });

        builder.Entity<RegistrationChangeRequest>(entity =>
        {
            entity.ToTable("RegistrationChangeRequests");
            entity.HasKey(e => e.id);
            entity.HasIndex(e => new { e.registration_id, e.created_at }, "IX_RegistrationChangeRequests_Registration").IsDescending(false, true);
            entity.HasIndex(e => new { e.ward_unit_id, e.status }, "IX_RegistrationChangeRequests_Ward_Status");
            entity.HasIndex(e => new { e.ward_unit_id, e.receipt_number }, "UX_RegistrationChangeRequests_ReceiptNumber")
                .IsUnique().HasFilter("([receipt_number] IS NOT NULL)");
            entity.Property(e => e.kind).HasMaxLength(30);
            entity.Property(e => e.status).HasMaxLength(20).HasDefaultValue("SUBMITTED");
            entity.Property(e => e.receipt_number).HasMaxLength(30);
            entity.Property(e => e.decision_reason).HasMaxLength(500);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<BusinessRegistration>().WithMany().HasForeignKey(e => e.registration_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_RegistrationChangeRequests_Registration");
            entity.HasOne<AdministrativeUnit>().WithMany().HasForeignKey(e => e.ward_unit_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_RegistrationChangeRequests_Ward");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.requested_by)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_RegistrationChangeRequests_RequestedBy");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.decided_by)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_RegistrationChangeRequests_DecidedBy");
        });

        builder.Entity<RegistrationHistory>(entity =>
        {
            entity.ToTable("RegistrationHistory", table => table.HasTrigger("TR_RegistrationHistory_AppendOnly"));
            entity.HasKey(e => e.id);
            entity.HasIndex(e => new { e.registration_id, e.version }, "UQ_RegistrationHistory_Version").IsUnique();
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<BusinessRegistration>().WithMany().HasForeignKey(e => e.registration_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_RegistrationHistory_Registration");
            entity.HasOne<RegistrationChangeRequest>().WithMany().HasForeignKey(e => e.change_request_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_RegistrationHistory_ChangeRequest");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.created_by)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_RegistrationHistory_CreatedBy");
        });
    }
}
