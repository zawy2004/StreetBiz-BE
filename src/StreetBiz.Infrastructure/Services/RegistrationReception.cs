using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Services;

/// <summary>
/// Bước 4: the ward receives a filed registration. It gets its receipt number
/// <c>{mã phường}-{yyMMdd}-{0001}</c> (the day's sequence of that ward, from
/// RegistrationReceiptCounters), the day it was received and its due day
/// (<see cref="HkdProcedure.DueDate"/> over the ward's processing days, on the working calendar).
/// </summary>
internal static class RegistrationReception
{
    private const int MaxCounterAttempts = 5;

    /// <summary>
    /// Stamps a SUBMITTED filing as RECEIVED. Must run inside a transaction: the counter row stays
    /// locked by the increment until commit, so two officers receiving at once get different numbers.
    /// The caller saves.
    /// </summary>
    public static async Task ReceiveAsync(
        StreetBizDbContext db, BusinessRegistration reg, DateTime nowUtc, CancellationToken ct)
    {
        var today = BusinessCalendar.Today(nowUtc);
        var processingDays = await db.WardRegistrationPolicies.AsNoTracking()
            .Where(p => p.ward_unit_id == reg.ward_unit_id)
            .Select(p => (int?)p.processing_days)
            .SingleOrDefaultAsync(ct) ?? HkdProcedure.ReviewWorkingDays;
        var sequence = await NextSequenceAsync(db, reg.ward_unit_id, today, ct);

        reg.registration_status = RegistrationStatuses.Received;
        reg.receipt_number = HkdProcedure.ReceiptNumber(reg.ward_unit_id, today, sequence);
        reg.received_at = nowUtc;
        reg.due_date = HkdProcedure.DueDate(today, processingDays);
        reg.updated_at = nowUtc;
    }

    /// <summary>The ward's next receipt sequence on <paramref name="day"/>, starting at 1.</summary>
    internal static async Task<int> NextSequenceAsync(
        StreetBizDbContext db, int wardUnitId, DateOnly day, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var bumped = await db.RegistrationReceiptCounters
                .Where(c => c.ward_unit_id == wardUnitId && c.receipt_day == day)
                .ExecuteUpdateAsync(set => set.SetProperty(c => c.last_sequence, c => c.last_sequence + 1), ct);
            if (bumped == 1)
            {
                return await db.RegistrationReceiptCounters.AsNoTracking()
                    .Where(c => c.ward_unit_id == wardUnitId && c.receipt_day == day)
                    .Select(c => c.last_sequence)
                    .SingleAsync(ct);
            }

            // First receipt of the day: create the row. Another officer may create it at the same
            // moment; the primary key refuses the second insert, which then bumps the row instead.
            var counter = new RegistrationReceiptCounter { ward_unit_id = wardUnitId, receipt_day = day, last_sequence = 1 };
            db.RegistrationReceiptCounters.Add(counter);
            try
            {
                await db.SaveChangesAsync(ct);
                return 1;
            }
            catch (DbUpdateException) when (attempt < MaxCounterAttempts)
            {
                db.Entry(counter).State = EntityState.Detached;
            }
        }
    }
}
