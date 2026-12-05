using System.Data;
using System.Linq.Expressions;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.PenaltyReceipts;
using StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

namespace StreetBiz.Infrastructure.Persistence.Repositories;

/// <summary>
/// The ward's Treasury account and the Treasury statements it imports, matched line by line to the
/// fines of the ward: by the Treasury's document number first (the number on the household's
/// receipt), else by the decision number with an amount at least the fine.
/// </summary>
public sealed class TreasuryReconciliationRepository(StreetBizDbContext db) : ITreasuryReconciliationRepository
{
    private const string WardAuthority = "WARD_AUTHORITY";

    /// <summary>A violation has no ward column: its slot's ward, else its contract's slot's, else the recording officer's.</summary>
    private static Expression<Func<Violation, bool>> ViolationInWard(int wardId) => v =>
        (v.slot_id != null && v.slot!.zone.ward_unit_id == wardId)
        || (v.slot_id == null && v.contract_id != null && v.contract!.slot.zone.ward_unit_id == wardId)
        || (v.slot_id == null && v.contract_id == null && v.UserAccount!.ward_unit_id == wardId);

    public async Task<TreasuryAccount> GetWardAccountAsync(int wardId, CancellationToken cancellationToken)
    {
        var unit = await db.AdministrativeUnits.AsNoTracking()
            .Where(u => u.unit_id == wardId)
            .Select(u => new { u.treasury_account_number, u.treasury_account_name, u.treasury_bank_name })
            .SingleOrDefaultAsync(cancellationToken);
        return new TreasuryAccount(unit?.treasury_account_number, unit?.treasury_account_name, unit?.treasury_bank_name);
    }

    public async Task SaveWardAccountAsync(
        int wardId, long officerUserId, TreasuryAccount account, DateTime now, CancellationToken cancellationToken)
    {
        var unit = await db.AdministrativeUnits.SingleOrDefaultAsync(u => u.unit_id == wardId, cancellationToken)
            ?? throw new NotFoundException("Không tìm thấy phường.");
        var before = new { unit.treasury_account_number, unit.treasury_account_name, unit.treasury_bank_name };
        unit.treasury_account_number = account.AccountNumber;
        unit.treasury_account_name = account.AccountName;
        unit.treasury_bank_name = account.BankName;
        db.AuditLogs.Add(new AuditLog
        {
            actor_user_id = officerUserId,
            action = "WARD_TREASURY_ACCOUNT_SET",
            entity_type = "AdministrativeUnit",
            entity_id = wardId,
            details = JsonSerializer.Serialize(new { before, after = account }),
            created_at = now,
        });

        // Everyone in the ward is told: the account decides where households send State money.
        var officers = await db.UserAccounts.AsNoTracking()
            .Where(u => u.ward_unit_id == wardId && u.role_code == WardAuthority && u.account_status == "ACTIVE"
                && u.user_id != officerUserId)
            .Select(u => u.user_id)
            .ToListAsync(cancellationToken);
        foreach (var officer in officers)
        {
            db.Notifications.Add(new Notification
            {
                user_id = officer,
                notification_type = FinanceNotificationTypes.Penalty,
                title = "Tài khoản Kho bạc của phường đã thay đổi",
                body = $"Các quyết định xử phạt từ nay ghi tài khoản {account.AccountNumber} ({account.AccountName}). " +
                       "Nếu bạn không biết về thay đổi này, báo ngay lãnh đạo phường.",
                related_entity_type = "AdministrativeUnit",
                related_entity_id = wardId,
                is_read = false,
                sent_at = now,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<TreasuryImportPlan> ImportAsync(
        int wardId,
        long officerUserId,
        string fileName,
        IReadOnlyList<TreasuryStatementLineInput> lines,
        DateTime now,
        CancellationToken cancellationToken)
    {
        return await db.ExecuteInTransactionAsync(async transaction =>
        {
            var import = new TreasuryStatementImport
            {
                ward_unit_id = wardId,
                ward_unit_type = "WARD",
                file_name = fileName.Length <= 200 ? fileName : fileName[..200],
                period_from = lines.Select(l => l.PaidOn).Where(d => d is not null).Min(),
                period_to = lines.Select(l => l.PaidOn).Where(d => d is not null).Max(),
                line_count = lines.Count,
                matched_count = 0,
                imported_by = officerUserId,
                importer_role = WardAuthority,
                imported_at = now,
            };
            foreach (var line in lines)
            {
                import.TreasuryStatementLines.Add(new TreasuryStatementLine
                {
                    line_no = line.LineNo,
                    paid_on = line.PaidOn,
                    reference = Clip(line.Reference, 100),
                    decision_number = Clip(line.DecisionNumber, 50),
                    amount = line.Amount,
                    payer_name = Clip(line.PayerName, 150),
                });
            }

            db.TreasuryStatementImports.Add(import);
            await db.SaveChangesAsync(cancellationToken);

            // The ward's fines, with every receipt that still stands (a refused one proves nothing).
            var inWard = db.Violations.Where(ViolationInWard(wardId)).Select(v => v.violation_id);
            var penalties = await db.Penalties
                .Where(p => inWard.Contains(p.violation_id)
                    && (p.penalty_status == PenaltyStatuses.Unpaid || p.penalty_status == PenaltyStatuses.Paid))
                .Select(p => new
                {
                    p.penalty_id,
                    p.decision_number,
                    p.amount,
                    p.penalty_status,
                    VendorName = p.violation.vendor_id == null ? null : p.violation.vendor!.user.full_name,
                })
                .ToListAsync(cancellationToken);
            var penaltyIds = penalties.Select(p => p.penalty_id).ToList();
            var receipts = await db.PenaltyPaymentReceipts
                .Where(r => penaltyIds.Contains(r.penalty_id) && r.status != PenaltyReceiptStatuses.Rejected)
                .ToListAsync(cancellationToken);
            var penaltyById = penalties.ToDictionary(p => p.penalty_id);
            // A fine recorded as paid from an earlier statement has no receipt but was already matched.
            var alreadyMatchedPenalties = (await db.TreasuryStatementLines.AsNoTracking()
                    .Where(l => l.matched_penalty_id != null && l.import_id != import.import_id && penaltyIds.Contains(l.matched_penalty_id!.Value))
                    .Select(l => l.matched_penalty_id!.Value)
                    .ToListAsync(cancellationToken))
                .ToHashSet();

            var results = new List<TreasuryLineResult>();
            var toAccept = new List<long>();
            var toRecord = new List<TreasuryPaymentToRecord>();
            var takenReceipts = new HashSet<long>();
            var takenPenalties = new HashSet<long>();
            foreach (var line in import.TreasuryStatementLines.OrderBy(l => l.line_no))
            {
                var reference = Normalize(line.reference);
                var decision = Normalize(line.decision_number);

                var receipt = reference is null
                    ? null
                    : receipts.FirstOrDefault(r => !takenReceipts.Contains(r.receipt_id) && Normalize(r.reference) == reference);
                long? penaltyId = receipt?.penalty_id;
                if (penaltyId is null && decision is not null)
                {
                    // An unpaid fine first: that is the one a payment on this decision is most likely for.
                    penaltyId = penalties
                        .Where(p => !takenPenalties.Contains(p.penalty_id) && Normalize(p.decision_number) == decision)
                        .OrderBy(p => p.penalty_status == PenaltyStatuses.Unpaid ? 0 : 1)
                        .Select(p => (long?)p.penalty_id)
                        .FirstOrDefault();
                    receipt = penaltyId is { } id
                        ? receipts.Where(r => r.penalty_id == id && !takenReceipts.Contains(r.receipt_id))
                            .OrderByDescending(r => r.receipt_id).FirstOrDefault()
                        : null;
                }

                if (penaltyId is not { } matchedId || !penaltyById.TryGetValue(matchedId, out var penalty))
                {
                    results.Add(Result(line, TreasuryMatchResults.NotFound, null, null, null,
                        "Không có khoản phạt nào của phường mang số chứng từ hoặc số quyết định này."));
                    continue;
                }

                // Late-payment interest may be paid together with the fine, so more is fine; less is not.
                if (line.amount < penalty.amount)
                {
                    results.Add(Result(line, TreasuryMatchResults.AmountMismatch, matchedId, receipt?.receipt_id, penalty.VendorName,
                        $"Kho bạc thu {line.amount:N0} đ, ít hơn khoản phạt {penalty.amount:N0} đ."));
                    continue;
                }

                if (receipt?.treasury_line_id is not null
                    || (receipt is null && penalty.penalty_status == PenaltyStatuses.Paid && alreadyMatchedPenalties.Contains(matchedId)))
                {
                    results.Add(Result(line, TreasuryMatchResults.AlreadyChecked, matchedId, receipt?.receipt_id, penalty.VendorName,
                        "Đã đối chiếu ở một bảng kê trước."));
                    continue;
                }

                takenPenalties.Add(matchedId);
                line.matched_penalty_id = matchedId;
                if (receipt is not null)
                {
                    takenReceipts.Add(receipt.receipt_id);
                    receipt.treasury_line_id = line.line_id;
                    receipt.treasury_checked_at = now;
                    if (receipt.status == PenaltyReceiptStatuses.Submitted)
                    {
                        toAccept.Add(receipt.receipt_id);
                        results.Add(Result(line, TreasuryMatchResults.ReceiptAccepted, matchedId, receipt.receipt_id, penalty.VendorName,
                            "Biên lai đang chờ đã được ghi nhận tự động."));
                    }
                    else
                    {
                        results.Add(Result(line, TreasuryMatchResults.ReceiptConfirmed, matchedId, receipt.receipt_id, penalty.VendorName,
                            "Biên lai đã ghi nhận nay được Kho bạc xác nhận."));
                    }
                }
                else if (penalty.penalty_status == PenaltyStatuses.Unpaid)
                {
                    toRecord.Add(new TreasuryPaymentToRecord(
                        matchedId, line.reference ?? $"KB-{import.import_id}-{line.line_no}", line.line_no));
                    results.Add(Result(line, TreasuryMatchResults.PaidWithoutReceipt, matchedId, null, penalty.VendorName,
                        "Kho bạc đã thu; hộ chưa gửi biên lai. Khoản phạt được ghi nhận đã nộp."));
                }
                else
                {
                    results.Add(Result(line, TreasuryMatchResults.ReceiptConfirmed, matchedId, null, penalty.VendorName,
                        "Khoản phạt đã ghi nhận nay được Kho bạc xác nhận."));
                }
            }

            import.matched_count = results.Count(r => TreasuryMatchResults.IsMatch(r.Result));
            db.AuditLogs.Add(new AuditLog
            {
                actor_user_id = officerUserId,
                action = "TREASURY_STATEMENT_IMPORTED",
                entity_type = "TreasuryStatementImport",
                entity_id = import.import_id,
                details = JsonSerializer.Serialize(new { fileName, lines = lines.Count, matched = import.matched_count }),
                created_at = now,
            });
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return new TreasuryImportPlan(import.import_id, results, toAccept, toRecord);
        }, IsolationLevel.Serializable, cancellationToken);
    }

    public async Task<IReadOnlyList<TreasuryImportRow>> ListImportsAsync(int wardId, CancellationToken cancellationToken) =>
        await db.TreasuryStatementImports.AsNoTracking()
            .Where(i => i.ward_unit_id == wardId)
            .OrderByDescending(i => i.imported_at)
            .ThenByDescending(i => i.import_id)
            .Take(50)
            .Select(i => new TreasuryImportRow(
                i.import_id,
                i.file_name,
                i.period_from,
                i.period_to,
                i.line_count,
                i.matched_count,
                db.UserAccounts.Where(u => u.user_id == i.imported_by).Select(u => u.full_name).FirstOrDefault(),
                i.imported_at))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TreasuryLineResult>> GetImportLinesAsync(int wardId, long importId, CancellationToken cancellationToken)
    {
        if (!await db.TreasuryStatementImports.AnyAsync(i => i.import_id == importId && i.ward_unit_id == wardId, cancellationToken))
        {
            throw new NotFoundException(TreasuryMessages.ImportNotFound);
        }

        var lines = await db.TreasuryStatementLines.AsNoTracking()
            .Where(l => l.import_id == importId)
            .OrderBy(l => l.line_no)
            .ToListAsync(cancellationToken);
        var penaltyIds = lines.Where(l => l.matched_penalty_id != null).Select(l => l.matched_penalty_id!.Value).ToList();
        var vendors = await db.Penalties.AsNoTracking()
            .Where(p => penaltyIds.Contains(p.penalty_id))
            .Select(p => new { p.penalty_id, Name = p.violation.vendor_id == null ? null : p.violation.vendor!.user.full_name })
            .ToDictionaryAsync(p => p.penalty_id, p => p.Name, cancellationToken);
        var lineIds = lines.Select(l => l.line_id).ToList();
        var receiptByLine = await db.PenaltyPaymentReceipts.AsNoTracking()
            .Where(r => r.treasury_line_id != null && lineIds.Contains(r.treasury_line_id.Value))
            .ToDictionaryAsync(r => r.treasury_line_id!.Value, r => r.receipt_id, cancellationToken);
        return [.. lines.Select(l => l.matched_penalty_id is { } id
            ? Result(l, TreasuryMatchResults.ReceiptConfirmed, id, receiptByLine.TryGetValue(l.line_id, out var receipt) ? receipt : null,
                vendors.GetValueOrDefault(id), "Đã khớp với khoản phạt.")
            : Result(l, TreasuryMatchResults.NotFound, null, null, null, "Chưa khớp với khoản phạt nào."))];
    }

    public async Task<int> CountUncheckedAcceptedAsync(int wardId, CancellationToken cancellationToken)
    {
        var inWard = db.Violations.Where(ViolationInWard(wardId)).Select(v => v.violation_id);
        return await db.PenaltyPaymentReceipts.AsNoTracking()
            .CountAsync(r => r.status == PenaltyReceiptStatuses.Accepted
                && r.treasury_line_id == null
                && inWard.Contains(r.penalty.violation_id), cancellationToken);
    }

    private static TreasuryLineResult Result(
        TreasuryStatementLine line, string result, long? penaltyId, long? receiptId, string? vendorName, string? note) =>
        new(line.line_no, line.paid_on, line.reference, line.decision_number, line.amount, line.payer_name,
            result, penaltyId, receiptId, vendorName, note);

    /// <summary>
    /// Document and decision numbers compared without case, accents, spaces or punctuation:
    /// "12/QĐ-XPHC" on the decision and "12/QD-XPHC" typed at the Treasury are the same number.
    /// </summary>
    public static string? Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var kept = PenaltyPaymentTerms.Ascii(value).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray();
        return kept.Length == 0 ? null : new string(kept);
    }

    private static string? Clip(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim().Length <= max ? value.Trim() : value.Trim()[..max];
}
