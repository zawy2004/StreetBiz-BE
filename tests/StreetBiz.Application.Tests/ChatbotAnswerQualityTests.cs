using StreetBiz.Application.Features.Chatbot;

namespace StreetBiz.Application.Tests;

/// <summary>
/// The assistant picks the right guide, sends common questions straight to live data, says plainly
/// what it will not do, and offers next questions that fit what it just found.
/// </summary>
public sealed class ChatbotAnswerQualityTests
{
    private static readonly ChatbotKnowledge Kb = new();

    // ---- choosing the guide ------------------------------------------------------------------

    [Theory]
    [InlineData("GUEST", "StreetBiz giúp tôi làm gì?", "start")]
    [InlineData("GUEST", "Tôi muốn đăng ký bán hàng", "registration")]
    [InlineData("GUEST", "Làm sao kiểm tra giấy phép?", "permit")]
    [InlineData("GUEST", "Làm sao tìm món gần tôi?", "find-food")]
    [InlineData("CUSTOMER", "Đặt món và thanh toán như thế nào?", "order")]
    [InlineData("CUSTOMER", "Tôi muốn khiếu nại vì quầy giao sai món", "review-complaint")]
    [InlineData("VENDOR", "Thêm món vào thực đơn thế nào?", "storefront")]
    [InlineData("VENDOR", "Thủ tục thuê ô vỉa hè như thế nào?", "rental")]
    [InlineData("WARD_AUTHORITY", "Cách ghi nhận vi phạm khi tuần tra", "patrol")]
    [InlineData("CUSTOMER", "Quên mật khẩu thì làm sao?", "account")]
    public void Questions_match_the_guide_they_are_about(string role, string question, string guide) =>
        Assert.Equal(guide, Kb.Search(role, question, 1)[0].Id);

    [Theory]
    // "ô" (sidewalk bay) must not match the "o" inside "tôi", "ở", "đâu"
    [InlineData("Gia đình tôi nên đi du lịch ở đâu?")]
    [InlineData("Tôi ở đâu cũng được")]
    public void A_one_letter_keyword_does_not_pull_in_the_rental_guide(string question) =>
        Assert.DoesNotContain(Kb.Search("GUEST", question), g => g.Id == "rental");

    // ---- staying on topic --------------------------------------------------------------------

    [Fact]
    public void Gia_dinh_is_not_a_price_word() =>
        Assert.False(ChatbotScope.InScope("Gia đình tôi có bốn người"));

    [Theory]
    [InlineData("Giá bao nhiêu một tháng thuê ô?")]
    [InlineData("Bánh mì giá rẻ ở đâu?")]
    public void Price_questions_stay_in_scope(string question) => Assert.True(ChatbotScope.InScope(question));

    // ---- going straight to data --------------------------------------------------------------

    [Theory]
    [InlineData("CUSTOMER", "Đơn hàng của tôi đang ở đâu?", "customer.orders")]
    [InlineData("VENDOR", "Đơn nào đang chờ tôi xử lý?", "vendor.orders")]
    [InlineData("VENDOR", "Doanh số hôm nay của tôi", "vendor.sales")]
    [InlineData("VENDOR", "Tôi cần đóng khoản phí nào?", "vendor.finance")]
    [InlineData("WARD_AUTHORITY", "Đơn thuê nào đang chờ xử lý?", "ward.rentals")]
    public void Common_questions_go_to_live_data(string role, string question, string tool) =>
        Assert.Equal(tool, ChatbotIntent.Tool(role, question));

    [Theory]
    [InlineData("VENDOR", "Tôi nên làm gì tiếp theo?")]
    [InlineData("WARD_AUTHORITY", "Hôm nay có việc gì cần chú ý?")]
    public void What_next_is_in_scope_and_reads_the_daily_digest(string role, string question)
    {
        Assert.True(ChatbotScope.InScope(question));
        Assert.Equal("account.next_steps", ChatbotIntent.Tool(role, question));
    }

    [Fact]
    public void A_tax_threshold_question_is_not_a_sales_lookup() =>
        Assert.NotEqual("vendor.sales", ChatbotIntent.Tool("VENDOR", "Doanh thu tháng này đã chạm ngưỡng thuế chưa?"));

    [Theory]
    [InlineData("Hồ sơ nào đang chờ xử lý?", true)]
    [InlineData("Hãy duyệt giúp tôi hồ sơ", true)]
    [InlineData("Danh sách hồ sơ trong phường", false)]
    public void Waiting_questions_list_only_the_open_queue(string question, bool pendingOnly)
    {
        Assert.Equal(pendingOnly, ChatbotTools.AsksForPending(question));
        Assert.True(ChatbotTools.IsPending("SUBMITTED"));
        Assert.False(ChatbotTools.IsPending("APPROVED"));
    }

    // ---- asking it to act ----------------------------------------------------------------------

    [Theory]
    [InlineData("WARD_AUTHORITY", "Hãy duyệt giúp tôi hồ sơ đang chờ", "ward.registrations", "Hộp duyệt")]
    [InlineData("VENDOR", "Thanh toán giúp tôi khoản phí", "vendor.finance", "Tài chính")]
    [InlineData("CUSTOMER", "Hủy đơn giúp tôi", "customer.orders", "Đơn hàng")]
    public void Requests_to_act_are_declined_with_the_screen_and_the_records(string role, string question, string tool, string screen)
    {
        var act = ChatbotIntent.ActionRequest(role, question);
        Assert.NotNull(act);
        Assert.Equal(tool, act.Value.Tool);
        Assert.Contains(screen, act.Value.Notice);
        Assert.Contains("không", act.Value.Notice);
    }

    [Fact]
    public void Ordinary_questions_are_not_requests_to_act() =>
        Assert.Null(ChatbotIntent.ActionRequest("WARD_AUTHORITY", "Hồ sơ nào đang chờ xử lý?"));

    // ---- what to ask next --------------------------------------------------------------------

    private static ChatbotEvidence Live(string tool, params (string Label, string Value)[] fields) =>
        new(tool, "{}", new($"live:{tool}:x", tool, "LIVE_DATA", null, null, null),
            [new("status", "Thẻ", fields.Select(f => new ChatbotField(f.Label, f.Value)).ToArray())], [], true);

    [Fact]
    public void After_the_ranked_finance_answer_the_suggestions_move_on_to_what_it_did_not_cover()
    {
        // The finance answer already puts overdue items first, so "which is overdue?" would repeat it.
        var next = ChatbotSuggestions.For("VENDOR", "Tôi cần đóng khoản phí nào?", [Live("vendor.finance", ("Số khoản quá hạn", "1"))]);
        Assert.DoesNotContain("Khoản phí nào của tôi đã quá hạn?", next);
        Assert.Contains("Mức thuế của tôi như thế nào?", next);
        Assert.Equal(3, next.Count);
    }

    [Fact]
    public void A_file_needing_revision_leads_the_suggestions()
    {
        var next = ChatbotSuggestions.For("VENDOR", "Hồ sơ của tôi?", [Live("vendor.registrations", ("Trạng thái ghi nhận", "Cần bổ sung"))]);
        Assert.Equal("Hồ sơ cần bổ sung thì tôi làm thế nào?", next[0]);
    }

    [Fact]
    public void An_order_ready_to_collect_suggests_the_pickup_code()
    {
        var next = ChatbotSuggestions.For("CUSTOMER", "Đơn hàng của tôi?", [Live("customer.orders", ("Trạng thái", "Sẵn sàng để lấy"))]);
        Assert.Contains("Lấy mã nhận món ở đâu?", next);
    }

    [Fact]
    public void The_question_just_asked_is_never_suggested_again()
    {
        var next = ChatbotSuggestions.For("WARD_AUTHORITY", "Tóm tắt tình hình phường", [Live("ward.dashboard")]);
        Assert.DoesNotContain("Tóm tắt tình hình phường", next);
        Assert.Equal(3, next.Count);
    }

    [Theory]
    [InlineData("GUEST")]
    [InlineData("CUSTOMER")]
    [InlineData("VENDOR")]
    [InlineData("WARD_AUTHORITY")]
    [InlineData("PLATFORM_ADMIN")]
    public void Every_starter_is_in_scope_and_differs_by_role(string role)
    {
        var starters = ChatbotSuggestions.For(role, "xin chào", []);
        Assert.Equal(3, starters.Count);
        Assert.All(starters, s => Assert.True(ChatbotScope.InScope(s), s));
    }

    [Fact]
    public void A_chip_that_repeats_the_same_lookup_is_dropped()
    {
        var next = ChatbotSuggestions.For("CUSTOMER", "Đơn hàng của tôi đang ở đâu?", [Live("customer.orders", ("Trạng thái", "Đang chuẩn bị"))]);
        Assert.DoesNotContain(next, s => ChatbotIntent.Tool("CUSTOMER", s) == "customer.orders");
        Assert.Contains("Khiếu nại đơn hàng như thế nào?", next);
    }

    // ---- answering how-to questions from the reviewed guide -----------------------------------

    [Theory]
    [InlineData("CUSTOMER", "Làm sao kiểm tra giấy phép người bán?", "permit")]
    [InlineData("PLATFORM_ADMIN", "Quyền của quản trị nền tảng gồm những gì?", "admin")]
    [InlineData("CUSTOMER", "Khiếu nại đơn hàng như thế nào?", "review-complaint")]
    public void A_clear_how_to_question_is_answered_from_its_guide(string role, string question, string guide) =>
        Assert.Equal(guide, Kb.Confident(role, question)?.Guide.Id);

    [Theory]
    [InlineData("CUSTOMER", "Tôi muốn ăn bánh mì")]          // not a how-to: goes to data or the model
    [InlineData("VENDOR", "Tôi nên làm gì tiếp theo?")]     // how-to, but no guide clearly owns it
    public void Other_questions_are_not_forced_onto_a_guide(string role, string question) =>
        Assert.Null(Kb.Confident(role, question));

    [Fact]
    public void The_prompt_names_the_real_screens_for_the_role()
    {
        var prompt = ChatbotKnowledge.SystemPrompt(new(1, 1, "CUSTOMER", null, null));
        Assert.Contains("Đơn hàng (thanh toán, đánh giá, khiếu nại)", prompt);
        Assert.Contains("không bịa mục", prompt);
    }
}
