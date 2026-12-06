using System.Globalization;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.Finance;
using StreetBiz.Application.Features.PenaltyReceipts;
using StreetBiz.Application.Features.Tax;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>
/// The whole picture behind a lookup, for the analysis answer: every unpaid item (not only the ones
/// shown as cards), totals by month, the late-payment rate, the tax bands and the rules the system
/// really enforces. Plain numbers in VND; the answer guard checks each figure the model writes
/// against this. Only rules that the code enforces are stated, so the model cannot borrow one.
/// </summary>
public static class ChatbotFacts
{
    private static string D(DateOnly date) => date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);
    private static decimal Pct(decimal ratio) => Math.Round(ratio * 100, 2);

    public static readonly string[] FinanceRules =
    [
        "Phí của cùng một hợp đồng trả theo thứ tự kỳ cũ trước; kỳ sau chỉ trả được khi kỳ trước đã trả (payableNow=false là chưa trả được).",
        "Phí thuê ô thanh toán trong mục Tài chính qua cổng thanh toán; hóa đơn chỉ phát hành sau khi cổng xác nhận đã trả.",
        "Tiền phạt nộp vào tài khoản Kho bạc ghi trong quyết định xử phạt rồi tải biên lai lên; StreetBiz không thu hộ.",
        "Quá hạn nộp phạt: mỗi ngày chậm cộng thêm 0,05% số tiền phạt chưa nộp (latePerDay); hạn nộp là 10 ngày từ khi nhận quyết định hoặc lâu hơn nếu quyết định ghi.",
        "Phí thuê ô quá hạn không có tiền chậm nộp trong hệ thống.",
        "Hợp đồng còn phí quá hạn hoặc tiền phạt chưa nộp thì không trả ô và không chuyển nhượng ô được; khi xét gia hạn, cán bộ phường thấy khoản nợ này là điểm cần xử lý trước.",
        "Hệ thống không tự đình chỉ giấy phép vì nợ phí; giấy phép chỉ hiệu lực khi hợp đồng đang hiệu lực và không bị đình chỉ, việc đình chỉ do cán bộ phường quyết định.",
    ];

    /// <summary>What the system does about overdue rent, from the ward's side (WARD-14, WARD-09, SIDE-07, BR-27).</summary>
    public static readonly string[] WardDebtRules =
    [
        "Cán bộ phường có thể gửi nhắc nợ cho từng hợp đồng ở màn hình Danh sách nợ, tối đa 1 lần mỗi ngày, chỉ với phí đã quá hạn.",
        "Hợp đồng còn phí quá hạn thì không gia hạn được, không trả ô được và không chuyển nhượng ô được cho tới khi trả hết.",
        "Phí thuê ô quá hạn không có tiền chậm nộp trong hệ thống.",
        "Nợ phí thuê ô không có trong danh mục loại vi phạm của hệ thống; hệ thống không tự đình chỉ giấy phép hay chấm dứt hợp đồng vì nợ phí.",
        "Người bán thanh toán phí trên StreetBiz qua cổng thanh toán; hóa đơn chỉ phát hành sau khi cổng xác nhận đã trả.",
    ];

    /// <summary>Every unpaid fee instalment and fine, in paying order, with month totals and the rules.</summary>
    public static object Finance(IReadOnlyList<ChatbotPayable> ranked, decimal total, DateOnly today) => new
    {
        today = D(today),
        totalDue = total,
        overdueTotal = ranked.Where(i => i.Overdue).Sum(i => i.Amount),
        overdueCount = ranked.Count(i => i.Overdue),
        dueWithin30DaysTotal = ranked.Where(i => !i.Overdue && i.DaysLeft is <= ChatbotPayables.HorizonDays).Sum(i => i.Amount),
        feesTotal = ranked.Where(i => i.Kind == ChatbotPayable.Fee).Sum(i => i.Amount),
        finesTotal = ranked.Where(i => i.Kind == ChatbotPayable.Fine).Sum(i => i.Amount),
        payables = ranked.Take(40).Select((i, n) => new
        {
            order = n + 1,
            kind = i.Kind == ChatbotPayable.Fee ? "phí thuê ô" : "tiền phạt",
            title = i.Title,
            slot = i.SlotCode,
            period = i.Period,
            violation = i.Kind == ChatbotPayable.Fine ? i.Subtitle : null,
            dueDate = i.DueDate is { } due ? D(due) : null,
            amount = i.Amount,
            daysOverdue = i.DaysOverdue,
            daysLeft = i.DaysLeft,
            lateAmountSoFar = i.LateAmount > 0 ? i.LateAmount : (decimal?)null,
            latePerDay = i.Kind == ChatbotPayable.Fine
                ? decimal.Round(i.Amount * PenaltyPaymentTerms.LateRatePerDay, 0, MidpointRounding.AwayFromZero) : (decimal?)null,
            payableNow = i.PayableNow,
        }),
        byMonth = ranked.Where(i => i.DueDate is not null).GroupBy(i => (i.DueDate!.Value.Year, i.DueDate.Value.Month))
            .OrderBy(g => g.Key).Select(g => new
            {
                month = $"{g.Key.Month:00}/{g.Key.Year}",
                total = g.Sum(i => i.Amount),
                items = g.Count(),
                fees = g.Where(i => i.Kind == ChatbotPayable.Fee).Sum(i => i.Amount),
                fines = g.Where(i => i.Kind == ChatbotPayable.Fine).Sum(i => i.Amount),
            }),
        rules = FinanceRules,
    };

    /// <summary>Unpaid fines with their due dates, the late charge so far and per day, and how to pay.</summary>
    public static object Fines(IReadOnlyList<ChatbotPayable> fines, DateOnly today) => new
    {
        today = D(today),
        unpaidFinesTotal = fines.Sum(f => f.Amount),
        unpaidFines = fines.Take(20).Select(f => new
        {
            title = f.Title,
            slot = f.SlotCode,
            violation = f.Subtitle,
            amount = f.Amount,
            dueDate = f.DueDate is { } due ? D(due) : null,
            daysOverdue = f.DaysOverdue,
            daysLeft = f.DaysLeft,
            lateAmountSoFar = f.LateAmount > 0 ? f.LateAmount : (decimal?)null,
            latePerDay = decimal.Round(f.Amount * PenaltyPaymentTerms.LateRatePerDay, 0, MidpointRounding.AwayFromZero),
        }),
        rules = FinanceRules.Skip(2).Take(2).Append(FinanceRules[5]).ToArray(),
    };

    /// <summary>All fee instalments (paid and unpaid) with month totals, for questions about the schedule.</summary>
    public static object Fees(IReadOnlyList<FeeItemDto> items, IReadOnlyList<ChatbotPayable> unpaid, DateOnly today) => new
    {
        today = D(today),
        unpaidTotal = unpaid.Sum(i => i.Amount),
        paidTotal = items.Where(f => f.ItemStatus == FeeItemStatuses.Paid).Sum(f => f.Amount),
        instalments = items.OrderBy(f => f.DueDate).ThenBy(f => f.FeeItemId).Take(40).Select(f => new
        {
            slot = f.SlotCode, period = f.PeriodLabel, dueDate = D(f.DueDate), amount = f.Amount,
            status = f.ItemStatus switch
            {
                FeeItemStatuses.Paid => "đã thanh toán", FeeItemStatuses.Overdue => "quá hạn", FeeItemStatuses.Pending => "chưa thanh toán", _ => "không còn phải trả",
            },
            paidOn = f.PaidAt is { } paid ? D(DateOnly.FromDateTime(DateTime.SpecifyKind(paid, DateTimeKind.Utc).AddHours(7))) : null,
        }),
        byMonth = items.GroupBy(f => (f.DueDate.Year, f.DueDate.Month)).OrderBy(g => g.Key).Select(g => new
        {
            month = $"{g.Key.Month:00}/{g.Key.Year}",
            total = g.Sum(f => f.Amount),
            paid = g.Where(f => f.ItemStatus == FeeItemStatuses.Paid).Sum(f => f.Amount),
            unpaid = g.Where(f => f.ItemStatus is FeeItemStatuses.Pending or FeeItemStatuses.Overdue).Sum(f => f.Amount),
        }),
        rules = FinanceRules.Take(2).ToArray(),
    };

    /// <summary>Revenue, the threshold and bands, the estimate and how it is worked out, the deadline.</summary>
    public static object Tax(TaxOverviewDto overview, TaxEstimateDto? estimate)
    {
        var p = overview.Policy;
        return new
        {
            taxYear = overview.TaxYear,
            today = D(overview.Today),
            revenue = new { total = overview.Revenue.Total, fromStreetBizOrders = overview.Revenue.Online, recordedByYou = overview.Revenue.Recorded },
            revenueByMonth = overview.Months.Where(m => m.Total > 0).Select(m => new { month = $"{m.Month:00}/{overview.TaxYear}", total = m.Total, online = m.Online, recorded = m.Recorded }),
            threshold = p.RevenueThreshold,
            percentOfThreshold = Pct(overview.ThresholdRatio),
            overThresholdBy = overview.Revenue.Total > p.RevenueThreshold ? overview.Revenue.Total - p.RevenueThreshold : 0,
            remainingToThreshold = overview.RemainingToThreshold,
            level = overview.Level,
            group = overview.Group, groupDescription = overview.GroupDescription,
            groups = new[]
            {
                new { group = "Nhóm 1", from = 0m, to = (decimal?)p.RevenueThreshold, meaning = "không phải nộp GTGT, TNCN" },
                new { group = "Nhóm 2", from = p.RevenueThreshold, to = (decimal?)p.Group2Ceiling, meaning = "doanh thu trên ngưỡng đến mức trần nhóm 2" },
                new { group = "Nhóm 3", from = p.Group2Ceiling, to = (decimal?)p.Group3Ceiling, meaning = "doanh thu trên trần nhóm 2 đến trần nhóm 3" },
                new { group = "Nhóm 4", from = p.Group3Ceiling, to = (decimal?)null, meaning = "doanh thu trên trần nhóm 3" },
            },
            eInvoiceThreshold = p.EInvoiceThreshold,
            projection = overview.Projection.Enough
                ? new { projectedYearRevenue = overview.Projection.ProjectedRevenue, dailyRate = Math.Round(overview.Projection.DailyRate, 0), daysOfData = overview.Projection.DaysOfData,
                        crossingDate = overview.Projection.CrossingDate is { } cross ? D(cross) : null }
                : null,
            estimate = estimate is null ? null : new
            {
                industry = estimate.IndustryName,
                taxable = estimate.Taxable,
                vatRatePercent = Pct(estimate.VatRate), pitRatePercent = Pct(estimate.PitRate),
                vat = estimate.Vat, pitBase = estimate.PitBase, pit = estimate.PitOnRevenue, total = estimate.TotalOnRevenue,
                effectiveRatePercent = Pct(estimate.EffectiveRate),
                pitDeductsThreshold = estimate.PitDeductsThreshold,
                howVat = "Thuế GTGT = doanh thu × tỷ lệ GTGT của ngành.",
                howPit = estimate.PitDeductsThreshold
                    ? "Thuế TNCN = (doanh thu − ngưỡng) × tỷ lệ TNCN của ngành; pitBase là phần doanh thu vượt ngưỡng."
                    : "Thuế TNCN = doanh thu × tỷ lệ TNCN của ngành.",
            },
            nextDeadline = overview.NextDeadline is { } next ? new { task = next.Label, dueDate = D(next.DueDate), daysLeft = next.DaysLeft } : null,
            todo = overview.Obligations.Where(o => o.Kind == "TODO" && o.Done == false).Select(o => o.Title).Take(5),
            legalBasis = p.LegalBasis,
            note = "Số liệu ước tính theo dữ liệu StreetBiz, chỉ để tham khảo; số phải nộp do cơ quan thuế xác định. StreetBiz không kê khai hay thu thuế.",
        };
    }
}
