using Moq;
using StreetBiz.Application.Features.Chatbot;

namespace StreetBiz.Application.Tests;

/// <summary>
/// The assistant learns from use which permitted route answers which kind of question, per role,
/// and nothing else: memory never widens what a role may look up, never holds who asked or what
/// was answered, and never breaks an answer when it cannot be read or written.
/// </summary>
public sealed class ChatbotLearningTests
{
    private static ChatbotLearnedRoute Row(string role, string question, string route, int uses = 0, int helpful = 0, int unhelpful = 0) =>
        new(1, role, ChatbotLearning.Key(question)!, route, uses, helpful, unhelpful, DateTime.UtcNow);

    // ---- what is remembered -------------------------------------------------------------------

    [Fact]
    public void A_question_is_remembered_as_its_sorted_site_words_only()
    {
        var key = ChatbotLearning.Key("Kevin ơi, khoản phí nào của tôi quá hạn 0905000101?");
        Assert.NotNull(key);
        Assert.DoesNotContain("kevin", key);
        Assert.DoesNotContain("0905", key);
        Assert.DoesNotContain("toi", key.Split(' '));
        Assert.Contains("phi", key.Split(' '));
        Assert.Equal(key.Split(' ').Order(StringComparer.Ordinal), key.Split(' '));
    }

    [Fact]
    public void Word_order_and_filler_do_not_change_the_key() =>
        Assert.Equal(ChatbotLearning.Key("Phí quá hạn của tôi"), ChatbotLearning.Key("Mình hỏi quá hạn phí nhé"));

    [Fact]
    public void Too_little_to_learn_from_is_not_remembered() => Assert.Null(ChatbotLearning.Key("ok cảm ơn"));

    [Fact]
    public void A_turn_is_credited_to_its_live_lookup_before_its_guide()
    {
        var live = new ChatbotEvidence("vendor.fees", "{}", new("live:vendor.fees:x", "Phí", "LIVE_DATA", null, null, null), [], [], true);
        Assert.Equal("tool:vendor.fees", ChatbotLearning.RouteOf("VENDOR", [live], "payment"));
        Assert.Equal("guide:payment", ChatbotLearning.RouteOf("VENDOR", [], "payment"));
    }

    // ---- what memory may never do -------------------------------------------------------------

    [Theory]
    [InlineData("VENDOR", "tool:ward.dashboard")]        // another role's lookup
    [InlineData("VENDOR", "tool:vendor.contract")]       // needs a record id
    [InlineData("CUSTOMER", "tool:public.food")]         // needs the dish from the question
    [InlineData("WARD_AUTHORITY", "tool:ward.slot_permit")] // needs the slot code
    [InlineData("CUSTOMER", "guide:patrol")]             // a guide written for officers
    [InlineData("VENDOR", "tool:made.up")]
    public void Routes_outside_the_role_or_needing_input_are_never_replayed(string role, string route) =>
        Assert.False(ChatbotLearning.Replayable(role, route));

    [Fact]
    public void One_roles_lessons_do_not_steer_another_role()
    {
        var memory = new[] { Row("VENDOR", "Kỳ phí nào tôi còn nợ?", "tool:vendor.fees", helpful: 3) };
        Assert.Null(ChatbotLearning.Recall("CUSTOMER", "Kỳ phí nào tôi còn nợ?", memory).Tool);
    }

    // ---- what memory does ---------------------------------------------------------------------

    [Fact]
    public void A_route_rated_helpful_is_used_for_a_similar_question()
    {
        var memory = new[] { Row("VENDOR", "Kỳ phí nào tôi còn nợ?", "tool:vendor.fees", uses: 1, helpful: 1) };
        Assert.Equal("vendor.fees", ChatbotLearning.Recall("VENDOR", "Tôi còn nợ kỳ phí nào vậy?", memory).Tool);
    }

    [Fact]
    public void Repeated_use_without_complaint_is_trusted_but_once_or_twice_is_only_a_hint()
    {
        var twice = ChatbotLearning.Recall("VENDOR", "Kỳ phí nào tôi còn nợ?", [Row("VENDOR", "Kỳ phí nào tôi còn nợ?", "tool:vendor.fees", uses: 2)]);
        Assert.Null(twice.Tool);
        Assert.Contains("vendor.fees", twice.Hint);

        var often = ChatbotLearning.Recall("VENDOR", "Kỳ phí nào tôi còn nợ?", [Row("VENDOR", "Kỳ phí nào tôi còn nợ?", "tool:vendor.fees", uses: 3)]);
        Assert.Equal("vendor.fees", often.Tool);
    }

    [Fact]
    public void A_route_rated_unhelpful_is_not_trusted_and_the_model_is_told()
    {
        var memory = new[] { Row("VENDOR", "Kỳ phí nào tôi còn nợ?", "tool:vendor.fees", uses: 5, unhelpful: 1) };
        var recall = ChatbotLearning.Recall("VENDOR", "Kỳ phí nào tôi còn nợ?", memory);
        Assert.Null(recall.Tool);
        Assert.Contains("chưa hữu ích", recall.Hint);
    }

    [Fact]
    public void A_guide_people_said_did_not_help_is_no_longer_forced()
    {
        var memory = new[] { Row("CUSTOMER", "Khiếu nại đơn hàng như thế nào?", "guide:review-complaint", uses: 4, helpful: 1, unhelpful: 2) };
        Assert.Contains("review-complaint", ChatbotLearning.Recall("CUSTOMER", "Khiếu nại đơn hàng như thế nào?", memory).AvoidGuides);
    }

    [Fact]
    public void An_unrelated_question_gets_nothing_from_memory()
    {
        var memory = new[] { Row("VENDOR", "Kỳ phí nào tôi còn nợ?", "tool:vendor.fees", helpful: 5) };
        Assert.Same(ChatbotRecall.None, ChatbotLearning.Recall("VENDOR", "Thêm món vào thực đơn thế nào?", memory));
    }

    [Fact]
    public void Questions_answered_well_most_often_lead_the_general_chips()
    {
        var memory = new[] { Row("VENDOR", "Đơn nào đang chờ tôi xử lý?", "tool:vendor.orders", uses: 6, helpful: 2) };
        var plain = ChatbotSuggestions.For("VENDOR", "xin chào", []);
        var learned = ChatbotSuggestions.For("VENDOR", "xin chào", [], memory: memory);
        Assert.NotEqual("Đơn nào đang chờ tôi xử lý?", plain[0]);
        Assert.Equal("Đơn nào đang chờ tôi xử lý?", learned[0]);
        Assert.Equal(plain.Order(), learned.Order());
    }

    // ---- in the running assistant --------------------------------------------------------------

    private const string Spoiled = "Món ăn tôi nhận bị nguội, tôi muốn được hỗ trợ";

    [Fact]
    public async Task Without_memory_an_unclear_question_goes_to_the_model()
    {
        using var f = new ChatbotServiceTests.Fixture();
        var model = new PromptModel();
        await f.Service(model).SendAsync("conversation", f.Request with { Content = Spoiled }, default);
        Assert.Equal(1, model.Calls);
    }

    [Fact]
    public async Task A_guide_rated_as_the_answer_is_given_without_a_model_call()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Memory = [Row("CUSTOMER", Spoiled, "guide:review-complaint", helpful: 2)];
        var model = new PromptModel();

        await f.Service(model).SendAsync("conversation", f.Request with { Content = Spoiled }, default);

        Assert.Equal(0, model.Calls);
        Assert.Contains("Đánh giá và khiếu nại đơn hàng", f.Saved.Content);
        Assert.Equal(new ChatbotLearningTag(ChatbotLearning.Key(Spoiled)!, "guide:review-complaint", true), f.Saved.Learning);
        // A recalled route is not counted as fresh evidence for itself.
        f.Learning.Verify(l => l.RecordAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), 1, 0, 0, It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_disliked_guide_is_not_forced_and_the_assistant_asks_what_is_needed()
    {
        using var f = new ChatbotServiceTests.Fixture();
        const string question = "Khiếu nại đơn hàng như thế nào?";
        f.Memory = [Row("CUSTOMER", question, "guide:review-complaint", uses: 3, unhelpful: 2)];
        var model = new PromptModel();

        await f.Service(model).SendAsync("conversation", f.Request with { Content = question }, default);

        // Still no model: a paraphrase is where invented buttons come from.
        Assert.Equal(0, model.Calls);
        Assert.Contains("Bạn đang cần phần nào", f.Saved.Content);
        Assert.Contains("**Đánh giá và khiếu nại đơn hàng**", f.Saved.Content);
        Assert.DoesNotContain("Sau khi đơn hoàn tất, mở đơn trong mục Đơn hàng để đánh giá quầy hoặc gửi khiếu nại kèm mô tả. Khiếu nại", f.Saved.Content);
    }

    [Fact]
    public async Task A_disliked_lookup_is_left_to_the_model_with_the_reason()
    {
        using var f = new ChatbotServiceTests.Fixture();
        var question = f.Request.Content; // "Giải thích cách sử dụng StreetBiz": no rule and no guide claims it
        f.Memory = [Row("CUSTOMER", question, "tool:customer.orders", uses: 3, unhelpful: 2)];
        var model = new PromptModel();

        await f.Service(model).SendAsync("conversation", f.Request with { Content = question }, default);

        Assert.Equal(1, model.Calls);
        Assert.Contains("chưa hữu ích", model.Prompt);
    }

    [Fact]
    public async Task An_answered_question_is_remembered_with_its_route()
    {
        using var f = new ChatbotServiceTests.Fixture();
        const string question = "Khiếu nại đơn hàng như thế nào?";

        await f.Service(new PromptModel()).SendAsync("conversation", f.Request with { Content = question }, default);

        f.Learning.Verify(l => l.RecordAsync("CUSTOMER", ChatbotLearning.Key(question)!, "guide:review-complaint", 1, 0, 0, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task An_off_topic_question_teaches_nothing()
    {
        using var f = new ChatbotServiceTests.Fixture();
        await f.Service(new PromptModel()).SendAsync("conversation", f.Request with { Content = "Thời tiết hôm nay thế nào?" }, default);
        Assert.Null(f.Saved.Learning);
        f.Learning.Verify(l => l.RecordAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Memory_that_cannot_be_read_or_written_never_fails_the_answer()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Learning.Setup(l => l.RecallAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("no table"));
        f.Learning.Setup(l => l.RecordAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("no table"));

        var result = await f.Service(new PromptModel()).SendAsync("conversation", f.Request with { Content = "Khiếu nại đơn hàng như thế nào?" }, default);

        Assert.Equal("COMPLETED", result.AssistantMessage.Status);
    }

    [Theory]
    [InlineData(null, false, 0, 0, 1)]   // first rating: 👎
    [InlineData(null, true, 0, 1, 0)]    // first rating: 👍
    [InlineData(true, false, 0, -1, 1)]  // changed its mind: 👍 → 👎
    [InlineData(false, true, 0, 1, -1)]  // changed its mind: 👎 → 👍
    public async Task A_rating_moves_the_route_that_answered(bool? previous, bool helpful, int uses, int up, int down)
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Saved = f.Saved with { Status = "COMPLETED", Learning = new("don hang khieu nai", "guide:review-complaint") };
        f.Store.Setup(s => s.FeedbackAsync(It.IsAny<ChatbotActor>(), "conversation", "answer", helpful, null, It.IsAny<CancellationToken>())).ReturnsAsync(previous);

        await f.Service().FeedbackAsync("conversation", "answer", helpful, null, default);

        f.Learning.Verify(l => l.RecordAsync("CUSTOMER", "don hang khieu nai", "guide:review-complaint", uses, up, down, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task The_same_rating_twice_counts_once()
    {
        using var f = new ChatbotServiceTests.Fixture();
        f.Saved = f.Saved with { Status = "COMPLETED", Learning = new("don hang khieu nai", "guide:review-complaint") };
        f.Store.Setup(s => s.FeedbackAsync(It.IsAny<ChatbotActor>(), It.IsAny<string>(), It.IsAny<string>(), true, null, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        await f.Service().FeedbackAsync("conversation", "answer", true, null, default);

        f.Learning.Verify(l => l.RecordAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private sealed class PromptModel : IChatbotModel
    {
        public int Calls;
        public string Prompt = "";
        public string Name => "GROQ";
        public bool Available => true;

        public async Task<ChatbotProviderResult> GenerateAsync(
            ChatbotProviderRequest request, Func<string, CancellationToken, Task> delta, CancellationToken ct)
        {
            Calls++;
            Prompt = request.SystemPrompt;
            if (request.FinalAnswer) await delta("Mình sẽ hướng dẫn bạn.", ct);
            return new(Name, "test", request.FinalAnswer ? "" : "Mình sẽ hướng dẫn bạn.", [], null, new(40, 5));
        }
    }
}
