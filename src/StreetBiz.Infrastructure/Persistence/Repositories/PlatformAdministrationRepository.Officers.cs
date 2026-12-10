using System.Data;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// Ward officer accounts: the platform administrator provisions them for a ward, suspends or
/// reactivates them, sets who may sign sanction decisions and resets a forgotten password.
/// What an officer decides (permits, contracts, fees, penalties) stays with the ward.
/// </summary>
public sealed partial class PlatformAdministrationRepository
{
    private const string WardUnitType = "WARD";

    public async Task<PlatformPage<PlatformOfficerRow>> ListOfficersAsync(
        int? wardUnitId,
        string? status,
        string? search,
        int page,
        int pageSize,
        CancellationToken cancellationToken)
    {
        var query = db.UserAccounts.AsNoTracking().Where(user => user.role_code == RoleCodes.WardAuthority);
        if (wardUnitId is not null)
        {
            query = query.Where(user => user.ward_unit_id == wardUnitId);
        }

        if (status is not null)
        {
            query = query.Where(user => user.account_status == status);
        }

        if (search is not null)
        {
            var like = $"%{EscapeLike(search)}%";
            query = query.Where(user =>
                EF.Functions.Like(user.phone_number, like, "\\")
                || (user.full_name != null && EF.Functions.Like(user.full_name, like, "\\")));
        }

        var total = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(user => user.ward_unit_id)
            .ThenBy(user => user.user_id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(OfficerProjection)
            .ToListAsync(cancellationToken);
        return new PlatformPage<PlatformOfficerRow>(await WithFunctionsAsync(items, cancellationToken), page, pageSize, total);
    }

    public async Task<PlatformOfficerRow?> GetOfficerAsync(long userId, CancellationToken cancellationToken)
    {
        var row = await db.UserAccounts.AsNoTracking()
            .Where(user => user.user_id == userId && user.role_code == RoleCodes.WardAuthority)
            .Select(OfficerProjection)
            .SingleOrDefaultAsync(cancellationToken);
        return row is null ? null : (await WithFunctionsAsync([row], cancellationToken))[0];
    }

    private async Task<List<PlatformOfficerRow>> WithFunctionsAsync(
        IReadOnlyList<PlatformOfficerRow> rows, CancellationToken cancellationToken)
    {
        var ids = rows.Select(r => r.UserId).ToList();
        var functions = await db.WardStaffFunctions.AsNoTracking()
            .Where(f => ids.Contains(f.account_id))
            .Select(f => new { f.account_id, f.function_code })
            .ToListAsync(cancellationToken);
        return rows
            .Select(r => r with
            {
                Functions = WardFunctions.All
                    .Where(code => functions.Any(f => f.account_id == r.UserId && f.function_code == code))
                    .ToList(),
            })
            .ToList();
    }

    public async Task<OfficerChangeResult> SetOfficerFunctionsAsync(
        long userId,
        IReadOnlyList<string> functions,
        long actorUserId,
        CancellationToken cancellationToken)
    {
        var outcome = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var user = await FindOfficerAsync(userId, cancellationToken);
            if (user is null)
            {
                return OfficerChangeOutcome.NotFound;
            }

            var current = await db.WardStaffFunctions.Where(f => f.account_id == userId).ToListAsync(cancellationToken);
            var previous = current.Select(f => f.function_code).ToList();
            db.WardStaffFunctions.RemoveRange(current.Where(f => !functions.Contains(f.function_code)));
            foreach (var function in functions.Where(f => !previous.Contains(f)))
            {
                db.WardStaffFunctions.Add(new WardStaffFunction
                {
                    account_id = userId,
                    function_code = function,
                    assigned_by = actorUserId,
                    assigned_at = Now,
                });
            }
            Audit(
                actorUserId,
                OfficerAuditActions.Functions,
                AccountAuditActions.EntityType,
                userId,
                new { previous, functions });
            AddNotification(
                userId,
                "ACCOUNT_STATUS",
                "Đã cập nhật chức năng xử lý hồ sơ",
                "Chức năng của bạn trong thủ tục đăng ký hộ kinh doanh: "
                    + string.Join(", ", functions.Select(WardFunctions.Label)) + ".",
                AccountAuditActions.EntityType,
                userId);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OfficerChangeOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        return await ResultAsync(outcome, userId, cancellationToken);
    }

    public async Task<OfficerChangeResult> CreateOfficerAsync(
        NewOfficer officer,
        long actorUserId,
        CancellationToken cancellationToken)
    {
        long? createdId = null;
        var outcome = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var wardExists = await db.AdministrativeUnits.AnyAsync(
                unit => unit.unit_id == officer.WardUnitId && unit.unit_type == WardUnitType,
                cancellationToken);
            if (!wardExists)
            {
                return OfficerChangeOutcome.WardNotFound;
            }

            if (await db.UserAccounts.AnyAsync(user => user.phone_number == officer.PhoneNumber, cancellationToken))
            {
                return OfficerChangeOutcome.PhoneTaken;
            }

            var account = new UserAccount
            {
                phone_number = officer.PhoneNumber,
                password_hash = officer.PasswordHash,
                full_name = officer.FullName,
                role_code = RoleCodes.WardAuthority,
                ward_unit_id = officer.WardUnitId,
                // Computed (persisted) on SQL Server, so ignored there; named here for providers that do not compute it.
                ward_unit_type = WardUnitType,
                account_status = AccountStatuses.Active,
                // The administrator vouches for the number; officers do not self-register by OTP.
                phone_verified_at = Now,
                created_at = Now,
                sanction_authority_title = officer.SanctionAuthorityTitle,
            };
            db.UserAccounts.Add(account);
            await db.SaveChangesAsync(cancellationToken);
            foreach (var function in officer.Functions ?? [])
            {
                db.WardStaffFunctions.Add(new WardStaffFunction
                {
                    account_id = account.user_id,
                    function_code = function,
                    assigned_by = actorUserId,
                    assigned_at = Now,
                });
            }

            Audit(
                actorUserId,
                OfficerAuditActions.Create,
                AccountAuditActions.EntityType,
                account.user_id,
                new { wardUnitId = officer.WardUnitId, sanctionAuthorityTitle = officer.SanctionAuthorityTitle, functions = officer.Functions });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            createdId = account.user_id;
            return OfficerChangeOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        return await ResultAsync(outcome, createdId, cancellationToken);
    }

    public async Task<OfficerChangeResult> ChangeOfficerStatusAsync(
        long userId,
        string targetStatus,
        string expectedStatus,
        string? reason,
        long actorUserId,
        CancellationToken cancellationToken)
    {
        var suspending = targetStatus == AccountStatuses.Suspended;
        var outcome = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var user = await FindOfficerAsync(userId, cancellationToken);
            if (user is null)
            {
                return OfficerChangeOutcome.NotFound;
            }

            if (user.account_status != expectedStatus || user.account_status == targetStatus)
            {
                return OfficerChangeOutcome.Conflict;
            }

            user.account_status = targetStatus;
            user.updated_at = Now;
            var revokedSessions = suspending ? await RevokeSessionsAsync(userId, cancellationToken) : 0;
            Audit(
                actorUserId,
                suspending ? OfficerAuditActions.Suspend : OfficerAuditActions.Reactivate,
                AccountAuditActions.EntityType,
                userId,
                new { reason, expectedStatus, revokedSessions });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OfficerChangeOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        return await ResultAsync(outcome, userId, cancellationToken);
    }

    public async Task<OfficerChangeResult> SetSanctionAuthorityAsync(
        long userId,
        string? title,
        long actorUserId,
        CancellationToken cancellationToken)
    {
        var outcome = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var user = await FindOfficerAsync(userId, cancellationToken);
            if (user is null)
            {
                return OfficerChangeOutcome.NotFound;
            }

            var previous = user.sanction_authority_title;
            user.sanction_authority_title = title;
            user.updated_at = Now;
            Audit(
                actorUserId,
                OfficerAuditActions.SanctionAuthority,
                AccountAuditActions.EntityType,
                userId,
                new { previous, title });
            AddNotification(
                userId,
                "ACCOUNT_STATUS",
                title is null ? "Đã thu hồi thẩm quyền ký quyết định" : "Đã cấp thẩm quyền ký quyết định",
                title is null
                    ? "Tài khoản của bạn không còn ký được quyết định xử phạt."
                    : $"Bạn được ký quyết định xử phạt với chức danh: {title}.",
                AccountAuditActions.EntityType,
                userId);
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OfficerChangeOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        return await ResultAsync(outcome, userId, cancellationToken);
    }

    public async Task<OfficerChangeResult> ResetOfficerPasswordAsync(
        long userId,
        string passwordHash,
        long actorUserId,
        CancellationToken cancellationToken)
    {
        var outcome = await db.ExecuteInTransactionAsync(async transaction =>
        {
            var user = await FindOfficerAsync(userId, cancellationToken);
            if (user is null)
            {
                return OfficerChangeOutcome.NotFound;
            }

            user.password_hash = passwordHash;
            user.failed_login_count = 0;
            user.lockout_until = null;
            user.updated_at = Now;
            // Whoever held the old password is signed out everywhere.
            var revokedSessions = await RevokeSessionsAsync(userId, cancellationToken);
            Audit(
                actorUserId,
                OfficerAuditActions.PasswordReset,
                AccountAuditActions.EntityType,
                userId,
                new { revokedSessions });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return OfficerChangeOutcome.Updated;
        }, IsolationLevel.Serializable, cancellationToken);

        return await ResultAsync(outcome, userId, cancellationToken);
    }

    private Task<UserAccount?> FindOfficerAsync(long userId, CancellationToken cancellationToken) =>
        db.UserAccounts.SingleOrDefaultAsync(
            user => user.user_id == userId && user.role_code == RoleCodes.WardAuthority,
            cancellationToken);

    private async Task<int> RevokeSessionsAsync(long userId, CancellationToken cancellationToken)
    {
        var sessions = await db.UserSessions
            .Where(session => session.user_id == userId && session.revoked_at == null)
            .ToListAsync(cancellationToken);
        foreach (var session in sessions)
        {
            session.revoked_at = Now;
        }

        return sessions.Count;
    }

    private async Task<OfficerChangeResult> ResultAsync(
        OfficerChangeOutcome outcome,
        long? userId,
        CancellationToken cancellationToken)
    {
        var officer = outcome == OfficerChangeOutcome.Updated && userId is not null
            ? await GetOfficerAsync(userId.Value, cancellationToken)
            : null;
        return new OfficerChangeResult(outcome, officer);
    }

    private static readonly System.Linq.Expressions.Expression<Func<UserAccount, PlatformOfficerRow>>
        OfficerProjection = user => new PlatformOfficerRow(
            user.user_id,
            user.full_name,
            user.phone_number,
            user.ward_unit_id,
            user.AdministrativeUnit == null ? null : user.AdministrativeUnit.unit_name,
            user.account_status,
            user.sanction_authority_title,
            user.created_at,
            user.UserSessions.Max(session => (DateTime?)session.created_at),
            user.UserSessions.Count(session => session.revoked_at == null));
}
