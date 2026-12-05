using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardFinance;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.PenaltyReceipts;

/// <summary>
/// The ward and the State Treasury work from two lists: the decisions the ward issued, and the money
/// the Treasury collected. A household's receipt is only a claim; the Treasury's statement (the Excel
/// list a ward gets from its Treasury) is the proof. Importing it matches each collected payment to a
/// fine: a waiting receipt is accepted, an accepted one is confirmed, and a fine paid at the Treasury
/// without any receipt is recorded as paid. Whatever does not match is listed for the officer.
/// </summary>
public static class TreasuryMatchResults
{
    /// <summary>A receipt waiting for review matched: it was accepted automatically.</summary>
    public const string ReceiptAccepted = "RECEIPT_ACCEPTED";

    /// <summary>A receipt the ward had already accepted is now confirmed by the Treasury.</summary>
    public const string ReceiptConfirmed = "RECEIPT_CONFIRMED";

    /// <summary>The Treasury collected an unpaid fine the household never sent a receipt for.</summary>
    public const string PaidWithoutReceipt = "PAID_WITHOUT_RECEIPT";

    /// <summary>The payment was matched by an earlier statement.</summary>
    public const string AlreadyChecked = "ALREADY_CHECKED";

    /// <summary>The fine was found but the Treasury collected less than it.</summary>
    public const string AmountMismatch = "AMOUNT_MISMATCH";

    /// <summary>No fine of this ward has this document number or decision number.</summary>
    public const string NotFound = "NOT_FOUND";

    public static bool IsMatch(string result) => result is ReceiptAccepted or ReceiptConfirmed or PaidWithoutReceipt;
}

public static class TreasuryMessages
{
    public const string EmptyStatement =
        "Không đọc được dòng nào trong bảng kê. Dùng tệp mẫu: mỗi dòng một khoản thu, có cột Số tiền và Số chứng từ hoặc Số quyết định.";
    public const string NotExcel = "Bảng kê phải là tệp Excel (.xlsx).";
    public const string TooLarge = "Bảng kê tối đa 2 MB.";
    public const string NeedsAuthority =
        "Chỉ người có thẩm quyền ký quyết định xử phạt mới được đổi tài khoản Kho bạc ghi trên quyết định.";
    public const string ImportNotFound = "Không tìm thấy lần nhập bảng kê này.";
}

/// <summary>One collected payment as read from the Treasury's statement.</summary>
public sealed record TreasuryStatementLineInput(
    int LineNo, DateOnly? PaidOn, string? Reference, string? DecisionNumber, decimal Amount, string? PayerName);

/// <summary>Reads the Treasury statement (Excel) and writes the blank template.</summary>
public interface ITreasuryStatementReader
{
    /// <summary>The payments on the statement. Throws <see cref="DomainRuleException"/> when the file is unusable.</summary>
    IReadOnlyList<TreasuryStatementLineInput> Read(Stream xlsx);

    byte[] Template();
}

public sealed record TreasuryLineResult(
    int LineNo,
    DateOnly? PaidOn,
    string? Reference,
    string? DecisionNumber,
    decimal Amount,
    string? PayerName,
    string Result,
    long? PenaltyId,
    long? ReceiptId,
    string? VendorName,
    string? Note);

/// <summary>What importing a statement found, and the payments the caller still has to record.</summary>
public sealed record TreasuryImportPlan(
    long ImportId,
    IReadOnlyList<TreasuryLineResult> Lines,
    IReadOnlyList<long> ReceiptsToAccept,
    IReadOnlyList<TreasuryPaymentToRecord> PaymentsToRecord);

public sealed record TreasuryPaymentToRecord(long PenaltyId, string Reference, int LineNo);

public sealed record TreasuryImportRow(
    long ImportId,
    string FileName,
    DateOnly? PeriodFrom,
    DateOnly? PeriodTo,
    int LineCount,
    int MatchedCount,
    string? ImportedByName,
    DateTime ImportedAt);

public interface ITreasuryReconciliationRepository
{
    Task<TreasuryAccount> GetWardAccountAsync(int wardId, CancellationToken cancellationToken);

    Task SaveWardAccountAsync(int wardId, long officerUserId, TreasuryAccount account, DateTime now, CancellationToken cancellationToken);

    /// <summary>Stores the statement and matches its lines to the ward's fines (receipts marked as checked).</summary>
    Task<TreasuryImportPlan> ImportAsync(
        int wardId,
        long officerUserId,
        string fileName,
        IReadOnlyList<TreasuryStatementLineInput> lines,
        DateTime now,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TreasuryImportRow>> ListImportsAsync(int wardId, CancellationToken cancellationToken);

    Task<IReadOnlyList<TreasuryLineResult>> GetImportLinesAsync(int wardId, long importId, CancellationToken cancellationToken);

    /// <summary>Receipts the ward accepted that no Treasury statement has confirmed yet.</summary>
    Task<int> CountUncheckedAcceptedAsync(int wardId, CancellationToken cancellationToken);
}

#region DTOs

public sealed record TreasuryAccountDto(string? AccountNumber, string? AccountName, string? BankName, bool CanEdit);

public sealed record SaveTreasuryAccountRequest(string AccountNumber, string AccountName, string? BankName);

public sealed record TreasuryImportSummaryDto(
    long ImportId,
    int LineCount,
    int AcceptedCount,
    int ConfirmedCount,
    int PaidWithoutReceiptCount,
    int UnmatchedCount,
    IReadOnlyList<TreasuryLineResult> Lines);

public sealed record TreasuryImportsDto(int UncheckedAcceptedCount, IReadOnlyList<TreasuryImportRow> Imports);

#endregion

#region Ward Treasury account

public sealed record GetWardTreasuryAccountQuery : IRequest<TreasuryAccountDto>;

public sealed class GetWardTreasuryAccountQueryHandler(
    IWardActorContext actorContext,
    ITreasuryReconciliationRepository repository) : IRequestHandler<GetWardTreasuryAccountQuery, TreasuryAccountDto>
{
    public async Task<TreasuryAccountDto> Handle(GetWardTreasuryAccountQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var account = await repository.GetWardAccountAsync(actor.WardId, cancellationToken);
        return new TreasuryAccountDto(account.AccountNumber, account.AccountName, account.BankName, actor.SanctionAuthorityTitle is not null);
    }
}

public sealed record SaveWardTreasuryAccountCommand(SaveTreasuryAccountRequest Request) : IRequest<TreasuryAccountDto>;

public sealed class SaveWardTreasuryAccountCommandValidator : AbstractValidator<SaveWardTreasuryAccountCommand>
{
    public SaveWardTreasuryAccountCommandValidator()
    {
        RuleFor(x => x.Request.AccountNumber)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage("Nhập số tài khoản thu ngân sách của Kho bạc.")
            .MaximumLength(50)
            .Matches("^[0-9A-Za-z .-]+$").WithMessage("Số tài khoản chỉ gồm chữ số, chữ cái, dấu chấm hoặc gạch ngang.");
        RuleFor(x => x.Request.AccountName)
            .NotEmpty().WithMessage("Nhập tên đơn vị Kho bạc (ví dụ: Kho bạc Nhà nước khu vực ...).")
            .MaximumLength(150);
        RuleFor(x => x.Request.BankName).MaximumLength(150);
    }
}

public sealed class SaveWardTreasuryAccountCommandHandler(
    IWardActorContext actorContext,
    ITreasuryReconciliationRepository repository,
    TimeProvider clock) : IRequestHandler<SaveWardTreasuryAccountCommand, TreasuryAccountDto>
{
    public async Task<TreasuryAccountDto> Handle(SaveWardTreasuryAccountCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        // The account is printed on every decision: only someone who signs decisions may change it.
        if (actor.SanctionAuthorityTitle is null)
        {
            throw new ForbiddenException(TreasuryMessages.NeedsAuthority);
        }

        var account = new TreasuryAccount(
            request.Request.AccountNumber.Trim(),
            request.Request.AccountName.Trim(),
            string.IsNullOrWhiteSpace(request.Request.BankName) ? null : request.Request.BankName.Trim());
        await repository.SaveWardAccountAsync(actor.WardId, actor.UserId, account, clock.GetUtcNow().UtcDateTime, cancellationToken);
        return new TreasuryAccountDto(account.AccountNumber, account.AccountName, account.BankName, true);
    }
}

#endregion

#region Treasury statements

public sealed record ImportTreasuryStatementCommand(string FileName, byte[] Content) : IRequest<TreasuryImportSummaryDto>;

public sealed class ImportTreasuryStatementCommandValidator : AbstractValidator<ImportTreasuryStatementCommand>
{
    public const int MaxBytes = 2 * 1024 * 1024;

    public ImportTreasuryStatementCommandValidator()
    {
        RuleFor(x => x.FileName)
            .NotEmpty()
            .Must(name => name.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            .WithMessage(TreasuryMessages.NotExcel);
        RuleFor(x => x.Content.Length).LessThanOrEqualTo(MaxBytes).WithMessage(TreasuryMessages.TooLarge);
    }
}

public sealed class ImportTreasuryStatementCommandHandler(
    IWardActorContext actorContext,
    ITreasuryStatementReader reader,
    ITreasuryReconciliationRepository repository,
    IPenaltyReceiptRepository receipts,
    IFinanceRepository finance,
    TimeProvider clock) : IRequestHandler<ImportTreasuryStatementCommand, TreasuryImportSummaryDto>
{
    public async Task<TreasuryImportSummaryDto> Handle(ImportTreasuryStatementCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        IReadOnlyList<TreasuryStatementLineInput> lines;
        using (var stream = new MemoryStream(request.Content, writable: false))
        {
            lines = reader.Read(stream);
        }

        if (lines.Count == 0)
        {
            throw new DomainRuleException(TreasuryMessages.EmptyStatement);
        }

        var now = clock.GetUtcNow().UtcDateTime;
        var plan = await repository.ImportAsync(
            // Only the name is kept, whichever separator the browser sent: Path.GetFileName on the Linux
            // server does not treat a Windows "C:\Downloads\x.xlsx" as a path.
            actor.WardId, actor.UserId, request.FileName[(request.FileName.LastIndexOfAny(['/', '\\']) + 1)..], lines, now, cancellationToken);

        // A waiting receipt the Treasury confirms is accepted exactly as an officer would accept it.
        foreach (var receiptId in plan.ReceiptsToAccept)
        {
            var review = await receipts.GetForReviewAsync(actor.WardId, receiptId, cancellationToken);
            if (review is null || review.Status != PenaltyReceiptStatuses.Submitted)
            {
                continue;
            }

            if (PenaltyStatuses.IsPayable(review.PenaltyStatus))
            {
                await finance.RecordOfflinePaymentAsync(
                    actor.WardId, actor.UserId, null, review.PenaltyId, OfflinePaymentMethods.Treasury,
                    review.Reference, "Khớp bảng kê Kho bạc", cancellationToken);
            }

            await receipts.DecideAsync(
                actor.WardId, actor.UserId, receiptId, true,
                $"Tự động ghi nhận: khớp bảng kê Kho bạc số {plan.ImportId}.", now, cancellationToken);
        }

        // Paid at the Treasury, no receipt sent: the Treasury's own list is proof enough.
        foreach (var payment in plan.PaymentsToRecord)
        {
            await finance.RecordOfflinePaymentAsync(
                actor.WardId, actor.UserId, null, payment.PenaltyId, OfflinePaymentMethods.Treasury,
                payment.Reference, $"Kho bạc đã thu (bảng kê số {plan.ImportId}, dòng {payment.LineNo}); hộ chưa gửi biên lai.",
                cancellationToken);
        }

        return new TreasuryImportSummaryDto(
            plan.ImportId,
            plan.Lines.Count,
            plan.Lines.Count(l => l.Result == TreasuryMatchResults.ReceiptAccepted),
            plan.Lines.Count(l => l.Result == TreasuryMatchResults.ReceiptConfirmed),
            plan.Lines.Count(l => l.Result == TreasuryMatchResults.PaidWithoutReceipt),
            plan.Lines.Count(l => !TreasuryMatchResults.IsMatch(l.Result) && l.Result != TreasuryMatchResults.AlreadyChecked),
            plan.Lines);
    }
}

public sealed record ListTreasuryImportsQuery : IRequest<TreasuryImportsDto>;

public sealed class ListTreasuryImportsQueryHandler(
    IWardActorContext actorContext,
    ITreasuryReconciliationRepository repository) : IRequestHandler<ListTreasuryImportsQuery, TreasuryImportsDto>
{
    public async Task<TreasuryImportsDto> Handle(ListTreasuryImportsQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return new TreasuryImportsDto(
            await repository.CountUncheckedAcceptedAsync(actor.WardId, cancellationToken),
            await repository.ListImportsAsync(actor.WardId, cancellationToken));
    }
}

public sealed record GetTreasuryImportQuery(long ImportId) : IRequest<IReadOnlyList<TreasuryLineResult>>;

public sealed class GetTreasuryImportQueryValidator : AbstractValidator<GetTreasuryImportQuery>
{
    public GetTreasuryImportQueryValidator() => RuleFor(x => x.ImportId).GreaterThan(0);
}

public sealed class GetTreasuryImportQueryHandler(
    IWardActorContext actorContext,
    ITreasuryReconciliationRepository repository) : IRequestHandler<GetTreasuryImportQuery, IReadOnlyList<TreasuryLineResult>>
{
    public async Task<IReadOnlyList<TreasuryLineResult>> Handle(GetTreasuryImportQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await repository.GetImportLinesAsync(actor.WardId, request.ImportId, cancellationToken);
    }
}

public sealed record GetTreasuryTemplateQuery : IRequest<byte[]>;

public sealed class GetTreasuryTemplateQueryHandler(
    IWardActorContext actorContext,
    ITreasuryStatementReader reader) : IRequestHandler<GetTreasuryTemplateQuery, byte[]>
{
    public async Task<byte[]> Handle(GetTreasuryTemplateQuery request, CancellationToken cancellationToken)
    {
        _ = await actorContext.RequireAsync(cancellationToken);
        return reader.Template();
    }
}

#endregion
