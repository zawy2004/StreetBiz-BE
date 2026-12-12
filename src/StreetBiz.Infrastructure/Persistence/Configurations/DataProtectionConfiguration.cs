using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>Bước 10: audit before/after, personal-data access, consent, the post-audit columns.</summary>
public partial class StreetBizDbContext
{
    public DbSet<PersonalDataAccessLog> PersonalDataAccessLogs => Set<PersonalDataAccessLog>();
    public DbSet<ConsentRecord> ConsentRecords => Set<ConsentRecord>();

    private static void ConfigureDataProtection(ModelBuilder builder)
    {
        builder.Entity<AuditLog>(entity =>
        {
            entity.ToTable("AuditLogs", table => table.HasTrigger("TR_AuditLogs_AppendOnly"));
            entity.Property(e => e.ip_address).HasMaxLength(45);
        });

        builder.Entity<BusinessRegistration>(entity =>
        {
            entity.Property(e => e.post_audit_status).HasMaxLength(20);
            entity.Property(e => e.post_audit_note).HasMaxLength(500);
        });

        builder.Entity<PersonalDataAccessLog>(entity =>
        {
            entity.ToTable("PersonalDataAccessLogs");
            entity.HasKey(e => e.id);
            entity.HasIndex(e => new { e.registration_id, e.created_at }, "IX_PersonalDataAccessLogs_Registration").IsDescending(false, true);
            entity.Property(e => e.field_or_file).HasMaxLength(200);
            entity.Property(e => e.purpose).HasMaxLength(500);
            entity.Property(e => e.ip_address).HasMaxLength(45);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.actor_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_PersonalDataAccessLogs_Actor");
            entity.HasOne<BusinessRegistration>().WithMany().HasForeignKey(e => e.registration_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_PersonalDataAccessLogs_Registration");
        });

        builder.Entity<ConsentRecord>(entity =>
        {
            entity.ToTable("ConsentRecords");
            entity.HasKey(e => e.id);
            entity.HasIndex(e => new { e.account_id, e.purpose }, "UX_ConsentRecords_Active").IsUnique().HasFilter("([withdrawn_at] IS NULL)");
            entity.Property(e => e.purpose).HasMaxLength(40);
            entity.Property(e => e.consent_text_version).HasMaxLength(20);
            entity.Property(e => e.granted_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.account_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_ConsentRecords_Account");
        });
    }
}
