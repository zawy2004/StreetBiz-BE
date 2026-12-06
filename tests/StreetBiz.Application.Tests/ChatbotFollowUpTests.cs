using Moq;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.DTOs.AdministrativeUnits;
using StreetBiz.Application.Features.Chatbot;

namespace StreetBiz.Application.Tests;

/// <summary>
/// A conversation goes on from one turn to the next: a follow-up keeps what was already said (the ward,
/// the conditions, the kind of lookup) and only this turn's new detail changes, so nothing is asked twice.
/// </summary>
public sealed class ChatbotFollowUpTests
{
    private const string FirstAsk = "tôi muốn thuê ô cho tôi 1 ô rẻ có điện nước ở hải châu";

    private static ChatbotMessage User(int n, string text) =>
        new($"u{n}", "c", $"r{n}", "USER", "COMPLETED", text, false, [], [], [], DateTimeOffset.UnixEpoch, null, n, 1);

    private static ChatbotMessage Answer(int n, string tool, string text = "Kết quả tra cứu.") =>
        new($"a{n}", "c", $"r{n}", "ASSISTANT", "COMPLETED", text, true,
            [new ChatbotSource($"live:{tool}:1", "Tra cứu", "LIVE_DATA", DateTimeOffset.UnixEpoch, null, null)],
            [], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, n, 1);

    private static ChatbotMessage Guide(int n) =>
        new($"g{n}", "c", $"r{n}", "ASSISTANT", "COMPLETED", "Hướng dẫn.", true,
            [new ChatbotSource("guide:rental", "Hướng dẫn", "PRODUCT_GUIDE", null, "v1", null)], [], [], DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, n, 1);

    // ---- recognising a follow-up -----------------------------------------------------------------

    [Theory]
    [InlineData("còn ô nào rẻ hơn không")]
    [InlineData("còn tháng trước thì sao")]
    [InlineData("có ô nào khác nữa không")]
    [InlineData("thế còn năm nay?")]
    public void A_short_turn_that_leans_on_the_last_one_is_a_follow_up(string question) =>
        Assert.True(ChatbotFollowUp.Leans(question));

    [Theory]
    [InlineData("Hồ sơ đăng ký kinh doanh của tôi đang ở bước nào?")]
    [InlineData("Tôi cần đóng khoản phí nào?")]
    public void A_question_that_stands_on_its_own_is_not(string question) =>
        Assert.False(ChatbotFollowUp.Leans(question));

    [Fact]
    public void The_thread_is_the_last_lookup_with_the_question_that_led_to_it()
    {
        var thread = ChatbotFollowUp.Last("VENDOR", [User(1, FirstAsk), Answer(2, "vendor.available_slots")]);
        Assert.Equal(new ChatbotFollowUp.Thread("vendor.available_slots", FirstAsk), thread);
    }

    [Fact]
    public void A_chain_of_follow_ups_keeps_the_words_from_the_start()
    {
        var thread = ChatbotFollowUp.Last("VENDOR",
            [User(1, FirstAsk), Answer(2, "vendor.available_slots"), User(3, "còn ô nào rẻ hơn không"), Answer(4, "vendor.available_slots")]);
        Assert.Contains("hải châu", thread!.Question);
        Assert.Contains("rẻ hơn", thread.Question);
    }

    [Fact]
    public void A_guide_answer_in_between_does_not_end_the_thread()
    {
        var thread = ChatbotFollowUp.Last("VENDOR", [User(1, FirstAsk), Answer(2, "vendor.available_slots"), User(3, "thuê ô cần giấy tờ gì"), Guide(4)]);
        Assert.Equal("vendor.available_slots", thread!.Tool);
    }

    [Fact]
    public void A_new_question_about_something_else_starts_a_new_thread()
    {
        var last = new ChatbotFollowUp.Thread("vendor.available_slots", FirstAsk);
        Assert.Null(ChatbotFollowUp.For("VENDOR", "Hợp đồng của tôi khi nào hết hạn?", last));
        Assert.Same(last, ChatbotFollowUp.For("VENDOR", "còn ô nào rẻ hơn không", last));
    }

    [Fact]
    public void A_question_about_one_item_of_the_list_just_shown_follows_it()
    {
        var last = new ChatbotFollowUp.Thread("ward.rentals", "Đơn thuê nào đang chờ xử lý?");
        Assert.Same(last, ChatbotFollowUp.For("WARD_AUTHORITY", "đơn nào gửi sớm nhất", last));
    }

    [Fact]
    public void A_short_answer_to_the_assistants_own_question_completes_it()
    {
        var thread = ChatbotFollowUp.Last("VENDOR",
            [User(1, "tìm ô trống cho tôi"), Answer(2, "vendor.available_slots", "Bạn muốn tìm ô ở phường nào?")]);
        Assert.True(thread!.Asked);
        Assert.Same(thread, ChatbotFollowUp.For("VENDOR", "Hải Châu", thread));
    }

    [Fact]
    public void Lookups_that_need_a_name_or_a_code_from_the_question_are_not_followed() =>
        Assert.Null(ChatbotFollowUp.Last("CUSTOMER", [User(1, "phở bò ở đâu"), Answer(2, "public.food")]));

    [Fact]
    public void Same_question_about_something_else_is_not_a_what_if()
    {
        var last = new ChatbotFollowUp.Thread("ward.rentals", "Đơn thuê nào đang chờ xử lý?");
        Assert.Null(ChatbotFollowUp.Kind("hypothetical", "còn hồ sơ kinh doanh thì sao", last));
        Assert.Equal("hypothetical", ChatbotFollowUp.Kind("hypothetical", "còn nếu tôi trả trễ thì sao", last));
        Assert.Equal("hypothetical", ChatbotFollowUp.Kind("hypothetical", "còn hồ sơ kinh doanh thì sao", null));
    }

    [Fact]
    public void A_question_about_one_detail_of_the_result_is_pointed()
    {
        Assert.True(ChatbotFollowUp.Pointed("cái nào quá hạn lâu nhất"));
        Assert.False(ChatbotFollowUp.Pointed("còn tháng trước thì sao"));
    }

    // ---- slots: the ward and the conditions carry over ------------------------------------------

    private static readonly SlotRow Free = new(1, "HD-01", 5, "Hoàng Diệu", 10, 16, 108, 2, 3, "AVAILABLE",
        "WARD_DEFINED", 25000, null, null, null, [], false, false, false, null, null, null, PricePerMonth: 750000);

    private static RecommendSlotsHandler Handler(params SlotRow[] rows)
    {
        var units = new Mock<IAdministrativeUnitRepository>();
        units.Setup(x => x.ListWardsAsync(default)).ReturnsAsync([new WardDto(10, "Phường Hải Châu", null), new WardDto(11, "Phường Thanh Khê", null)]);
        var slots = new Mock<ISidewalkSlotRepository>();
        slots.Setup(x => x.SearchAsync(It.IsAny<SlotSearchArea>(), default)).ReturnsAsync(rows);
        var clock = new Mock<IDateTimeProvider>();
        clock.SetupGet(x => x.UtcNow).Returns(DateTime.UtcNow);
        return new RecommendSlotsHandler(units.Object, slots.Object, clock.Object);
    }

    [Fact]
    public async Task Power_and_water_named_together_are_both_required()
    {
        var onlyPower = Free with { SlotId = 1, SlotCode = "HD-02", HasPower = true };
        var both = Free with { SlotId = 2, SlotCode = "HD-06", HasPower = true, HasWater = true };
        var found = await Handler(onlyPower, both).Handle(new RecommendSlotsQuery(FirstAsk), default);
        Assert.Equal("HD-06", Assert.Single(found.Slots).SlotCode);
    }

    [Fact]
    public async Task A_follow_up_keeps_the_ward_and_conditions_and_does_not_repeat_what_was_shown()
    {
        var shown = Free with { SlotId = 1, SlotCode = "HD-06", HasPower = true, HasWater = true };
        var next = Free with { SlotId = 2, SlotCode = "HD-10", HasPower = true, HasWater = true, PricePerMonth = 900000 };
        var dry = Free with { SlotId = 3, SlotCode = "HD-02", HasPower = true };

        var found = await Handler(shown, next, dry).Handle(new RecommendSlotsQuery("có ô nào khác nữa không", FirstAsk), default);

        Assert.Equal("Phường Hải Châu", found.Ward);
        Assert.Equal("HD-10", Assert.Single(found.Slots).SlotCode);
        Assert.Equal(["có điện", "có nước"], found.Kept);
        Assert.True(found.FollowUp);
    }

    [Fact]
    public async Task Cheaper_means_cheaper_than_what_was_shown_and_says_so_when_there_is_none()
    {
        var shown = Free with { SlotId = 1, SlotCode = "HD-06", HasPower = true, HasWater = true };
        var dearer = Free with { SlotId = 2, SlotCode = "BD-04", HasPower = true, HasWater = true, PricePerMonth = 900000 };

        var found = await Handler(shown, dearer).Handle(new RecommendSlotsQuery("còn ô nào rẻ hơn không", FirstAsk), default);

        Assert.Empty(found.Slots);
        Assert.True(found.NoneCheaper);
    }

    [Fact]
    public async Task Naming_another_ward_starts_afresh_there()
    {
        var found = await Handler(Free).Handle(new RecommendSlotsQuery("còn ở Thanh Khê thì sao", FirstAsk), default);
        Assert.Equal("Phường Thanh Khê", found.Ward);
        Assert.Empty(found.Kept!);
        Assert.False(found.FollowUp);
    }
}
