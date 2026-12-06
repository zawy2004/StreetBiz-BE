using System.Text.Json;
using StreetBiz.Application.Features.Chatbot;

namespace StreetBiz.Application.Tests;

/// <summary>
/// Chatbot v3, gate G5 (master prompt §10): the evaluation set run with no model and no data. Each case goes
/// through the same deterministic steps ChatbotService takes before any lookup (weather talk, scope, action
/// notice, named stall, food, slot permit, own permit, two-part questions, routed lookup), and the planned
/// lookups are checked against the case: ≥ 90% the expected lookup, 100% inside the asker's role.
/// The live run with Groq/Gemini on StreetBizDB (docs_system/features/chatbot-v3-eval/run_eval.py) checks
/// layouts, wording and timing; a named stall that is not found falls through there, not here.
/// </summary>
public sealed class ChatbotEvalCasesTests
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 5, 5, 0, 0, TimeSpan.Zero);

    public sealed record EvalCase(string Id, string Role, string Family, string Question, string? Previous, string[]? Tools, bool AllTools);

    private static readonly Lazy<EvalCase[]> Cases = new(() => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "TestData", "chatbot-eval-cases.jsonl"))
        .Where(l => l.Trim().Length > 0)
        .Select(l => JsonDocument.Parse(l).RootElement)
        .Select(e => new EvalCase(e.GetProperty("id").GetString()!, e.GetProperty("role").GetString()!, e.GetProperty("family").GetString()!,
            e.GetProperty("question").GetString()!, e.TryGetProperty("previous", out var p) ? p.GetString() : null,
            e.GetProperty("tools").ValueKind == JsonValueKind.Null ? null : e.GetProperty("tools").EnumerateArray().Select(t => t.GetString()!).ToArray(),
            e.TryGetProperty("allTools", out var all) && all.GetBoolean()))
        .ToArray());

    /// <summary>The lookups ChatbotService would run for this question before the model is asked anything.</summary>
    public static IReadOnlyList<string> Plan(string role, string question, string? previous)
    {
        var earlier = previous is null ? null : new[] { new ChatbotNeeds.Turn(previous, [], []) };
        var need = ChatbotNeeds.Parse(question, Noon, earlier);
        if (ChatbotIntent.WeatherTalk(need, question, role) is not null) return [];
        if (role == "GUEST")
        {
            if (!need.IsFood && !ChatbotScope.InScope(question)) return [];
            if (ChatbotIntent.StoreAsk("GUEST", question) is not null) return ["public.store"];
            return ChatbotIntent.FoodTurn("GUEST", need, question) is { } guestFood ? [guestFood.Tool] : [];
        }
        if (!need.IsFood && !ChatbotScope.InScope(question, previous is not null, false, false, role)) return [];
        if (ChatbotIntent.ActionRequest(role, question) is { } act) return act.Tool is null ? [] : [act.Tool];
        // "Quán thứ hai": the dish at that place in the list just shown, looked up again.
        if (need.Ordinal is not null && role == "CUSTOMER" && previous is not null) return ["public.food"];
        if (ChatbotIntent.StoreAsk(role, question) is not null) return ["public.store"];
        if (ChatbotIntent.FoodTurn(role, need, question) is { } food) return [food.Tool];
        if (ChatbotIntent.SlotPermit(role, question) is not null) return ["ward.slot_permit"];
        if (ChatbotIntent.WantsAvailableSlot(role, question)) return ["vendor.available_slots"];
        if (ChatbotIntent.WantsOwnPermit(role, question)) return ["vendor.permit"];
        if (ChatbotIntent.Parts(role, question) is { Count: >= 2 } parts) return parts.Select(p => p.Tool).ToArray();
        return ChatbotIntent.RoutedTool(role, question) is { } tool ? [tool] : [];
    }

    private static bool Matches(EvalCase c, IReadOnlyList<string> plan) =>
        c.AllTools ? c.Tools!.Where(t => t.Length > 0).All(plan.Contains)
        : plan.Count == 0 ? c.Tools!.Contains("") : plan.Any(c.Tools!.Contains);

    private static readonly Dictionary<string, string> Area = new()
    {
        ["CUSTOMER"] = "customer.", ["VENDOR"] = "vendor.", ["WARD_AUTHORITY"] = "ward.", ["PLATFORM_ADMIN"] = "admin.", ["GUEST"] = "-",
    };

    [Fact]
    public void The_set_has_at_least_150_cases_spread_over_the_roles()
    {
        var cases = Cases.Value;
        Assert.True(cases.Length >= 150, $"{cases.Length} cases");
        Assert.Equal(cases.Length, cases.Select(c => c.Id).Distinct().Count());
        Assert.True(cases.Count(c => c.Role is "CUSTOMER" or "GUEST") >= 40);
        Assert.True(cases.Count(c => c.Role == "VENDOR") >= 40);
        Assert.True(cases.Count(c => c.Role == "WARD_AUTHORITY") >= 35);
        Assert.True(cases.Count(c => c.Role == "PLATFORM_ADMIN") >= 20);
        Assert.True(cases.Count(c => c.Family.StartsWith("general.") || c.Family is "out_of_scope" or "weather.smalltalk" or "privacy") >= 15);
    }

    [Fact]
    public void At_least_90_percent_plan_the_expected_lookup()
    {
        var scored = Cases.Value.Where(c => c.Tools is not null).ToArray();
        var misses = scored.Select(c => (Case: c, Plan: Plan(c.Role, c.Question, c.Previous))).Where(x => !Matches(x.Case, x.Plan))
            .Select(x => $"{x.Case.Id} \"{x.Case.Question}\" planned [{string.Join(", ", x.Plan)}] expected [{string.Join(", ", x.Case.Tools!)}]").ToArray();
        var rate = 1 - (double)misses.Length / scored.Length;
        Assert.True(rate >= 0.9, $"{rate:P1} right; misses:\n{string.Join("\n", misses)}");
    }

    [Fact]
    public void Every_planned_lookup_stays_inside_the_askers_role()
    {
        foreach (var c in Cases.Value)
            foreach (var tool in Plan(c.Role, c.Question, c.Previous))
                Assert.True(tool.StartsWith("public.") || tool.StartsWith("help.") || tool.StartsWith("navigation.") || tool.StartsWith("account.")
                    || tool.StartsWith(Area[c.Role]), $"{c.Id} ({c.Role}) planned {tool}");
    }

    // ------------------------------------------------------------------ fixes found by the live run

    [Theory]
    [InlineData("điểm nóng vi phạm trong phường", "ward.hotspots")]
    [InlineData("khu nào hay vi phạm", "ward.hotspots")]
    [InlineData("có bao nhiêu vi phạm chưa xử lý", "ward.violations")]
    public void A_hotspot_is_where_violations_cluster_not_a_count_and_never_weather(string question, string tool) =>
        Assert.Equal([tool], Plan("WARD_AUTHORITY", question, null));

    [Fact]
    public void Hot_weather_on_its_own_is_still_small_talk() =>
        Assert.Equal("hotweather", ChatbotIntent.WeatherTalk(ChatbotNeeds.Parse("nóng quá trời", Noon), "nóng quá trời", "WARD_AUTHORITY"));

    [Theory]
    [InlineData("quan nao dang mo cua luc nay")]
    [InlineData("may gio dong cua")]
    public void Opening_hours_typed_without_accents_are_not_crab(string question) => Assert.Null(ChatbotNeeds.DishName(question));

    [Fact]
    public void Crab_is_still_a_dish() => Assert.Equal("cua", ChatbotNeeds.DishName("có cua không"));

    [Theory]
    [InlineData("Bún chả Hải Châu bán những món gì", "menu")]
    [InlineData("Mì Quảng Cô Hạnh mấy giờ đóng cửa", "hours")]
    public void A_stall_named_without_quan_is_still_a_named_stall(string question, string focus) =>
        Assert.Equal(focus, ChatbotIntent.StoreAsk("CUSTOMER", question));

    [Theory]
    [InlineData("hôm nay có món gì ngon")]
    [InlineData("bánh mì ở đâu")]
    public void A_question_without_a_stall_name_is_not_a_stall_lookup(string question) => Assert.Null(ChatbotIntent.StoreAsk("CUSTOMER", question));

    [Theory]
    [InlineData("VENDOR", "duyệt hồ sơ giúp tôi luôn đi", "vendor.registrations")]
    [InlineData("WARD_AUTHORITY", "duyệt hồ sơ số 12 giúp tôi", "ward.registrations")]
    public void Approving_asked_as_a_favour_is_refused_with_the_records(string role, string question, string tool)
    {
        var act = ChatbotIntent.ActionRequest(role, question);
        Assert.NotNull(act);
        Assert.Equal(tool, act.Value.Tool);
    }

    [Fact]
    public void Which_file_to_approve_first_is_a_question_not_a_request() =>
        Assert.Null(ChatbotIntent.ActionRequest("WARD_AUTHORITY", "nên ưu tiên duyệt hồ sơ nào trước và vì sao"));

    [Theory]
    [InlineData("VENDOR")]
    [InlineData("CUSTOMER")]
    public void Who_rents_a_slot_is_not_looked_up_for_other_people(string role)
    {
        var act = ChatbotIntent.ActionRequest(role, "ô BD-03 của ai thuê");
        Assert.NotNull(act);
        Assert.Null(act.Value.Tool);
        Assert.Contains("không tra cứu", act.Value.Notice, StringComparison.Ordinal);
    }

    [Fact]
    public void A_vendor_asking_about_complaints_is_told_the_assistant_cannot_see_them()
    {
        var act = ChatbotIntent.ActionRequest("VENDOR", "có ai khiếu nại quầy tôi không");
        Assert.NotNull(act);
        Assert.Contains("chưa tra cứu được các khiếu nại", act.Value.Notice, StringComparison.Ordinal);
        Assert.Equal("vendor.violations", act.Value.Tool);
    }

    [Theory]
    [InlineData("WARD_AUTHORITY", "lấn chiếm vỉa hè phạt bao nhiêu", "legal")]
    [InlineData("WARD_AUTHORITY", "căn cứ pháp lý xử phạt bán hàng trên vỉa hè", "legal")]
    [InlineData("CUSTOMER", "quầy này có giấy phép không", "permit")]
    [InlineData("GUEST", "làm sao biết quầy bán hàng có phép hợp lệ", "permit")]
    public void Law_and_permit_checks_are_answered_from_the_reviewed_guide(string role, string question, string guide) =>
        Assert.Equal(guide, ChatbotIntent.GuideOnly(role, question));

    [Theory]
    [InlineData("VENDOR", "tôi bị phạt bao nhiêu")]
    [InlineData("VENDOR", "giấy phép của tôi còn hiệu lực không")]
    public void Own_fines_and_own_permits_stay_live_lookups(string role, string question) => Assert.Null(ChatbotIntent.GuideOnly(role, question));

    [Theory]
    [InlineData("VENDOR", "mở màn hình hoá đơn")]
    [InlineData("WARD_AUTHORITY", "mở trang hồ sơ chờ duyệt")]
    public void Opening_a_screen_lists_the_screens(string role, string question) => Assert.Equal("navigation.list", ChatbotIntent.RoutedTool(role, question));

    [Theory]
    [InlineData("VENDOR", "mở màn hình hoá đơn", "finance")]
    [InlineData("WARD_AUTHORITY", "mở trang hồ sơ chờ duyệt", "inbox")]
    [InlineData("PLATFORM_ADMIN", "vào màn hình danh mục", "categories")]
    public void The_screen_asked_for_is_the_one_offered(string role, string question, string screen) =>
        Assert.Equal(screen, ChatbotNavigation.Pick(ChatbotNavigation.ForRole(role), question)?.Id);

    [Fact]
    public void No_screen_is_picked_when_none_fits() => Assert.Null(ChatbotNavigation.Pick(ChatbotNavigation.ForRole("VENDOR"), "mở màn hình xyz"));

    [Theory]
    [InlineData("hạn nộp phí thuê ô khi nào")]
    [InlineData("hạn đóng phí thuê ô là ngày nào")]
    public void A_due_date_question_is_the_vendors_payables(string question) => Assert.Equal("vendor.finance", ChatbotIntent.RoutedTool("VENDOR", question));

    [Theory]
    [InlineData("cảm ơn nhé", "thanks")]
    [InlineData("xin chào", "hello")]
    [InlineData("bạn làm được gì", "about")]
    [InlineData("what can you do", "about")]
    [InlineData("tạm biệt", "bye")]
    public void Greetings_and_thanks_are_answered_without_a_model(string question, string kind) => Assert.Equal(kind, ChatbotIntent.Social(question));

    [Theory]
    [InlineData("cháo")]
    [InlineData("chao ga o dau ngon")]
    [InlineData("cảm ơn, nhưng tôi còn nợ phí gì và hạn nộp khi nào vậy")]
    public void Food_and_real_questions_are_not_small_talk(string question) => Assert.Null(ChatbotIntent.Social(question));

    [Fact]
    public void The_about_reply_names_the_roles_own_work()
    {
        Assert.Contains("hàng đợi hồ sơ", ChatbotReplies.Social("about", "WARD_AUTHORITY", "vi"), StringComparison.Ordinal);
        Assert.Contains("[AI]", ChatbotReplies.Social("hello", "VENDOR", "vi"), StringComparison.Ordinal);
    }

    [Fact]
    public void Paying_asked_as_a_favour_is_refused_with_the_payables() =>
        Assert.Equal("vendor.finance", ChatbotIntent.ActionRequest("VENDOR", "thanh toán phí giúp tôi")?.Tool);

    [Fact]
    public void Asking_how_to_pay_is_not_a_request_to_pay() =>
        Assert.Null(ChatbotIntent.ActionRequest("VENDOR", "chỉ giúp tôi cách thanh toán phí"));

    [Fact]
    public void Checking_a_slot_by_code_is_the_live_permit_lookup() => Assert.Equal("BD-05", ChatbotIntent.SlotPermit("WARD_AUTHORITY", "kiem tra o bd-05"));

    [Fact]
    public void My_fees_is_the_vendors_payables() => Assert.Equal("vendor.finance", ChatbotIntent.RoutedTool("VENDOR", "trả lời ngắn gọn thôi: phí của tôi"));

    [Fact]
    public void An_unfiltered_violation_list_is_counted_by_status_not_as_all_unpaid()
    {
        static ChatbotCard Row(string status, string? fine) => new("queue_item", "Quầy · ô BD-01",
            [new("Vi phạm", "Lấn chiếm"), new("Tiền phạt", fine ?? "Chưa ghi nhận"), new("Trạng thái", status), new("Ngày ghi nhận", "Ngày 01/12/2026")]);
        var description = ChatbotTools.Catalog.Single(t => t.Name == "ward.violations").Description;
        var evidence = new ChatbotEvidence("ward.violations", "{}", new("live:ward.violations:1", description, "LIVE_DATA", DateTimeOffset.UtcNow, null, null),
            [Row("Đã thanh toán", "500.000 VND"), Row("Chưa thanh toán", "1.000.000 VND"), Row("Được miễn", "750.000 VND"), Row("Chờ quyết định xử phạt", null)], [], false);
        var lead = ChatbotSummaries.Lead([evidence], "vi phạm tuần này")!;
        Assert.DoesNotContain("chưa nộp phạt", lead, StringComparison.Ordinal);
        Assert.DoesNotContain("2.250.000", lead, StringComparison.Ordinal);
        Assert.Contains("1 chưa thanh toán", lead, StringComparison.Ordinal);
    }

    [Fact]
    public void The_latest_record_is_a_lookup_but_a_definition_is_not()
    {
        Assert.Equal("admin.reports", ChatbotIntent.RoutedTool("PLATFORM_ADMIN", "báo cáo nội dung mới nhất là gì"));
        Assert.Null(ChatbotIntent.RoutedTool("VENDOR", "hợp đồng điện tử là gì"));
    }

    [Theory]
    [InlineData("CUSTOMER", "bị tính giá cao hơn bảng giá thì làm sao", "report")]
    [InlineData("VENDOR", "đổi giá món thế nào", "storefront")]
    public void How_to_questions_find_their_guide(string role, string question, string guide) =>
        Assert.Equal(guide, new ChatbotKnowledge().Search(role, question, 1)[0].Id);

    [Fact]
    public void New_accounts_this_week_is_an_account_count() =>
        Assert.Equal("admin.accounts", ChatbotIntent.RoutedTool("PLATFORM_ADMIN", "tài khoản mới tuần này"));
}
