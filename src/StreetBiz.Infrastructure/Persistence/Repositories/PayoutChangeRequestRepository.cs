using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.PayoutAccounts;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>Proposals to change a ward's receiving account, waiting for an officer with sanction authority.</summary>
public sealed class PayoutChangeRequestRepository(StreetBizDbContext db) : IPayoutChangeRequestRepository
{
    private const string Pending = "PENDING";

    public async Task<PendingPayoutChangeRow?> GetPendingAsync(int wardId, CancellationToken cancellationToken) =>
        await db.PayeeAccountChangeRequests.AsNoTracking()
            .Where(r => r.ward_unit_id == wardId && r.status == Pending)
            .Select(r => new PendingPayoutChangeRow(
                r.request_id,
                r.client_id,
                r.api_key_protected,
                r.checksum_key_protected,
                r.bank_name,
                r.account_number,
                r.account_name,
                r.requested_by,
                db.UserAccounts.Where(u => u.user_id == r.requested_by).Select(u => u.full_name).FirstOrDefault(),
                r.requested_at))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<long> CreateAsync(NewPayoutChange change, DateTime now, CancellationToken cancellationToken)
    {
        await CancelPendingAsync(change.WardId, now, cancellationToken);
        var row = new PayeeAccountChangeRequest
        {
            ward_unit_id = change.WardId,
            ward_unit_type = "WARD",
            client_id = change.ClientId,
            api_key_protected = change.ApiKeyProtected,
            checksum_key_protected = change.ChecksumKeyProtected,
            bank_name = change.Info.BankName,
            account_number = change.Info.AccountNumber,
            account_name = change.Info.AccountName,
            status = Pending,
            requested_by = change.RequestedBy,
            requested_at = now,
        };
        db.PayeeAccountChangeRequests.Add(row);
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = change.RequestedBy,
            action = "WARD_PAYOUT_CHANGE_PROPOSED",
            entity_type = "AdministrativeUnit",
            entity_id = change.WardId,
            // Never the keys: only what the approver compares.
            details = JsonSerializer.Serialize(new
            {
                clientId = PayeeMasksTail(change.ClientId),
                change.Info.BankName,
                accountNumber = change.Info.AccountNumber is null ? null : PayeeMasksTail(change.Info.AccountNumber),
                change.Info.AccountName,
            }),
            created_at = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        return row.request_id;
    }

    public async Task DecideAsync(
        long requestId, long deciderUserId, bool approved, string? note, DateTime now, CancellationToken cancellationToken)
    {
        var row = await db.PayeeAccountChangeRequests.SingleOrDefaultAsync(
                r => r.request_id == requestId && r.status == Pending, cancellationToken)
            ?? throw new NotFoundException(PayoutChangeMessages.NotFound);
        row.status = approved ? "APPROVED" : "REJECTED";
        row.decided_by = deciderUserId;
        row.decided_at = now;
        row.decision_note = note;
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = deciderUserId,
            action = approved ? "WARD_PAYOUT_CHANGE_APPROVED" : "WARD_PAYOUT_CHANGE_REJECTED",
            entity_type = "AdministrativeUnit",
            entity_id = row.ward_unit_id,
            details = JsonSerializer.Serialize(new { requestId, requestedBy = row.requested_by, note }),
            created_at = now,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task CancelPendingAsync(int wardId, DateTime now, CancellationToken cancellationToken)
    {
        var waiting = await db.PayeeAccountChangeRequests
            .Where(r => r.ward_unit_id == wardId && r.status == Pending)
            .ToListAsync(cancellationToken);
        foreach (var row in waiting)
        {
            row.status = "CANCELLED";
            row.decided_at = now;
        }

        if (waiting.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public async Task NotifyOfficersAsync(
        int wardId, long actorUserId, string title, string body, DateTime now, CancellationToken cancellationToken,
        bool authorityOnly = false)
    {
        var officers = await db.UserAccounts.AsNoTracking()
            .Where(u => u.ward_unit_id == wardId && u.role_code == RoleCodes.WardAuthority && u.account_status == "ACTIVE"
                && u.user_id != actorUserId
                && (!authorityOnly || u.sanction_authority_title != null))
            .Select(u => u.user_id)
            .ToListAsync(cancellationToken);
        foreach (var officer in officers)
        {
            db.Notifications.Add(new Notification
            {
                user_id = officer,
                notification_type = FinanceNotificationTypes.Fee,
                title = title,
                body = body,
                related_entity_type = "AdministrativeUnit",
                related_entity_id = wardId,
                is_read = false,
                sent_at = now,
            });
        }

        if (officers.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private static string PayeeMasksTail(string value) =>
        StreetBiz.Application.Common.Interfaces.PayeeMasks.Tail(value);
}
