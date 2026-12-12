using Microsoft.EntityFrameworkCore;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence;

/// <summary>
/// Bước 4 of the household-registration roadmap: the registration fee paid online, the receipt
/// number and due date given at reception, and the working calendar. Schema: db/StreetBiz_SQL_Server.sql.
/// </summary>
public partial class StreetBizDbContext
{
    public DbSet<WorkingCalendarHoliday> WorkingCalendarHolidays => Set<WorkingCalendarHoliday>();
    public DbSet<RegistrationReceiptCounter> RegistrationReceiptCounters => Set<RegistrationReceiptCounter>();

    private static void ConfigureRegistrationProcedure(ModelBuilder builder)
    {
        builder.Entity<BusinessRegistration>(entity =>
        {
            entity.Property(e => e.receipt_number).HasMaxLength(30);
            entity.HasIndex(e => new { e.ward_unit_id, e.receipt_number }, "UX_BusinessRegistrations_Receipt")
                .IsUnique()
                .HasFilter("([receipt_number] IS NOT NULL)");
            entity.HasIndex(e => new { e.ward_unit_id, e.due_date }, "IX_BusinessRegistrations_Due")
                .HasFilter("([due_date] IS NOT NULL)");
            entity.HasOne<PaymentTransaction>()
                .WithMany()
                .HasForeignKey(e => e.fee_payment_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_BusinessRegistrations_FeePayment");
        });

        builder.Entity<PaymentTransaction>(entity =>
        {
            entity.HasIndex(e => e.registration_id, "IX_PaymentTransactions_Registration")
                .HasFilter("([registration_id] IS NOT NULL)");
            entity.HasOne(d => d.registration).WithMany()
                .HasForeignKey(d => d.registration_id)
                .OnDelete(DeleteBehavior.ClientSetNull)
                .HasConstraintName("FK_PaymentTransactions_Registration");
        });

        builder.Entity<WardRegistrationPolicy>(entity =>
        {
            entity.Property(e => e.registration_fee_amount).HasColumnType("decimal(18, 0)");
            entity.Property(e => e.processing_days).HasDefaultValue(3);
            entity.Property(e => e.street_food_max_labor).HasDefaultValue(3);
        });

        builder.Entity<WorkingCalendarHoliday>(entity =>
        {
            entity.ToTable("WorkingCalendarHolidays");
            entity.HasKey(e => e.calendar_date).HasName("PK_WorkingCalendarHolidays");
            entity.Property(e => e.label).HasMaxLength(150);
            entity.Property(e => e.created_at).HasDefaultValueSql("(sysutcdatetime())");
        });

        builder.Entity<RegistrationReceiptCounter>(entity =>
        {
            entity.ToTable("RegistrationReceiptCounters");
            entity.HasKey(e => new { e.ward_unit_id, e.receipt_day }).HasName("PK_RegistrationReceiptCounters");
            entity.Property(e => e.ward_unit_id).ValueGeneratedNever();
        });
    }
}
