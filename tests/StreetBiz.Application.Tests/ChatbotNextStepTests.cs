using StreetBiz.Application.Features.Chatbot;

namespace StreetBiz.Application.Tests;

/// <summary>
/// An answer leads somewhere: the chips offer the natural next question about this very answer, and the
/// "Gợi ý" line names the record to act on first, copied from the cards.
/// </summary>
public sealed class ChatbotNextStepTests
{
    private static readonly DateOnly Today = new(2026, 12, 6);

    private static ChatbotEvidence Live(string tool, string title, params ChatbotCard[] cards) =>
        new(tool, "{}", new($"live:{tool}:1", title, "LIVE_DATA", null, null, null), cards, [], true);

    private static ChatbotCard Card(string title, params (string Label, string Value)[] fields) =>
        new("status", title, fields.Select(f => new ChatbotField(f.Label, f.Value)).ToArray());

    [Fact]
    public void After_a_period_figure_the_first_chip_asks_for_the_other_period()
    {
        var next = ChatbotSuggestions.For("WARD_AUTHORITY", "Phường thu được bao nhiêu phí tháng này?",
            [Live("ward.collection", "Báo cáo thu", Card("Báo cáo thu", ("Phí quá hạn", "900.000 VND")))]);
        Assert.Equal("Còn tháng trước thì sao?", next[0]);
        Assert.Contains("Ai đang nợ phí quá hạn?", next);
    }

    [Fact]
    public void After_slot_suggestions_the_chips_narrow_them_and_skip_what_they_already_have()
    {
        var both = Card("Ô HD-06 · Còn trống", ("Phường", "Phường Hải Châu"), ("Giá/tháng", "750.000 VND"), ("Có điện", "Có"), ("Có nước", "Có"));
        var next = ChatbotSuggestions.For("VENDOR", "1 ô rẻ có điện nước ở hải châu", [Live("vendor.available_slots", "Gợi ý 1 ô", both)]);
        Assert.Equal(["Còn ô nào rẻ hơn không?", "Có ô nào khác nữa không?"], next.Take(2));
        Assert.DoesNotContain(next, s => s.StartsWith("Tìm ô có điện và nước", StringComparison.Ordinal));
    }

    [Fact]
    public void A_pending_queue_offers_the_other_queue()
    {
        var next = ChatbotSuggestions.For("WARD_AUTHORITY", "Đơn thuê nào đang chờ xử lý?", [Live("ward.rentals", "Đơn thuê", Card("Đơn thuê #3"))]);
        Assert.Equal("Còn hồ sơ kinh doanh thì sao?", next[0]);
    }

    [Fact]
    public void A_queue_is_worked_longest_waiting_first()
    {
        var a = Card("Hồ sơ #4 · Gánh bún", ("Đã chờ", "5 ngày")) with { Metric = new("5", "ngày") };
        var b = Card("Hồ sơ #2 · Nước mía", ("Đã chờ", "2 ngày")) with { Metric = new("2", "ngày") };
        var tip = ChatbotSummaries.NextStep([Live("ward.registrations", "Hồ sơ", a, b)], Today);
        Assert.Contains("**Hồ sơ #4 · Gánh bún** (5 ngày) → **Hồ sơ #2 · Nước mía** (2 ngày)", tip);
    }

    [Fact]
    public void The_cheapest_slot_with_power_and_water_is_the_one_to_look_at_first()
    {
        var dry = Card("Ô HD-02 · Còn trống", ("Giá/tháng", "500.000 VND"), ("Có điện", "Có"), ("Có nước", "Không"));
        var full = Card("Ô HD-06 · Còn trống", ("Giá/tháng", "750.000 VND"), ("Có điện", "Có"), ("Có nước", "Có"));
        var tip = ChatbotSummaries.NextStep([Live("vendor.available_slots", "Gợi ý", dry, full)], Today);
        Assert.StartsWith("Đáng xem trước là **Ô HD-06** (750.000 VND/tháng, có đủ điện và nước)", tip);
    }

    [Fact]
    public void A_contract_ending_soon_is_flagged_with_the_days_left()
    {
        var contract = Card("Hợp đồng 1", ("Trạng thái ghi nhận", "Đang hiệu lực"), ("Thông tin", "BD-01"), ("Ngày kết thúc", "31/12/2026"));
        var tip = ChatbotSummaries.NextStep([Live("vendor.contracts", "Hợp đồng", contract)], Today);
        Assert.Contains("**BD-01** còn **25 ngày**", tip);
    }

    [Fact]
    public void Nothing_overdue_means_no_tip() =>
        Assert.Null(ChatbotSummaries.NextStep([Live("ward.collection", "Báo cáo thu", Card("Báo cáo thu", ("Phí quá hạn", "0 VND")))], Today));
}
