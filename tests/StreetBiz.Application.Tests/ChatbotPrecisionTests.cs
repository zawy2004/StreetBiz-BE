using System.Text.Json;
using Moq;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.Commerce;
using StreetBiz.Application.DTOs.Community;
using StreetBiz.Application.DTOs.Finance;
using StreetBiz.Application.Features.Chatbot;
using StreetBiz.Application.Features.Commerce;
using StreetBiz.Application.Features.CommunityVendors;
using StreetBiz.Application.Features.Finance.GetSummary;
using StreetBiz.Application.Features.Finance.ListFeeItems;
using StreetBiz.Application.Features.Finance.ListPenalties;
using StreetBiz.Application.Features.PenaltyReceipts;
using StreetBiz.Application.Features.Tax;
using StreetBiz.Application.Features.WardCompliance;

namespace StreetBiz.Application.Tests;

/// <summary>
/// Specific, accurate answers: each common question reaches the lookup that holds its answer, and the
/// first sentence states that answer (what to pay first, the tax position, the stall's permit…) from data.
/// </summary>
public sealed class ChatbotPrecisionTests
{
    private static readonly DateOnly Today = new(2026, 12, 5);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static readonly TimeProvider Clock = new FixedClock(new DateTimeOffset(2026, 12, 5, 2, 0, 0, TimeSpan.Zero));

    private static ChatbotActor As(string role) => role == "GUEST" ? ChatbotActor.Guest : new(7, 3, role, role == "WARD_AUTHORITY" ? 10 : null, role == "VENDOR" ? 5 : null);

    private static ChatbotTools Tools(ChatbotServiceTests.Fixture f) => new(f.Sender.Object, f.Actors.Object, new(), Clock, f.Lists.Object);

    // ------------------------------------------------------------------ routing

    [Theory]
    [InlineData("VENDOR", "phần nào cần thanh toán trước trong khoản phí nợ", "vendor.finance")]
    [InlineData("VENDOR", "khoản nào tôi cần trả trước", "vendor.finance")]
    [InlineData("VENDOR", "tôi đang nợ bao nhiêu", "vendor.finance")]
    [InlineData("VENDOR", "khoản phí nào sắp đến hạn", "vendor.finance")]
    [InlineData("VENDOR", "mức thuế của tôi như nào", "vendor.tax")]
    [InlineData("VENDOR", "tôi phải đóng thuế bao nhiêu", "vendor.tax")]
    [InlineData("VENDOR", "tôi có phải nộp thuế không", "vendor.tax")]
    [InlineData("VENDOR", "doanh thu của tôi đã vượt ngưỡng chưa", "vendor.tax")]
    [InlineData("VENDOR", "đơn thuê của tôi", "vendor.rentals")]
    [InlineData("VENDOR", "hợp đồng nào sắp hết hạn", "vendor.contracts")]
    [InlineData("WARD_AUTHORITY", "hôm nay tôi cần xử lý gì trước", "account.next_steps")]
    [InlineData("WARD_AUTHORITY", "có bao nhiêu ô còn trống", "ward.dashboard")]
    [InlineData("WARD_AUTHORITY", "tháng này phường thu được bao nhiêu", "ward.collection")]
    [InlineData("WARD_AUTHORITY", "tháng 11 thu được bao nhiêu", "ward.collection")]
    [InlineData("WARD_AUTHORITY", "vi phạm nào chưa nộp phạt", "ward.violations")]
    [InlineData("WARD_AUTHORITY", "hộ nào doanh thu vượt ngưỡng thuế", "ward.tax")]
    [InlineData("WARD_AUTHORITY", "đơn thuê nào đang chờ lâu nhất", "ward.rentals")]
    [InlineData("WARD_AUTHORITY", "có bao nhiêu hồ sơ đang chờ duyệt", "ward.registrations")]
    [InlineData("WARD_AUTHORITY", "có bao nhiêu đơn thuê đang chờ", "ward.rentals")]
    [InlineData("WARD_AUTHORITY", "phường có bao nhiêu quầy", "ward.dashboard")]
    [InlineData("CUSTOMER", "tôi đã chi bao nhiêu tiền tháng này", "customer.spending")]
    [InlineData("PLATFORM_ADMIN", "mức thuế hộ kinh doanh năm nay cấu hình thế nào", "admin.tax_policy")]
    [InlineData("PLATFORM_ADMIN", "bao nhiêu tài khoản bị khóa", "admin.accounts")]
    public void Each_common_question_reaches_the_lookup_that_answers_it(string role, string question, string tool) =>
        Assert.Equal(tool, ChatbotIntent.Tool(role, question));

    [Theory]
    [InlineData("tiền thuê ô tháng này là bao nhiêu")]
    [InlineData("tôi muốn thuê ô ở Bạch Đằng")]
    [InlineData("giá thuê ô bao nhiêu")]
    public void Rent_is_never_mistaken_for_tax(string question) => Assert.False(ChatbotIntent.AsksTax(question));

    [Theory]
    [InlineData("mức thuế của tôi như nào")]
    [InlineData("muc thue cua toi")]
    [InlineData("nop thue o dau")]
    [InlineData("ngưỡng doanh thu chịu thuế là bao nhiêu")]
    public void Tax_is_recognised_with_or_without_accents(string question) => Assert.True(ChatbotIntent.AsksTax(question));

    [Theory]
    [InlineData("tôi đang nợ bao nhiêu")]
    [InlineData("hôm nay tôi cần xử lý gì trước")]
    [InlineData("có bao nhiêu ô còn trống")]
    [InlineData("tôi đã chi bao nhiêu tiền tháng này")]
    [InlineData("mức thuế của tôi như nào")]
    [InlineData("vi phạm nào chưa nộp phạt")]
    public void Plain_questions_about_money_queues_and_tax_are_in_scope(string question) => Assert.True(ChatbotScope.InScope(question));

    [Fact]
    public void Off_topic_requests_are_still_refused() => Assert.False(ChatbotScope.InScope("viết code python sắp xếp mảng"));

    [Theory]
    [InlineData("tháng này phường thu được bao nhiêu", "2026-12-01", "2026-12-05")]
    [InlineData("tháng trước thu được bao nhiêu", "2026-11-01", "2026-11-30")]
    [InlineData("tháng 11 thu được bao nhiêu", "2026-11-01", "2026-11-30")]
    [InlineData("tuần này thu được bao nhiêu", "2026-11-30", "2026-12-05")]
    public void A_named_period_becomes_the_collection_report_range(string question, string from, string to)
    {
        var args = JsonSerializer.Deserialize<JsonElement>(ChatbotIntent.Arguments("ward.collection", question, Today));
        Assert.Equal(from, args.GetProperty("from").GetString());
        Assert.Equal(to, args.GetProperty("to").GetString());
    }

    [Theory]
    [InlineData("vi phạm nào chưa nộp phạt", "UNPAID")]
    [InlineData("vi phạm nào đang chờ xử phạt", "PENDING_SANCTION")]
    public void A_violation_question_filters_by_its_stage(string question, string status) =>
        Assert.Equal(status, JsonSerializer.Deserialize<JsonElement>(ChatbotIntent.Arguments("ward.violations", question, Today)).GetProperty("status").GetString());

    [Theory]
    [InlineData("quầy Bánh mì Cô Lan có giấy phép không", "permit")]
    [InlineData("quán bún chả Hải Châu bán những món gì", "menu")]
    [InlineData("quán Bánh mì Cô Lan mấy giờ mở cửa", "hours")]
    public void A_question_about_one_named_stall_is_recognised(string question, string focus) =>
        Assert.Equal(focus, ChatbotIntent.StoreAsk("CUSTOMER", question));

    [Theory]
    [InlineData("quán nào bán bún chả gần đây")]
    [InlineData("có quầy nào có giấy phép không")]
    public void A_search_for_any_stall_is_not_a_named_stall(string question) => Assert.Null(ChatbotIntent.StoreAsk("CUSTOMER", question));

    // ------------------------------------------------------------------ store matching

    private static StorefrontSummaryDto Shop(long id, string name, long vendorId = 50, bool open = true) =>
        new(id, name, null, null, vendorId, "123 Bạch Đằng", 10, "Phường Hải Châu", "Bạch Đằng", "BD-0" + id, 16.07m, 108.22m, null, open,
            [], null, 0, 3, 15_000, []);

    [Fact]
    public void A_stall_is_found_from_its_own_words_even_with_one_missing()
    {
        var stores = new[] { Shop(1, "Bánh mì & Xôi Cô Lan"), Shop(2, "Cơm gà Cô Ba"), Shop(3, "Bún chả Hải Châu"), Shop(4, "Mì Quảng Hải Châu") };
        Assert.Equal(1, ChatbotStores.Match("quầy Bánh mì Cô Lan có giấy phép không", stores)?.StorefrontId);
        Assert.Equal(3, ChatbotStores.Match("quán bún chả Hải Châu bán những món gì", stores)?.StorefrontId);
        Assert.Null(ChatbotStores.Match("quán có cơm gà không", stores));
        Assert.Null(ChatbotStores.Match("quán phở Hà Nội bán gì", stores));
    }

    // ------------------------------------------------------------------ what to pay first

    private static FeeItemDto Fee(long id, long contract, string slot, string period, DateOnly due, decimal amount, string status = FeeItemStatuses.Pending) =>
        new(id, contract, slot, period, due, amount, status, status == FeeItemStatuses.Paid ? DateTime.UtcNow : null);

    private static readonly FeeItemDto[] Fees =
    [
        Fee(1, 1, "BD-01", "Kỳ 1/3 · Tháng 11/2026", new(2026, 11, 3), 1_550_000, FeeItemStatuses.Paid),
        Fee(2, 1, "BD-01", "Kỳ 2/3 · Tháng 12/2026", new(2026, 12, 3), 900_000, FeeItemStatuses.Overdue),
        Fee(3, 1, "BD-01", "Kỳ 3/3 · Tháng 01/2027", new(2027, 1, 2), 900_000),
        Fee(10, 3, "BD-05", "Kỳ 1/2 · Tháng 12/2026", new(2026, 12, 11), 1_640_000),
        Fee(20, 10, "BD-02", "Kỳ 9/13 · Tháng 05/2027", new(2027, 5, 3), 990_000),
    ];

    private static readonly PenaltyListDto[] Fines =
    [
        new(2, 2, "BLOCK_PEDESTRIAN", "Cản trở lối đi bộ dành cho người đi đường", "BD-08", 1_000_000, PenaltyStatuses.Unpaid, new(2026, 11, 30, 9, 0, 0, DateTimeKind.Utc), null),
        new(3, 3, "WASTE_DISPOSAL", "Xả rác", "BD-01", 750_000, PenaltyStatuses.Waived, new(2026, 11, 23, 9, 0, 0, DateTimeKind.Utc), null),
    ];

    [Fact]
    public void Overdue_comes_first_then_the_nearest_due_date_and_a_fine_before_a_fee_on_the_same_footing()
    {
        var ranked = ChatbotPayables.Rank(Fees, Fines, new Dictionary<long, DateOnly?> { [2] = new(2026, 12, 10) }, new Dictionary<long, decimal>(), Today);

        Assert.Equal(["FEE:2", "FINE:2", "FEE:10", "FEE:3", "FEE:20"], ranked.Select(r => $"{r.Kind}:{r.Id}"));
        Assert.Equal(2, ranked[0].DaysOverdue);
        Assert.Equal(5, ranked[1].DaysLeft);
        // FEE-01: a contract's later instalment is only payable after the earlier one.
        Assert.False(ranked.Single(r => r.Id == 3 && r.Kind == "FEE").PayableNow);
        Assert.DoesNotContain(ranked, r => r.Kind == "FINE" && r.Id == 3);
        Assert.False(ChatbotPayables.Soon(ranked.Single(r => r.Id == 20), Today));
    }

    private static ChatbotServiceTests.Fixture FinanceFixture()
    {
        var f = new ChatbotServiceTests.Fixture();
        f.Actors.Setup(a => a.RequireAsync(It.IsAny<CancellationToken>())).ReturnsAsync(As("VENDOR"));
        f.Sender.Setup(s => s.Send(It.IsAny<GetFinanceSummaryQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceSummaryDto(4_430_000, 1_000_000, 5_430_000, 1, new(2026, 12, 11)));
        f.Sender.Setup(s => s.Send(It.IsAny<ListFeeItemsQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(Fees);
        f.Sender.Setup(s => s.Send(It.IsAny<ListPenaltiesQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(Fines.Where(p => p.PenaltyStatus == PenaltyStatuses.Unpaid).ToArray());
        f.Sender.Setup(s => s.Send(It.IsAny<GetPenaltyTreasuryQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(
            new PenaltyTreasuryDto(2, 1_000_000, null, "Cản trở lối đi bộ", "BD-08", "Phường Hải Châu", PenaltyStatuses.Unpaid, DateTime.UtcNow, true, [], null,
                new DateOnly(2026, 12, 10), 0, 0, null, "NOP PHAT", null, null));
        return f;
    }

    [Fact]
    public async Task What_to_pay_first_names_the_overdue_instalment_and_keeps_future_ones_out_of_the_way()
    {
        using var f = FinanceFixture();
        var result = await Tools(f).ExecuteAsync(As("VENDOR"), "vendor.finance", "{}", "khoản nào trả trước", default);

        Assert.Equal("stat", result.Cards[0].Kind);
        Assert.Equal("Phí ô BD-01 · Kỳ 2/3", result.Cards[1].Title);
        Assert.Equal("danger", result.Cards[1].Tone);
        Assert.Equal("/vendor/finance/fees/2/payment", result.Actions.Single(a => a.Id == result.Cards[1].ActionId).Route);
        Assert.Equal("Tiền phạt ô BD-08", result.Cards[2].Title);
        // The May 2027 instalment is summed as "not yet due", not listed as something to pay now.
        Assert.DoesNotContain(result.Cards, c => c.Title.Contains("Kỳ 9/13", StringComparison.Ordinal));
        Assert.Equal(ChatbotLayouts.PriorityList, ChatbotLayouts.For([result]));

        var first = ChatbotSummaries.Lead([result], "phần nào cần thanh toán trước trong khoản phí nợ")!;
        Assert.StartsWith("Nên trả trước **Phí ô BD-01 · Kỳ 2/3** (900.000 VND, quá hạn 2 ngày) vì đã quá hạn.", first);
        Assert.Contains("**Tiền phạt ô BD-08** (1.000.000 VND, hạn 10/12/2026, còn 5 ngày)", first);
        Assert.Contains("1 kỳ phí còn lại (990.000 VND, đến 03/05/2027) chưa đến hạn", first);

        var total = ChatbotSummaries.Lead([result], "tôi đang nợ bao nhiêu")!;
        Assert.StartsWith("Bạn còn phải trả tổng **5.430.000 VND**, trong đó **900.000 VND đã quá hạn**", total);
    }

    [Fact]
    public async Task With_nothing_due_for_30_days_the_answer_says_so_instead_of_asking_to_pay()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Sender.Setup(s => s.Send(It.IsAny<GetFinanceSummaryQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FinanceSummaryDto(990_000, 0, 990_000, 0, new(2027, 5, 3)));
        f.Sender.Setup(s => s.Send(It.IsAny<ListFeeItemsQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync([Fees[^1]]);
        f.Sender.Setup(s => s.Send(It.IsAny<ListPenaltiesQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var result = await Tools(f).ExecuteAsync(As("VENDOR"), "vendor.finance", "{}", "khoản nào trả trước", default);

        Assert.Equal("Hiện bạn **không có khoản nào quá hạn hay đến hạn trong 30 ngày tới**. Còn 1 kỳ phí chưa đến hạn, tổng **990.000 VND**; kỳ gần nhất có hạn **03/05/2027**.",
            ChatbotSummaries.Lead([result], "khoản nào trả trước"));
    }

    [Fact]
    public async Task A_vendor_asking_what_to_pay_first_gets_the_ranked_answer_without_a_model()
    {
        using var f = FinanceFixture();
        var model = new ChatbotServiceTests.Model("GROQ");
        var answer = (await f.Service(model).SendAsync("conversation", f.Request with { Content = "phần nào cần thanh toán trước trong khoản phí nợ" }, default)).AssistantMessage;

        Assert.Equal(0, model.Calls);
        Assert.Equal(ChatbotLayouts.PriorityList, answer.Layout);
        Assert.StartsWith("Nên trả trước **Phí ô", answer.Content);
    }

    // ------------------------------------------------------------------ tax

    private static TaxPolicyDto Policy() => new(2, 2026, 2, false, "Nghị định 141/2026/NĐ-CP", 1_000_000_000, 1_000_000_000, 3_000_000_000, 50_000_000_000,
        true, 0.15m, 0.17m, 0.2m, 1, 31, 0.8m, null, DateTime.UtcNow,
        [new("FOOD_SERVICE", "Ăn uống (quán, xe đẩy, bán rong)", 0.03m, 0.015m, null), new("GOODS", "Bán hàng hoá", 0.01m, 0.005m, null)], 7, 31, 3, 31);

    private static TaxOverviewDto Overview(decimal revenue, string group, string level, decimal ratio) => new(
        2026, Today, false, Policy(), new(60_000, revenue - 60_000, revenue), group, "Doanh thu trên 1 tỷ đồng đến 3 tỷ đồng/năm", level, ratio,
        Math.Max(0, 1_000_000_000 - revenue), new(true, 338, 3_155_799, 1_148_710_769, group, level, true, null),
        [new("BANK_ACCOUNTS_NOTICE", "Thông báo tài khoản ngân hàng", "Gửi cơ quan thuế danh sách tài khoản.", "TODO", false)], [],
        new("HALF", 1, "Thông báo doanh thu 6 tháng đầu năm 2026", new(2026, 7, 31), -127, "OVERDUE"),
        new(true, "048090001234", "FOOD_SERVICE", "Ăn uống", false, true, null), [], TaxMessages.Disclaimer);

    [Fact]
    public async Task My_tax_states_the_threshold_position_the_estimate_and_the_late_notice_without_the_tax_code()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Sender.Setup(s => s.Send(It.IsAny<GetTaxOverviewQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(Overview(1_066_660_000, "G2", "OVER", 1.0667m));
        f.Sender.Setup(s => s.Send(It.IsAny<GetTaxEstimateQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(new TaxEstimateDto(
            2026, "ACTUAL", 1_066_660_000, "FOOD_SERVICE", "Ăn uống (quán, xe đẩy, bán rong)", "G2", "", true, 0.03m, 0.015m, 31_999_800, 66_660_000, 999_900,
            32_999_700, 0.0309m, null, null, null, null, null, null, true, 1_000_000_000, "NĐ 141/2026", TaxMessages.Disclaimer));
        var result = await Tools(f).ExecuteAsync(As("VENDOR"), "vendor.tax", "{}", "mức thuế của tôi như nào", default);

        Assert.DoesNotContain("048090001234", JsonSerializer.Serialize(result.Cards) + result.Json);
        Assert.Equal(1.0667m, result.Cards[0].Meter!.Ratio);
        var lead = ChatbotSummaries.Lead([result], "mức thuế của tôi như nào")!;
        Assert.Contains("**1.066.660.000 VND**, **vượt ngưỡng 1 tỷ đồng** (106,67%), nên thuộc **nhóm 2**", lead);
        Assert.Contains("thuế ước tính đến nay khoảng **32.999.700 VND** (GTGT 31.999.800 VND + TNCN 999.900 VND tính trên phần vượt ngưỡng)", lead);
        Assert.Contains("**Thông báo doanh thu 6 tháng đầu năm 2026** (hạn 31/07/2026) đang quá hạn 127 ngày", lead);
        Assert.StartsWith("**Có.**", ChatbotSummaries.Lead([result], "tôi có phải nộp thuế không"));
        Assert.StartsWith("Năm 2026", ChatbotSummaries.Lead([result], "tôi phải đóng thuế bao nhiêu"));
    }

    [Fact]
    public void Overdue_citizen_reports_are_named_not_only_counted()
    {
        ChatbotCard Report(long id, string state, string? due) => new("queue_item", $"Phản ánh #{id}",
            new ChatbotField[] { new("Quầy", "Bún chả Hải Châu"), new("Ô", "BD-08"), new("Loại", "Tính cao hơn giá niêm yết"), new("Gửi lúc", "16:07 23/11/2026"),
                new("Hạn xử lý", due ?? "Chưa ghi nhận"), new("Trạng thái", state) });
        var live = new ChatbotEvidence("ward.reports", "{}", new("live", "t", "LIVE_DATA", DateTimeOffset.UtcNow, null, null),
            [Report(1, "Quá hạn xử lý", "00:00 03/12/2026"), Report(4, "Chờ xử lý", null)], [], true);

        Assert.StartsWith("Có **2 phản ánh của người dân** đang chờ xử lý, trong đó **1 đã quá hạn**. Quá hạn: **Phản ánh #1** về Bún chả Hải Châu (ô BD-08) — tính cao hơn giá niêm yết, hạn 00:00 03/12/2026.",
            ChatbotSummaries.Lead([live], "phản ánh nào quá hạn xử lý"));
    }

    [Fact]
    public void Fines_owed_are_not_mixed_with_fines_already_paid_or_waived()
    {
        ChatbotCard Fine(string info, string status, string amount) =>
            new("queue_item", "Khoản phạt", [new("Thông tin", info), new("Trạng thái ghi nhận", status), new("Số tiền", amount)]);
        var live = new ChatbotEvidence("vendor.penalties", "{}", new("live", "t", "LIVE_DATA", DateTimeOffset.UtcNow, null, null),
            [Fine("Xả rác", "Được miễn", "750.000 VND"), Fine("Cản trở lối đi bộ", "Chưa thanh toán", "1.000.000 VND"), Fine("Lấn chiếm", "Đã thanh toán", "500.000 VND")], [], true);

        Assert.StartsWith("Bạn còn **1 khoản phạt chưa nộp**, tổng **1.000.000 VND**: Cản trở lối đi bộ (1.000.000 VND). Đã xử lý xong: 1 khoản đã nộp (500.000 VND), 1 khoản được miễn (750.000 VND).",
            ChatbotSummaries.Lead([live], "tiền phạt của tôi bao nhiêu"));
    }

    [Fact]
    public async Task Under_the_threshold_the_answer_says_no_tax_yet_and_how_far_is_left()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Sender.Setup(s => s.Send(It.IsAny<GetTaxOverviewQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(Overview(400_000_000, "G1", "SAFE", 0.4m));
        var result = await Tools(f).ExecuteAsync(As("VENDOR"), "vendor.tax", "{}", "tôi có phải nộp thuế không", default);

        var lead = ChatbotSummaries.Lead([result], "tôi có phải nộp thuế không")!;
        Assert.StartsWith("**Chưa.** Năm 2026, doanh thu của bạn đến nay là **400.000.000 VND**, **chưa vượt ngưỡng 1 tỷ đồng** (40%)", lead);
        Assert.Contains("còn 600.000.000 VND nữa mới chạm ngưỡng", lead);
    }

    [Fact]
    public async Task Ward_tax_lists_only_households_that_share_revenue_and_never_their_phone_or_owner()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Sender.Setup(s => s.Send(It.IsAny<GetWardTaxDashboardQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(new WardTaxDashboardDto(
            2026, Today, Policy(), 12, 10, 1, 1, 0, 9, 3, 5, new(8, 3, 1, 0, 0), 2, 3, 4, 8, new(2027, 1, 31), 0, 0, TaxMessages.Disclaimer));
        WardTaxHouseholdDto Household(long id, string name, bool shares, decimal? revenue) => new(id, name, "Chủ hộ " + id, "0905" + id, "Địa chỉ", null, "FIXED",
            "ACTIVE", ["BD-0" + id], "VALID", DateTime.UtcNow, null, null, true, "04****34", false, false, shares, shares ? revenue : null, shares ? "G2" : null);
        f.Sender.Setup(s => s.Send(It.IsAny<ListWardTaxHouseholdsQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(new WardTaxHouseholdsDto(2026,
            [Household(1, "Bánh mì Cô Lan", true, 1_066_660_000), Household(2, "Quán kín đáo", false, 2_000_000_000), Household(3, "Chè Cô Ba", true, 300_000_000)]));
        var result = await Tools(f).ExecuteAsync(As("WARD_AUTHORITY"), "ward.tax", "{}", "hộ nào vượt ngưỡng thuế", default);

        var all = JsonSerializer.Serialize(result.Cards) + result.Json;
        Assert.DoesNotContain("0905", all);
        Assert.DoesNotContain("Chủ hộ", all);
        Assert.Equal(["Bánh mì Cô Lan"], result.Cards.Where(c => c.Kind == "queue_item").Select(c => c.Title));
        var lead = ChatbotSummaries.Lead([result], "hộ nào vượt ngưỡng thuế")!;
        Assert.StartsWith("Năm 2026, phường có **12 hộ kinh doanh**; **3 hộ vượt ngưỡng 1 tỷ đồng** và 2 hộ gần ngưỡng.", lead);
    }

    [Fact]
    public async Task The_administrator_gets_the_policy_in_force_with_its_rates()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Sender.Setup(s => s.Send(It.IsAny<ListTaxPoliciesQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(
            [new TaxPolicyVersionDto(Policy() with { VersionNo = 1 }, false), new TaxPolicyVersionDto(Policy(), true)]);
        var result = await Tools(f).ExecuteAsync(As("PLATFORM_ADMIN"), "admin.tax_policy", "{}", "mức thuế cấu hình thế nào", default);

        var lead = ChatbotSummaries.Lead([result], "mức thuế cấu hình thế nào")!;
        Assert.StartsWith("Năm 2026 đang áp dụng **chính sách thuế phiên bản 2**: ngưỡng không chịu thuế **1 tỷ đồng/năm**", lead);
        Assert.Contains("Ăn uống 3% + 1,5%", lead);
    }

    // ------------------------------------------------------------------ buyers

    [Fact]
    public async Task A_stalls_permit_is_read_live_and_a_missing_one_is_said_plainly()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Sender.Setup(s => s.Send(It.IsAny<ListStorefrontsQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync([Shop(1, "Bánh mì & Xôi Cô Lan", 50)]);
        f.Sender.Setup(s => s.Send(It.IsAny<GetStorefrontQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(new StorefrontDetailDto(Shop(1, "Bánh mì & Xôi Cô Lan", 50), [], []));
        f.Sender.Setup(s => s.Send(It.IsAny<GetPublicVendorProfileQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(new PublicVendorProfileDto(
            50, "Bánh mì Cô Lan", "FIXED", null, 10, "Phường Hải Châu", 9, "VALID", new(2027, 1, 31), 1, "BD-01", "Bạch Đằng", 16, 108, null, 0, null, 0, []));
        var args = JsonSerializer.Serialize(new { name = "quầy Bánh mì Cô Lan có giấy phép không", focus = "permit" });
        var result = await Tools(f).ExecuteAsync(As("CUSTOMER"), "public.store", args, "x", default);

        Assert.Contains("có giấy phép **hợp lệ đến 31/01/2027** theo tra cứu trực tiếp", ChatbotSummaries.Lead([result], "x"));

        f.Sender.Setup(s => s.Send(It.IsAny<GetPublicVendorProfileQuery>(), It.IsAny<CancellationToken>())).ThrowsAsync(new NotFoundException("none"));
        var missing = await Tools(f).ExecuteAsync(As("CUSTOMER"), "public.store", args, "x", default);
        Assert.StartsWith("Hệ thống **không thấy giấy phép đang hiệu lực được công khai**", ChatbotSummaries.Lead([missing], "x"));
    }

    [Fact]
    public async Task A_named_stalls_menu_shows_that_stalls_dishes_not_the_same_dish_elsewhere()
    {
        using var f = new ChatbotServiceTests.Fixture();
        var shop = Shop(3, "Bún chả Hải Châu", 60);
        f.Sender.Setup(s => s.Send(It.IsAny<ListStorefrontsQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync([shop, Shop(4, "Mì Quảng Hải Châu", 61)]);
        f.Sender.Setup(s => s.Send(It.IsAny<GetStorefrontQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(new StorefrontDetailDto(shop, [],
            [new(1, "Món chính", [new(31, 3, shop.StorefrontName, "Bún chả", null, null, 35_000, "AVAILABLE", 1, "Món chính", PriceUnit: "tô"),
                                  new(32, 3, shop.StorefrontName, "Nem rán", null, null, 10_000, "AVAILABLE", 1, "Món chính", PriceUnit: "cái"),
                                  new(33, 3, shop.StorefrontName, "Chả lá lốt", null, null, 20_000, "SOLD_OUT", 1, "Món chính")])]));
        f.Actors.Setup(a => a.RequireAsync(It.IsAny<CancellationToken>())).ReturnsAsync(As("CUSTOMER"));
        var model = new ChatbotServiceTests.Model("GROQ");
        var answer = (await f.Service(model).SendAsync("conversation", f.Request with { Content = "quán bún chả Hải Châu bán những món gì" }, default)).AssistantMessage;

        Assert.Equal(0, model.Calls);
        Assert.Equal(["Bún chả", "Nem rán"], answer.Cards.Where(c => c.Kind == "dish").Select(c => c.Title).Order());
        Assert.StartsWith("Quầy **Bún chả Hải Châu** đang niêm yết **2 món**", answer.Content);
        f.Sender.Verify(s => s.Send(It.IsAny<SearchMarketplaceMenuQuery>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Spending_counts_paid_orders_in_the_period_less_refunds()
    {
        using var f = new ChatbotServiceTests.Fixture();
        OrderDto Order(long id, decimal total, string? pay, DateTime placed, decimal? refund = null) => new(id, "SB" + id, 1, "Khách", 3, "Bún chả Hải Châu",
            OrderStatuses.Completed, total, total, null, "PAYOS", pay, refund, null, refund is null ? null : "SUCCESS", null, null, placed, null, placed, [], []);
        f.Sender.Setup(s => s.Send(It.IsAny<ListCustomerOrdersQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            Order(1, 70_000, PaymentStatuses.Success, new(2026, 12, 2, 3, 0, 0, DateTimeKind.Utc)),
            Order(2, 45_000, PaymentStatuses.Success, new(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc), refund: 45_000),
            Order(3, 30_000, PaymentStatuses.Failed, new(2026, 12, 4, 4, 0, 0, DateTimeKind.Utc)),
            Order(4, 99_000, PaymentStatuses.Success, new(2026, 11, 28, 3, 0, 0, DateTimeKind.Utc)),
        ]);
        var result = await Tools(f).ExecuteAsync(As("CUSTOMER"), "customer.spending", "{\"period\":\"month\"}", "tôi đã chi bao nhiêu tháng này", default);

        Assert.StartsWith("Tháng 12/2026 (01/12 – 05/12/2026): bạn đã chi **70.000 VND** cho **2 đơn** đã thanh toán (đã trừ 45.000 VND được hoàn).",
            ChatbotSummaries.Lead([result], "tôi đã chi bao nhiêu tháng này"));
    }

    [Fact]
    public void Cheapest_lists_dishes_by_price_and_names_the_cheapest_with_its_price()
    {
        var need = ChatbotNeeds.Parse("món nào rẻ nhất dưới 20 nghìn", new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.FromHours(7)));
        Assert.True(need.Cheapest);
        Assert.Equal(20_000, need.BudgetMax);
        Assert.Equal("price_asc", JsonSerializer.Deserialize<JsonElement>(ChatbotNeeds.Arguments(need)).GetProperty("sort").GetString());

        MarketplaceMenuItemDto Dish(long id, long store, string name, decimal price, string unit) =>
            new(id, store, "Quầy " + store, name, null, null, price, "AVAILABLE", 1, "Ăn vặt", PriceUnit: unit);
        var candidates = new[]
        {
            new ChatbotFoodCandidate(Dish(1, 1, "Bánh tráng nướng", 15_000, "cái"), Shop(1, "Ăn vặt FPT")),
            new ChatbotFoodCandidate(Dish(2, 2, "Thịt xiên nướng", 10_000, "xiên"), Shop(2, "Đồ nướng Thanh Khê")),
            new ChatbotFoodCandidate(Dish(3, 3, "Bánh flan", 10_000, "cái"), Shop(3, "Mệ Tư")),
            new ChatbotFoodCandidate(Dish(4, 1, "Khoai tây chiên", 20_000, "phần"), Shop(1, "Ăn vặt FPT")),
            new ChatbotFoodCandidate(Dish(5, 4, "Bún chả", 45_000, "suất"), Shop(4, "Bún chả")),
        };
        var request = new ChatbotFoodRequest([], [], "lunch", 20_000, false, true, null, [], Cheapest: true);
        var (picks, _) = ChatbotFoodSuggest.Pick(candidates, request, located: false);
        Assert.Equal([10_000m, 10_000m, 15_000m, 20_000m], picks.Select(p => p.Candidate.Dish.UnitPrice));

        ChatbotCard Card(string title, string price, string stall) => new("dish", title, [new("Giá niêm yết", price), new("Quầy", stall)]);
        var lead = ChatbotService.CheapestLead(
            [Card("Thịt xiên nướng", "10.000đ / xiên", "Đồ nướng Thanh Khê"), Card("Bánh flan", "10.000đ / cái", "Mệ Tư"), Card("Bánh tráng nướng", "15.000đ / cái", "Ăn vặt FPT")],
            new(Array.Empty<string>(), 3, 3, false, request), "vi");
        Assert.Equal("Món rẻ nhất đang niêm yết (không quá 20.000đ) là **Thịt xiên nướng** (10.000đ/xiên ở Đồ nướng Thanh Khê) và **Bánh flan** (10.000đ/cái ở Mệ Tư). Tiếp theo: Bánh tráng nướng (15.000đ/cái, Ăn vặt FPT).", lead);
        Assert.Null(ChatbotNeeds.Parse("món nào rẻ nhất", new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.FromHours(7))).BudgetMax);
    }

    [Fact]
    public void The_complaint_to_open_first_is_named()
    {
        ChatbotCard Complaint(long id, string state, string kind, string? refund) => new("queue_item", $"Khiếu nại #{id}",
            new ChatbotField[] { new("Đơn", "DH-2026-000" + id), new("Quầy", "Bún chả Hải Châu"), new("Loại", kind), new("Trạng thái", state),
                new("Đề nghị hoàn", refund ?? "Chưa ghi nhận"), new("Gửi lúc", "16:07 04/12/2026") });
        var live = new ChatbotEvidence("admin.complaints", "{}", new("live", "t", "LIVE_DATA", DateTimeOffset.UtcNow, null, null),
            [Complaint(7, "Mới, chưa xem", "Yêu cầu hoàn tiền", "45.000 VND"), Complaint(3, "Đang xem xét", "Khiếu nại", null)], [], true);

        Assert.Equal("Có **2 khiếu nại đơn hàng** đang chờ quản trị nền tảng: 1 mới, 1 đang xem xét. 1 yêu cầu hoàn tiền. Nên xem trước: **Khiếu nại #7** — yêu cầu hoàn tiền đơn DH-2026-0007 tại Bún chả Hải Châu, đề nghị hoàn 45.000 VND, gửi 16:07 04/12/2026.",
            ChatbotSummaries.Lead([live], "khiếu nại nào cần xử lý trước"));
    }

    // ------------------------------------------------------------------ ward queues

    [Fact]
    public async Task The_longest_waiting_rental_application_is_named_with_its_wait()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Sender.Setup(s => s.Send(It.IsAny<ListWardRentalApplicationsQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new WardRentalApplicationListItemDto("12", "ONLINE", 90, "SUBMITTED", "Lê Văn C", "BD-03", "Bạch Đằng", 30_000, new(2026, 12, 3, 2, 0, 0, DateTimeKind.Utc)),
            new WardRentalApplicationListItemDto("9", "ONLINE", 60, "UNDER_REVIEW", "Trần Thị B", "BD-04", "Bạch Đằng", 30_000, new(2026, 11, 20, 2, 0, 0, DateTimeKind.Utc)),
            new WardRentalApplicationListItemDto("5", "ONLINE", 60, "APPROVED", "Ngô D", "BD-06", "Bạch Đằng", 30_000, new(2026, 11, 1, 2, 0, 0, DateTimeKind.Utc)),
        ]);
        var result = await Tools(f).ExecuteAsync(As("WARD_AUTHORITY"), "ward.rentals", "{}", "đơn thuê nào đang chờ lâu nhất", default);

        Assert.Equal("Đơn thuê #9 · ô BD-04", result.Cards[0].Title);
        Assert.StartsWith("Có **2 đơn thuê đang chờ xử lý** trong phường. Chờ lâu nhất: **Đơn thuê #9 · ô BD-04** của Trần Thị B, gửi 20/11/2026, đã chờ **15 ngày**.",
            ChatbotSummaries.Lead([result], "đơn thuê nào đang chờ lâu nhất"));
    }

    [Fact]
    public async Task Unpaid_violations_name_the_vendor_slot_and_amount()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Sender.Setup(s => s.Send(It.Is<ListWardViolationsQuery>(q => q.Status == "UNPAID"), It.IsAny<CancellationToken>())).ReturnsAsync(
            [new WardViolationListItemDto(2, 2, "BD-08", "Phạm Thị Lan", "BLOCK_PEDESTRIAN", "Cản trở lối đi bộ", "UNPAID", 1_000_000, new(2026, 11, 30, 2, 0, 0, DateTimeKind.Utc), "Cán bộ A")]);
        var result = await Tools(f).ExecuteAsync(As("WARD_AUTHORITY"), "ward.violations", "{\"status\":\"UNPAID\"}", "vi phạm nào chưa nộp phạt", default);

        Assert.StartsWith("Có **1 vi phạm chưa nộp phạt**, tổng tiền phạt **1.000.000 VND**. Ghi nhận lâu nhất: **Phạm Thị Lan · ô BD-08** — cản trở lối đi bộ, ngày 30/11/2026",
            ChatbotSummaries.Lead([result], "vi phạm nào chưa nộp phạt"));
        Assert.Equal("/ward/patrol/violations/2", result.Actions[0].Route);
    }
}
