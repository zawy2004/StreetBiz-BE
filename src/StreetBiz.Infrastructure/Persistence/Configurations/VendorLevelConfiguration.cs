using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>Bước 8: vendor levels 0-5, their history, site inspections and public notices. Schema: db/StreetBiz_SQL_Server.sql.</summary>
public partial class StreetBizDbContext
{
    public DbSet<VendorLevelDefinition> VendorLevelDefinitions => Set<VendorLevelDefinition>();
    public DbSet<VendorLevel> VendorLevels => Set<VendorLevel>();
    public DbSet<LevelEvent> LevelEvents => Set<LevelEvent>();
    public DbSet<SiteInspection> SiteInspections => Set<SiteInspection>();
    public DbSet<PublicNotice> PublicNotices => Set<PublicNotice>();

    private static void ConfigureVendorLevels(ModelBuilder builder)
    {
        builder.Entity<SidewalkSlot>(entity => entity.Property(e => e.is_prime).HasDefaultValue(false));

        builder.Entity<VendorLevelDefinition>(entity =>
        {
            entity.ToTable("VendorLevelDefinitions");
            entity.HasKey(e => e.level);
            entity.Property(e => e.level).ValueGeneratedNever();
            entity.Property(e => e.name).HasMaxLength(100);
            entity.Property(e => e.description).HasMaxLength(500);
            entity.Property(e => e.required_checks).HasMaxLength(1000);
        });

        builder.Entity<VendorLevel>(entity =>
        {
            entity.ToTable("VendorLevels");
            entity.HasKey(e => e.vendor_id);
            entity.Property(e => e.vendor_id).ValueGeneratedNever();
            entity.Property(e => e.updated_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<Vendor>().WithMany().HasForeignKey(e => e.vendor_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_VendorLevels_Vendor");
            entity.HasOne<VendorLevelDefinition>().WithMany().HasForeignKey(e => e.current_level)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_VendorLevels_Level");
        });

        builder.Entity<LevelEvent>(entity =>
        {
            entity.ToTable("LevelEvents");
            entity.HasKey(e => e.id);
            entity.HasIndex(e => new { e.vendor_id, e.created_at }, "IX_LevelEvents_Vendor").IsDescending(false, true);
            entity.Property(e => e.reason_code).HasMaxLength(60);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<Vendor>().WithMany().HasForeignKey(e => e.vendor_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_LevelEvents_Vendor");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.actor_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_LevelEvents_Actor");
        });

        builder.Entity<SiteInspection>(entity =>
        {
            entity.ToTable("SiteInspections");
            entity.HasKey(e => e.id);
            entity.HasIndex(e => new { e.ward_unit_id, e.scheduled_at }, "IX_SiteInspections_Ward_Open").HasFilter("([done_at] IS NULL)");
            entity.HasIndex(e => new { e.vendor_id, e.done_at }, "IX_SiteInspections_Vendor");
            entity.Property(e => e.result).HasMaxLength(10);
            entity.Property(e => e.checklist).HasMaxLength(1000);
            entity.Property(e => e.photos).HasMaxLength(2000);
            entity.Property(e => e.note).HasMaxLength(500);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<Vendor>().WithMany().HasForeignKey(e => e.vendor_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_SiteInspections_Vendor");
            entity.HasOne<AdministrativeUnit>().WithMany().HasForeignKey(e => e.ward_unit_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_SiteInspections_Ward");
            entity.HasOne<BusinessLocation>().WithMany().HasForeignKey(e => e.location_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_SiteInspections_Location");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.inspector_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_SiteInspections_Inspector");
            entity.HasOne<UserAccount>().WithMany().HasForeignKey(e => e.created_by)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_SiteInspections_CreatedBy");
        });

        builder.Entity<PublicNotice>(entity =>
        {
            entity.ToTable("PublicNotices");
            entity.HasKey(e => e.id);
            entity.HasIndex(e => new { e.ward_unit_id, e.ends_at }, "IX_PublicNotices_Ward_Ends");
            entity.HasIndex(e => new { e.vendor_id, e.ends_at }, "IX_PublicNotices_Vendor").IsDescending(false, true);
            entity.Property(e => e.content).HasMaxLength(1000);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.HasOne<Vendor>().WithMany().HasForeignKey(e => e.vendor_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_PublicNotices_Vendor");
            entity.HasOne<AdministrativeUnit>().WithMany().HasForeignKey(e => e.ward_unit_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_PublicNotices_Ward");
            entity.HasOne<SiteInspection>().WithMany().HasForeignKey(e => e.inspection_id)
                .OnDelete(DeleteBehavior.ClientSetNull).HasConstraintName("FK_PublicNotices_Inspection");
        });
    }
}
