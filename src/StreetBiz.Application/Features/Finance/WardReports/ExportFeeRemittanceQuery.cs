using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.Finance.WardReports;

/// <summary>
/// The month's "bảng kê" of sidewalk fees the ward collected, as the fee-collecting body needs it to
/// pay them into the State budget: Thông tư 74/2022/TT-BTC has every fee collected (in cash or into
/// the fee collection account) paid into the "phí chờ nộp ngân sách" account at the State Treasury,
/// declared and paid monthly. Deposits are listed apart: they are owed back, not State revenue.
/// Fines are not in it: households pay those into the Treasury themselves.
/// </summary>
public sealed record ExportFeeRemittanceQuery(int Year, int Month) : IRequest<FinanceFile>;

public sealed class ExportFeeRemittanceQueryValidator : AbstractValidator<ExportFeeRemittanceQuery>
{
    public ExportFeeRemittanceQueryValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2024, 2100);
        RuleFor(x => x.Month).InclusiveBetween(1, 12);
    }
}

/// <summary>One fee receipt of the month, split into the fee (budget revenue) and the deposit.</summary>
public sealed record FeeRemittanceLine(
    string InvoiceNumber,
    DateTime IssuedAt,
    string? PayerName,
    string? SlotCode,
    string Description,
    string? PaymentProvider,
    string? ProviderReference,
    decimal Amount,
    decimal Deposit)
{
    public decimal Fee => Amount - Deposit;
}

public sealed record FeeRemittanceExport(
    string WardName,
    int Year,
    int Month,
    DateTime GeneratedAt,
    IReadOnlyList<FeeRemittanceLine> Lines,
    int FinesPaidToTreasuryCount,
    decimal FinesPaidToTreasuryAmount);

public sealed class ExportFeeRemittanceQueryHandler(
    IWardActorContext wardActorContext,
    IWardReportRepository reports,
    IFinanceDocumentRenderer renderer,
    TimeProvider clock) : IRequestHandler<ExportFeeRemittanceQuery, FinanceFile>
{
    public async Task<FinanceFile> Handle(ExportFeeRemittanceQuery request, CancellationToken cancellationToken)
    {
        var actor = await wardActorContext.RequireAsync(cancellationToken);
        var from = new DateOnly(request.Year, request.Month, 1);
        var to = from.AddMonths(1).AddDays(-1);
        var receipts = await reports.ListWardReceiptsAsync(actor.WardId, from, to, cancellationToken);
        var wardName = await reports.GetWardNameAsync(actor.WardId, cancellationToken) ?? $"Phường {actor.WardId}";

        // Money that stands: a payment owed back (received twice, decision annulled) is not revenue.
        var counted = receipts.Where(row => row.PaymentStatus is null or "SUCCESS").ToList();
        var lines = counted
            .Where(row => row.Kind == "FEE")
            .OrderBy(row => row.IssuedAt)
            .Select(row => new FeeRemittanceLine(
                row.InvoiceNumber, row.IssuedAt, row.PayerName, row.SlotCode, row.Description,
                row.PaymentProvider, row.ProviderReference, row.Amount, Math.Min(row.DepositAmount, row.Amount)))
            .ToArray();
        var fines = counted.Where(row => row.Kind == "PENALTY").ToList();

        var workbook = renderer.RenderFeeRemittanceXlsx(new FeeRemittanceExport(
            wardName, request.Year, request.Month, clock.GetUtcNow().UtcDateTime, lines,
            fines.Count, fines.Sum(row => row.Amount)));
        return new FinanceFile(
            $"bang-ke-nop-ngan-sach_{request.Year}-{request.Month:00}.xlsx",
            ExportCollectionReportQueryHandler.XlsxContentType,
            workbook);
    }
}
