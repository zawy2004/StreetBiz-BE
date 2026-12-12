using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>
/// Mapping of the Mẫu số 1 (Thông tư 68/2025/TT-BTC) additions to household registration:
/// the new BusinessRegistrations / member columns, the business-line catalogue, a registration's
/// business lines and the ward's registration policy. Schema: db/StreetBiz_SQL_Server.sql and
/// migration 20261209090000_Form68HouseholdRegistrationData.
/// </summary>
public partial class StreetBizDbContext
{
    public DbSet<BusinessLineCatalog> BusinessLineCatalog => Set<BusinessLineCatalog>();
    public DbSet<RegistrationBusinessLine> RegistrationBusinessLines => Set<RegistrationBusinessLine>();
    public DbSet<WardRegistrationPolicy> WardRegistrationPolicies => Set<WardRegistrationPolicy>();
    public DbSet<BusinessLocation> BusinessLocations => Set<BusinessLocation>();
    public DbSet<RegistrationIdentityClaim> RegistrationIdentityClaims => Set<RegistrationIdentityClaim>();

    private static void ConfigureHouseholdRegistration(ModelBuilder builder)
    {
        builder.Entity<BusinessRegistration>(entity =>
        {
            entity.Property(e => e.registration_form).HasMaxLength(20);
            entity.Property(e => e.business_name_foreign).HasMaxLength(180);
            entity.Property(e => e.business_name_short).HasMaxLength(60);
            entity.Property(e => e.hq_phone).HasMaxLength(20).IsUnicode(false);
            entity.Property(e => e.current_address).HasMaxLength(300);
            entity.Property(e => e.tax_notice_address).HasMaxLength(300);
            entity.Property(e => e.vat_method).HasMaxLength(20);
            // Bước 2 (migration 20261210090000_HouseholdEntryRoutesAndLocations).
            entity.Property(e => e.entry_route).HasMaxLength(30);
            entity.Property(e => e.household_business_code).HasMaxLength(30);
            entity.Property(e => e.existing_certificate_issuer).HasMaxLength(150);
            // BR-06: one live registration per vendor account, drafts included.
            entity.HasIndex(e => e.vendor_id, "UX_BusinessRegistrations_OneLivePerVendor")
                .IsUnique()
                .HasFilter("([registration_status]<>'REJECTED' AND [registration_status]<>'WITHDRAWN' AND [registration_status]<>'TERMINATED')");
        });

        builder.Entity<BusinessLocation>(entity =>
        {
            entity.ToTable("BusinessLocations");
            entity.HasKey(e => e.location_id);
            entity.Property(e => e.address).HasMaxLength(500);
            entity.Property(e => e.latitude).HasColumnType("decimal(9, 6)");
            entity.Property(e => e.longitude).HasColumnType("decimal(9, 6)");
            entity.Property(e => e.location_status).HasMaxLength(20).HasDefaultValue("PENDING");
            entity.Property(e => e.ward_unit_type)
                .HasMaxLength(20)
                .HasComputedColumnSql("(CONVERT([nvarchar](20),N'WARD'))", true);
            entity.Property(e => e.reviewer_role)
                .HasMaxLength(30)
                .HasComputedColumnSql("(CONVERT([nvarchar](30),N'WARD_AUTHORITY'))", true);
            entity.Property(e => e.review_decision_reason).HasMaxLength(500);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasIndex(e => e.registration_id, "IX_BusinessLocations_Registration");
            entity.HasIndex(e => new { e.ward_unit_id, e.location_status }, "IX_BusinessLocations_WardStatus");
            entity.HasIndex(e => e.registration_id, "UX_BusinessLocations_OneHeadOffice")
                .IsUnique()
                .HasFilter("([is_head_office]=(1))");
            entity.HasOne(d => d.registration)
                .WithMany(r => r.Locations)
                .HasForeignKey(d => d.registration_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_BusinessLocations_Registration");
        });

        builder.Entity<RegistrationIdentityClaim>(entity =>
        {
            entity.ToTable("RegistrationIdentityClaims");
            entity.HasKey(e => e.id_number);
            entity.Property(e => e.id_number).HasMaxLength(12);
            entity.Property(e => e.claimed_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasIndex(e => e.registration_id, "IX_RegistrationIdentityClaims_Registration");
            entity.HasOne(d => d.registration)
                .WithMany(r => r.IdentityClaims)
                .HasForeignKey(d => d.registration_id)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_RegistrationIdentityClaims_Registration");
        });

        builder.Entity<RentalApplication>(entity =>
        {
            entity.HasIndex(e => e.location_id, "IX_RentalApplications_Location");
            entity.HasOne(d => d.location)
                .WithMany(l => l.RentalApplications)
                .HasForeignKey(d => d.location_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_RentalApplications_Location");
        });

        builder.Entity<AddressChangeRequest>(entity =>
        {
            entity.HasIndex(e => e.location_id, "IX_AddressChangeRequests_Location");
            entity.HasOne(d => d.location)
                .WithMany(l => l.AddressChangeRequests)
                .HasForeignKey(d => d.location_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_AddressChangeRequests_Location");
        });

        builder.Entity<BusinessRegistrationHouseholdMember>(entity =>
        {
            entity.Property(e => e.gender).HasMaxLength(10);
            entity.Property(e => e.nationality).HasMaxLength(50);
            entity.Property(e => e.ethnicity).HasMaxLength(50);
            entity.Property(e => e.permanent_address).HasMaxLength(300);
            entity.Property(e => e.current_address).HasMaxLength(300);
            entity.HasIndex(e => e.registration_id, "UX_HouseholdMembers_OneOwner")
                .IsUnique()
                .HasFilter("([is_owner]=(1))");
        });

        builder.Entity<BusinessLineCatalog>(entity =>
        {
            entity.ToTable("BusinessLineCatalog");
            entity.HasKey(e => e.code);
            entity.Property(e => e.code).HasMaxLength(4).IsUnicode(false).IsFixedLength();
            entity.Property(e => e.name).HasMaxLength(300);
            entity.Property(e => e.keywords).HasMaxLength(400);
        });

        builder.Entity<RegistrationBusinessLine>(entity =>
        {
            entity.ToTable("RegistrationBusinessLines");
            entity.HasKey(e => e.line_id);
            entity.Property(e => e.line_code).HasMaxLength(4).IsUnicode(false).IsFixedLength();
            entity.Property(e => e.line_name).HasMaxLength(300);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasIndex(e => e.registration_id, "IX_RegistrationBusinessLines_Registration");
            entity.HasIndex(e => e.registration_id, "UX_RegistrationBusinessLines_OneMain")
                .IsUnique()
                .HasFilter("([is_main]=(1))");
            entity.HasOne(d => d.registration)
                .WithMany(r => r.BusinessLines)
                .HasForeignKey(d => d.registration_id)
                .OnDelete(DeleteBehavior.Cascade)
                .HasConstraintName("FK_RegistrationBusinessLines_Registration");
            entity.HasOne<BusinessLineCatalog>()
                .WithMany()
                .HasForeignKey(d => d.line_code)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_RegistrationBusinessLines_Catalog");
        });

        builder.Entity<WardRegistrationPolicy>(entity =>
        {
            entity.ToTable("WardRegistrationPolicies");
            entity.HasKey(e => e.ward_unit_id);
            entity.Property(e => e.ward_unit_id).ValueGeneratedNever();
            entity.Property(e => e.ward_unit_type)
                .HasMaxLength(20)
                .HasComputedColumnSql("(CONVERT([nvarchar](20),N'WARD'))", true);
            entity.Property(e => e.forbidden_name_words).HasMaxLength(1000);
            entity.Property(e => e.updated_at).HasDefaultValueSql("(sysutcdatetime())");
        });
    }
}
