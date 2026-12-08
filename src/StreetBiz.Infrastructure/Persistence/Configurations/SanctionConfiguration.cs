using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>
/// Mapping for the forms of an administrative sanction added on top of the scaffold: a warning
/// or a fine as the main sanction, a permit suspension for a set time and the exhibits held at
/// the scene and then confiscated or given back. Tables and constraints are defined in
/// db/StreetBiz_SQL_Server.sql.
/// </summary>
public partial class StreetBizDbContext
{
    private static void ConfigureSanctions(ModelBuilder builder)
    {
        builder.Entity<Penalty>(entity =>
        {
            entity.Property(e => e.sanction_form).HasMaxLength(20).HasDefaultValue("FINE");
            entity.Property(e => e.warning_reason).HasMaxLength(500);
            entity.Property(e => e.permit_suspension_reason).HasMaxLength(500);
        });

        builder.Entity<ViolationExhibit>(entity =>
        {
            entity.ToTable("ViolationExhibits");
            entity.HasKey(e => e.exhibit_id);
            entity.HasIndex(e => e.violation_id, "IX_ViolationExhibits_Violation");
            entity.Property(e => e.description).HasMaxLength(300);
            entity.Property(e => e.quantity).HasColumnType("decimal(18, 2)");
            entity.Property(e => e.unit).HasMaxLength(30);
            entity.Property(e => e.photo_url).HasMaxLength(500);
            entity.Property(e => e.condition_note).HasMaxLength(300);
            entity.Property(e => e.hold_ground).HasMaxLength(20);
            entity.Property(e => e.unsealed_reason).HasMaxLength(300);
            entity.Property(e => e.witness_name).HasMaxLength(150);
            entity.Property(e => e.hold_decision_number).HasMaxLength(50);
            entity.Property(e => e.hold_decider_role)
                .HasMaxLength(30)
                .HasComputedColumnSql("(CONVERT([nvarchar](30),N'WARD_AUTHORITY'))", true);
            entity.Property(e => e.hold_extension_ground).HasMaxLength(30);
            entity.Property(e => e.hold_extension_decision_number).HasMaxLength(50);
            entity.Property(e => e.hold_extension_reason).HasMaxLength(500);
            entity.Property(e => e.exhibit_status).HasMaxLength(20).HasDefaultValue("HELD");
            entity.Property(e => e.held_at).HasDefaultValueSql("(sysutcdatetime())");
            entity.Property(e => e.holder_role)
                .HasMaxLength(30)
                .HasComputedColumnSql("(CONVERT([nvarchar](30),N'WARD_AUTHORITY'))", true);
            entity.Property(e => e.resolver_role)
                .HasMaxLength(30)
                .HasComputedColumnSql("(CONVERT([nvarchar](30),N'WARD_AUTHORITY'))", true);
            entity.Property(e => e.resolution_note).HasMaxLength(500);
            entity.HasOne(e => e.violation).WithMany(v => v.ViolationExhibits)
                .HasForeignKey(e => e.violation_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_ViolationExhibits_Violation");
        });
    }

    public DbSet<ViolationExhibit> ViolationExhibits => Set<ViolationExhibit>();
}
