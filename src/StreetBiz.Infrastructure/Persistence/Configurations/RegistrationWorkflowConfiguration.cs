using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>
/// Bước 5 of the household-registration roadmap: reception -> assignment -> review -> decision,
/// the officers' functions, the append-only step log and the supplement requests.
/// Schema: db/StreetBiz_SQL_Server.sql.
/// </summary>
public partial class StreetBizDbContext
{
    public DbSet<WardStaffFunction> WardStaffFunctions => Set<WardStaffFunction>();
    public DbSet<RegistrationReview> RegistrationReviews => Set<RegistrationReview>();
    public DbSet<SupplementRequest> SupplementRequests => Set<SupplementRequest>();
    public DbSet<WardTaxOffice> WardTaxOffices => Set<WardTaxOffice>();
    public DbSet<RegistrationDocument> RegistrationDocuments => Set<RegistrationDocument>();

    private static void ConfigureRegistrationWorkflow(ModelBuilder builder)
    {
        builder.Entity<BusinessRegistration>(entity =>
        {
            entity.HasOne<UserAccount>()
                .WithMany()
                .HasForeignKey(e => e.assigned_to)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_BusinessRegistrations_AssignedTo");
            entity.Property(e => e.certificate_source).HasMaxLength(20);
            entity.Property(e => e.certificate_signed_by).HasMaxLength(200);
            entity.Property(e => e.managing_tax_office).HasMaxLength(200);
            // Bước 7.
            entity.Property(e => e.food_safety_mode).HasMaxLength(20);
            entity.Property(e => e.food_safety_certificate_number).HasMaxLength(50);
            entity.Property(e => e.filer_relationship).HasMaxLength(100);
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.filer_account_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_BusinessRegistrations_Filer");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.owner_account_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_BusinessRegistrations_OwnerAccount");
            entity.HasIndex(e => e.owner_account_id, "IX_BusinessRegistrations_OwnerAccount")
                .HasFilter("([owner_account_id] IS NOT NULL)");
            entity.HasIndex(e => e.household_business_code, "UX_BusinessRegistrations_SimulatedCode")
                .IsUnique()
                .HasFilter("([certificate_source]='SIMULATED')");
        });

        builder.Entity<WardTaxOffice>(entity =>
        {
            entity.ToTable("WardTaxOffices");
            entity.HasKey(e => e.ward_unit_id).HasName("PK_WardTaxOffices");
            entity.Property(e => e.ward_unit_id).ValueGeneratedNever();
            entity.Property(e => e.ward_unit_type).HasMaxLength(20)
                .HasComputedColumnSql("(CONVERT([nvarchar](20),N'WARD'))", true);
            entity.Property(e => e.tax_office_name).HasMaxLength(200);
            entity.Property(e => e.tax_office_address).HasMaxLength(300);
        });

        builder.Entity<RegistrationDocument>(entity =>
        {
            entity.ToTable("RegistrationDocuments");
            entity.HasKey(e => e.document_id);
            entity.HasIndex(e => new { e.registration_id, e.kind }, "IX_RegistrationDocuments_Registration");
            entity.Property(e => e.kind).HasMaxLength(30);
            entity.Property(e => e.file_format).HasMaxLength(4);
            entity.Property(e => e.document_number).HasMaxLength(50);
            entity.Property(e => e.storage_path).HasMaxLength(400);
            entity.Property(e => e.file_name).HasMaxLength(200);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<BusinessRegistration>().WithMany()
                .HasForeignKey(e => e.registration_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_RegistrationDocuments_Registration");
        });

        builder.Entity<WardStaffFunction>(entity =>
        {
            entity.ToTable("WardStaffFunctions");
            entity.HasKey(e => new { e.account_id, e.function_code }).HasName("PK_WardStaffFunctions");
            entity.Property(e => e.account_id).ValueGeneratedNever();
            entity.Property(e => e.function_code).HasMaxLength(20);
            entity.Property(e => e.assigned_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<UserAccount>().WithMany()
                .HasForeignKey(e => e.account_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_WardStaffFunctions_Account");
            entity.HasOne<UserAccount>().WithMany()
                .HasForeignKey(e => e.assigned_by)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_WardStaffFunctions_AssignedBy");
        });

        builder.Entity<RegistrationReview>(entity =>
        {
            // The append-only trigger rejects UPDATE/DELETE; EF needs to know a trigger exists.
            entity.ToTable("RegistrationReviews", table => table.HasTrigger("TR_RegistrationReviews_AppendOnly"));
            entity.HasKey(e => e.review_id);
            entity.HasIndex(e => new { e.registration_id, e.review_id }, "IX_RegistrationReviews_Registration");
            entity.Property(e => e.step).HasMaxLength(20);
            entity.Property(e => e.outcome).HasMaxLength(30);
            entity.Property(e => e.opinion).HasMaxLength(1000);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<BusinessRegistration>().WithMany()
                .HasForeignKey(e => e.registration_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_RegistrationReviews_Registration");
            entity.HasOne<UserAccount>().WithMany()
                .HasForeignKey(e => e.officer_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_RegistrationReviews_Officer");
        });

        builder.Entity<SupplementRequest>(entity =>
        {
            entity.ToTable("SupplementRequests");
            entity.HasKey(e => e.supplement_request_id);
            entity.HasIndex(e => e.registration_id, "IX_SupplementRequests_Open")
                .HasFilter("([resolved_at] IS NULL)");
            entity.Property(e => e.item_code).HasMaxLength(30);
            entity.Property(e => e.item_label).HasMaxLength(200);
            entity.Property(e => e.reason).HasMaxLength(500);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<BusinessRegistration>().WithMany()
                .HasForeignKey(e => e.registration_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_SupplementRequests_Registration");
            entity.HasOne<UserAccount>().WithMany()
                .HasForeignKey(e => e.created_by)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_SupplementRequests_CreatedBy");
        });
    }
}
