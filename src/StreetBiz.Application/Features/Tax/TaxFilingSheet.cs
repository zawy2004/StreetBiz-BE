using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.Tax;

/// <summary>
/// What a household needs in front of it when it files one period with the tax office itself: the
/// form to use, the figures StreetBiz recorded for the period, a reference tax for a quarter, and
/// the steps on the official channels. StreetBiz does not file anything; the sheet (and its PDF
/// draft) is a worksheet the household checks against its own book before filing.
/// </summary>
public static class TaxFilingForms
{
    /// <summary>Revenue notice of a household at or under the threshold (TT 18/2026).</summary>
    public const string Notice = "01/TKN-CNKD";

    /// <summary>Periodic declaration of a household above the threshold (TT 18/2026).</summary>
    public const string Declaration = "01/CNKD";

    public static (string Code, string Name) For(string periodType) => periodType == TaxPeriodTypes.Quarter
        ? (Declaration, "Tờ khai thuế đối với hộ kinh doanh, cá nhân kinh doanh")
        : (Notice, "Thông báo doanh thu thực tế của hộ kinh doanh, cá nhân kinh doanh");

    public const string FormsNote =
        "Mẫu biểu theo Thông tư 18/2026/TT-BTC; Bộ Tài chính có thể đã sửa đổi mẫu. Dùng mẫu đang hiển thị trên eTax Mobile hoặc Cổng thuế điện tử.";
}

public sealed record TaxFilingChannelDto(string Name, string Description, string? Url);

public sealed record TaxFilingSheetDto(
    int TaxYear,
    string PeriodType,
    int PeriodNo,
    string Label,
    DateOnly Start,
    DateOnly End,
    DateOnly DueDate,
    string Status,
    bool Required,
    string FormCode,
    string FormName,
    string FormsNote,
    string VendorName,
    string? BusinessName,
    string? TaxCode,
    string IndustryCode,
    string IndustryName,
    decimal VatRate,
    decimal PitRate,
    decimal Online,
    decimal Recorded,
    decimal Total,
    decimal CumulativeThroughEnd,
    decimal Threshold,
    bool Taxable,
    decimal? VatEstimate,
    decimal? PitEstimate,
    string? PitNote,
    IReadOnlyList<TaxMonthRevenueDto> Months,
    IReadOnlyList<string> Steps,
    IReadOnlyList<TaxFilingChannelDto> Channels,
    string Disclaimer);

public sealed record GetTaxFilingSheetQuery(int Year, string PeriodType, int PeriodNo) : IRequest<TaxFilingSheetDto>;

public sealed class GetTaxFilingSheetQueryValidator : AbstractValidator<GetTaxFilingSheetQuery>
{
    public GetTaxFilingSheetQueryValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2026, 2100);
        RuleFor(x => x.PeriodType).Must(type => type is TaxPeriodTypes.Year or TaxPeriodTypes.Half or TaxPeriodTypes.Quarter)
            .WithMessage("Loại kỳ phải là YEAR, HALF hoặc QUARTER.");
        RuleFor(x => x.PeriodNo).InclusiveBetween(0, 4);
    }
}

public sealed class GetTaxFilingSheetQueryHandler(
    IVendorContext vendorContext,
    ITaxRepository repository,
    TimeProvider clock) : IRequestHandler<GetTaxFilingSheetQuery, TaxFilingSheetDto>
{
    public async Task<TaxFilingSheetDto> Handle(GetTaxFilingSheetQuery request, CancellationToken cancellationToken)
    {
        var vendorId = await vendorContext.RequireVendorIdAsync(cancellationToken);
        return await TaxFilingSheets.BuildAsync(repository, vendorId, request, TaxStandings.Today(clock), cancellationToken);
    }
}

public sealed record ExportTaxFilingSheetQuery(int Year, string PeriodType, int PeriodNo) : IRequest<FinanceFile>;

public sealed class ExportTaxFilingSheetQueryValidator : AbstractValidator<ExportTaxFilingSheetQuery>
{
    public ExportTaxFilingSheetQueryValidator()
    {
        RuleFor(x => x.Year).InclusiveBetween(2026, 2100);
        RuleFor(x => x.PeriodType).Must(type => type is TaxPeriodTypes.Year or TaxPeriodTypes.Half or TaxPeriodTypes.Quarter);
        RuleFor(x => x.PeriodNo).InclusiveBetween(0, 4);
    }
}

public sealed class ExportTaxFilingSheetQueryHandler(
    IVendorContext vendorContext,
    ITaxRepository repository,
    ITaxDocumentRenderer renderer,
    TimeProvider clock) : IRequestHandler<ExportTaxFilingSheetQuery, FinanceFile>
{
    public async Task<FinanceFile> Handle(ExportTaxFilingSheetQuery request, CancellationToken cancellationToken)
    {
        var vendorId = await vendorContext.RequireVendorIdAsync(cancellationToken);
        var sheet = await TaxFilingSheets.BuildAsync(
            repository, vendorId, new GetTaxFilingSheetQuery(request.Year, request.PeriodType, request.PeriodNo),
            TaxStandings.Today(clock), cancellationToken);
        var content = renderer.RenderFilingSheetPdf(sheet, clock.GetUtcNow().UtcDateTime);
        var suffix = request.PeriodType switch
        {
            TaxPeriodTypes.Quarter => $"quy-{request.PeriodNo}",
            TaxPeriodTypes.Half => "6-thang-dau",
            _ => "nam",
        };
        return new FinanceFile($"so-lieu-khai-thue-{request.Year}-{suffix}.pdf", "application/pdf", content);
    }
}

internal static class TaxFilingSheets
{
    public static async Task<TaxFilingSheetDto> BuildAsync(
        ITaxRepository repository, long vendorId, GetTaxFilingSheetQuery request, DateOnly today, CancellationToken cancellationToken)
    {
        var standing = await TaxStandings.LoadAsync(repository, vendorId, request.Year, today, cancellationToken);
        var policy = standing.Policy;
        var period = TaxCalendar.Find(standing.TaxYear, request.PeriodType, request.PeriodNo, policy)
            ?? throw new NotFoundException(TaxMessages.DeclarationNotFound);
        var filings = await repository.ListDeclarationsAsync(vendorId, standing.TaxYear, cancellationToken);
        var view = TaxPeriodViews.Build(policy, standing.TaxYear, today, standing.Days, filings, standing.BusinessStart)
            .Single(p => p.PeriodType == period.Type && p.PeriodNo == period.No);
        var (ownerName, businessName) = await repository.GetVendorIdentityAsync(vendorId, cancellationToken);

        var through = today < period.End ? today : period.End;
        var inPeriod = standing.Days.Where(day => day.Date >= period.Start && day.Date <= through).ToList();
        var online = inPeriod.Sum(day => day.Online);
        var recorded = inPeriod.Sum(day => day.Recorded);
        var total = online + recorded;
        var yearStart = new DateOnly(standing.TaxYear, 1, 1);
        var cumulative = standing.Days.Where(day => day.Date >= yearStart && day.Date <= through).Sum(day => day.Total);
        var before = standing.Days.Where(day => day.Date >= yearStart && day.Date < period.Start).Sum(day => day.Total);
        var taxable = cumulative > policy.RevenueThreshold;

        // A quarter's reference tax: VAT on the quarter's revenue once the year is above the
        // threshold; PIT by the revenue method on the part of the threshold-exceeding revenue that
        // falls in this quarter (what earlier quarters already counted is not counted twice).
        decimal? vat = null;
        decimal? pit = null;
        string? pitNote = null;
        if (period.Type == TaxPeriodTypes.Quarter && taxable)
        {
            vat = Round(total * standing.Industry.VatRate);
            var baseNow = policy.PitDeductsThreshold
                ? Math.Max(0, cumulative - policy.RevenueThreshold) - Math.Max(0, before - policy.RevenueThreshold)
                : total;
            pit = Round(baseNow * standing.Industry.PitRate);
            pitNote = cumulative <= policy.Group2Ceiling
                ? "Thuế TNCN theo cách tỷ lệ trên doanh thu (phần vượt ngưỡng). Nếu chọn cách tính theo thu nhập, khai doanh thu và chi phí thực tế."
                : "Doanh thu vượt " + TaxFormat.Money(policy.Group2Ceiling) + ": thuế TNCN bắt buộc tính theo thu nhập (doanh thu − chi phí); số trên chỉ để tham khảo.";
        }

        var form = TaxFilingForms.For(period.Type);
        var months = TaxStandings.Months(inPeriod).Where(month =>
            month.Month >= period.Start.Month && month.Month <= period.End.Month).ToArray();
        return new TaxFilingSheetDto(
            standing.TaxYear, period.Type, period.No, period.Label, period.Start, period.End, period.Due,
            view.Status, view.Required, form.Code, form.Name, TaxFilingForms.FormsNote,
            ownerName, businessName, standing.Profile?.TaxCode, standing.Industry.Code, standing.Industry.Name,
            standing.Industry.VatRate, standing.Industry.PitRate,
            online, recorded, total, cumulative, policy.RevenueThreshold, taxable, vat, pit, pitNote,
            months,
            Steps(period, form.Code, online, recorded, total, cumulative, policy, vat, pit),
            Channels,
            TaxMessages.Disclaimer);
    }

    public static readonly IReadOnlyList<TaxFilingChannelDto> Channels =
    [
        new("eTax Mobile",
            "Ứng dụng của cơ quan thuế trên điện thoại: khai, nộp thuế và tra cứu nghĩa vụ. Đăng nhập bằng mã số thuế (với hộ kinh doanh là số định danh cá nhân).",
            null),
        new("Cổng thuế điện tử",
            "Khai và nộp trên máy tính tại thuedientu.gdt.gov.vn (mục dành cho cá nhân, hộ kinh doanh).",
            "https://thuedientu.gdt.gov.vn"),
        new("Thuế cơ sở quản lý địa bàn",
            "Nộp hồ sơ giấy hoặc nhờ hướng dẫn trực tiếp tại cơ quan thuế quản lý phường nơi bạn kinh doanh.",
            null),
    ];

    private static IReadOnlyList<string> Steps(
        TaxPeriod period, string form, decimal online, decimal recorded, decimal total, decimal cumulative,
        TaxPolicyRow policy, decimal? vat, decimal? pit)
    {
        var steps = new List<string>
        {
            "Mở eTax Mobile hoặc Cổng thuế điện tử (thuedientu.gdt.gov.vn) và đăng nhập bằng mã số thuế của hộ.",
            $"Chọn khai thuế cho hộ, cá nhân kinh doanh và mở mẫu {form}, kỳ: {period.Label.ToLowerInvariant()}.",
            $"Đối chiếu doanh thu của kỳ: {Money(total)} (đơn hàng StreetBiz {Money(online)} + bán trực tiếp {Money(recorded)}). " +
            "Cộng thêm phần bán chưa ghi vào StreetBiz nếu có: số khai phải là doanh thu thực tế của bạn.",
        };

        if (period.Type == TaxPeriodTypes.Quarter)
        {
            steps.Add($"Doanh thu luỹ kế từ đầu năm đến hết kỳ: {Money(cumulative)} (ngưỡng {TaxFormat.Money(policy.RevenueThreshold)}).");
            if (vat is { } v && pit is { } p)
            {
                steps.Add($"Số thuế tham khảo của kỳ: GTGT {Money(v)}, TNCN {Money(p)}. Phần mềm của cơ quan thuế tự tính lại; số đó là số phải nộp.");
            }

            steps.Add("Nộp thuế ngay trên eTax Mobile (liên kết tài khoản ngân hàng) hoặc tại ngân hàng bằng giấy nộp tiền có mã của cơ quan thuế.");
        }
        else
        {
            steps.Add("Hộ có doanh thu không vượt ngưỡng chỉ thông báo doanh thu, không phải nộp thuế GTGT, TNCN. " +
                      "Nếu đã khai thuế theo quý trong năm thì phần đã khai không phải thông báo lại.");
        }

        steps.Add("Gửi tờ khai, lưu mã giao dịch hoặc biên nhận, rồi quay lại StreetBiz bấm \"Tôi đã nộp\" và nhập mã đó.");
        return steps;
    }

    private static decimal Round(decimal value) => decimal.Round(value, 0, MidpointRounding.AwayFromZero);

    private static string Money(decimal value) => $"{value:N0} đ".Replace(',', '.');
}
