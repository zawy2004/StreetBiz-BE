namespace StreetBiz.Application.Features.Chatbot;

/// <summary>Cheap, deterministic shortcuts. Ambiguous/detail questions still go through scoped model tools.</summary>
public static class ChatbotIntent
{
    public static bool WantsAvailableSlot(string role, string question)
    {
        if (role != "VENDOR") return false;
        var q = ChatbotScope.Pad(question);
        if (new[] { " don thue ", " ho so thue ", " hop dong ", " thu tuc ", " huong dan " }.Any(q.Contains))
            return false;
        var slot = new[] { " o thue ", " thue o ", " o trong ", " o via he ", " o nao ", " mot o ", " o chua " }.Any(q.Contains);
        return slot && new[] { " goi y ", " tim ", " phu hop ", " con trong ", " chua co ai thue ", " co o ", " muon thue " }.Any(q.Contains)
            || Route(role, question) == "vendor.available_slots";
    }

    /// <summary>
    /// The food lookup a buyer's question needs, straight from the parsed need with no model call:
    /// a bare dish name searches that dish; anything with a feeling, meal, budget or other filter (or a
    /// follow-up such as "món khác") gets suggestions. Only for roles that may read public listings.
    /// </summary>
    public static (string Tool, string Arguments)? FoodTurn(string role, ChatbotNeed need, string question)
    {
        if (role is not ("CUSTOMER" or "GUEST")) return null;
        if (need.IsFood && need.Confidence >= 0.7)
            return need.Dish is { } dish && !need.HasConstraints && need.FollowUp is null
                ? ("public.food", ChatbotJson.Serialize(new { query = dish }))
                : ("public.food_suggest", ChatbotNeeds.Arguments(need));
        return FoodQuery(role, question) is { } named ? ("public.food", ChatbotJson.Serialize(new { query = named })) : null;
    }

    /// <summary>
    /// "Trời lạnh quá" on its own: small talk about the weather, answered warmly without a lookup. A
    /// question that names a lookup of the asker's role ("điểm nóng vi phạm") is never small talk.
    /// </summary>
    public static string? WeatherTalk(ChatbotNeed need, string question, string role = "GUEST")
    {
        if (need.IsFood || need.Context is not ("cold" or "hotweather")) return null;
        if (Route(role, question) is not null) return null;
        var padded = ChatbotScope.Pad(question);
        if (padded.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 8) return null;
        // A forecast question stays out of scope: the assistant has no weather data.
        if (new[] { " du bao ", " nhiet do ", " bao nhieu do ", " ngay mai ", " forecast ", " temperature ", " tomorrow " }.Any(padded.Contains)) return null;
        return need.Context;
    }

    /// <summary>
    /// Greetings, thanks, goodbyes and "bạn làm được gì" (master prompt §5.5): one line for the role and three
    /// openers, with no lookup and no model. Only short messages; anything longer is a real question.
    /// </summary>
    public static string? Social(string question)
    {
        var q = ChatbotScope.Pad(question);
        var words = q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        if (words is 0 or > 7) return null;
        bool Has(params string[] terms) => terms.Any(t => q.Contains(" " + t + " ", StringComparison.Ordinal));
        if (Has("ban lam duoc gi", "ban giup duoc gi", "giup duoc gi", "lam duoc nhung gi", "giup gi duoc", "ban la ai", "what can you do", "who are you"))
            return "about";
        if (Has("cam on", "thanks", "thank you", "cam on ban")) return "thanks";
        if (Has("tam biet", "bye", "hen gap lai")) return "bye";
        // Bare "chao" is also "cháo" (porridge) once accents go: greet only on the accented word or a clear greeting.
        var lower = question.Normalize(System.Text.NormalizationForm.FormC).ToLowerInvariant();
        if (words <= 4 && (lower.Contains("chào", StringComparison.Ordinal) || Has("xin chao", "hello", "hi", "hey", "alo"))) return "hello";
        return null;
    }

    /// <summary>Only simple explicit dish requests; questions with constraints still use scoped model tools.</summary>
    public static string? FoodQuery(string role, string question)
    {
        if (role is not ("CUSTOMER" or "GUEST")) return null;
        var original = question.Normalize(System.Text.NormalizationForm.FormC).Trim();
        var normalized = ChatbotKnowledge.Normalize(original);
        var prefix = new[] { "toi muon an ", "minh muon an ", "em muon an ", "tim quay ban ", "tim quan ban " }
            .FirstOrDefault(normalized.StartsWith);
        if (prefix is null) return null;
        var dish = original[prefix.Length..].Trim().TrimEnd('.', '!', '?').Trim();
        if (dish.Length is < 2 or > 80) return null;
        var words = " " + ChatbotKnowledge.Normalize(dish) + " ";
        if (new[] { " o ", " gan ", " duoi ", " tren ", " khong ", " nao ", " gi ", " hay ", " va ", " hom nay " }.Any(words.Contains)) return null;
        return dish;
    }

    /// <summary>"Ô HC-08 còn hiệu lực không?" from an officer: a live permit lookup by slot code, typed or spoken.</summary>
    public static string? SlotPermit(string role, string question)
    {
        if (role != "WARD_AUTHORITY") return null;
        var q = ChatbotKnowledge.Normalize(question);
        if (!new[] { "giay phep", "hieu luc", "con han", "hop le", "het han", "kiem tra", "tra cuu" }.Any(q.Contains)) return null;
        var match = System.Text.RegularExpressions.Regex.Match(question, @"(?<![\p{L}\d-])([A-Za-z]{1,4}-?\d{1,4})(?![\p{L}\d-])");
        return match.Success ? match.Groups[1].Value.ToUpperInvariant() : null;
    }

    /// <summary>
    /// "Duyệt giúp tôi…", "hủy đơn giúp…": the assistant never acts, so it says so plainly, names
    /// the screen where the user can do it and, where it helps, shows the records involved.
    /// </summary>
    public static (string Notice, string? Tool)? ActionRequest(string role, string question)
    {
        var q = ChatbotScope.Pad(question);
        bool Has(params string[] terms) => terms.Any(t => q.Contains(" " + t + " ", StringComparison.Ordinal));
        // "Phạt quầy X giúp tôi": a penalty asked for, whatever sits between the verb and "giúp".
        var penalize = Has("phat", "xu phat", "ghi vi pham", "lap bien ban") && Has("giup", "ho toi", "hay phat", "phat di", "phat ngay", "phat luon");
        // "duyệt hộ" is a request; "duyệt hồ sơ nào trước" (the same letters without accents) is a question.
        var asksToAct = penalize || Has("duyet ho") && !Has("duyet ho so")
            || Has("duyet", "phe duyet", "tu choi", "thanh toan", "tra tien", "nop tien", "huy don", "hoan tien", "khoa tai khoan")
                && Has("giup", "dum", "ho toi", "ho minh", "luon di", "di nhe") && !Has("cach", "lam sao", "huong dan", "the nao", "o dau") || Has("duyet giup", "hay duyet", "phe duyet giup", "tu choi giup", "hay tu choi", "xoa giup", "hay xoa",
            "thanh toan giup", "thanh toan ho", "tra tien giup", "huy don giup", "huy giup", "hay huy", "hoan tien giup", "phat giup",
            "ghi vi pham giup", "lap bien ban giup", "khoa tai khoan giup", "hay khoa", "gia han giup", "nop ho so giup", "nop giup");
        // BR-44: sidewalk compliance (violations, penalties, patrol, stall permits) is not the platform administrator's;
        // say so instead of letting a model guess who to contact.
        if (role == "PLATFORM_ADMIN" && Has("vi pham", "xu phat", "bien ban", "tuan tra", "no phi", "giay phep quay", "giay phep cua quay", "lan chiem"))
            return ("Vi phạm, xử phạt, tuần tra và giấy phép của quầy thuộc thẩm quyền **cán bộ phường** nơi có quầy. Quản trị nền tảng không có quyền tuân thủ vỉa hè, nên mình không tra cứu hay thao tác dữ liệu này.", null);
        if (role is "VENDOR" or "CUSTOMER" or "GUEST" && Has("cua ai", "ai thue", "ai dang thue", "nguoi thue", "chu o", "ai dung")
            && System.Text.RegularExpressions.Regex.IsMatch(question, @"(?<![\p{L}\d-])[A-Za-z]{1,4}-?\d{1,4}(?![\p{L}\d-])"))
            return (role == "VENDOR"
                ? "Người đang thuê một ô là thông tin riêng của hộ kinh doanh đó; chỉ cán bộ phường quản lý ô xem được, nên mình không tra cứu. Bạn có thể xem các ô còn trống để thuê ở mục **Ô thuê**."
                : "Người đang thuê một ô là thông tin riêng của hộ kinh doanh đó, nên mình không tra cứu. Muốn biết quầy có được phép bán hay không, bạn **quét mã QR** dán tại quầy để kiểm tra trực tiếp.", null);
        if (role == "VENDOR" && Has("khieu nai", "phan anh", "to cao") && Has("quay toi", "quan toi", "cua toi", "ve toi", "quay minh", "quan minh", "cua minh", "ve minh"))
            return ("Khiếu nại và phản ánh của người mua do cán bộ phường và quản trị nền tảng tiếp nhận; trợ lý chưa tra cứu được các khiếu nại về quầy của bạn. "
                + "Nếu một phản ánh dẫn đến vi phạm được ghi nhận, bạn sẽ thấy ở mục **Vi phạm** và có quyền giải trình. Đây là các vi phạm đã ghi nhận của bạn:", "vendor.violations");
        if (!asksToAct) return null;
        return role switch
        {
            "WARD_AUTHORITY" when Has("don thue") => ("Mình không tự duyệt hay từ chối đơn thuê được; quyết định do bạn thực hiện ở **Hộp duyệt**. Đây là các đơn thuê đang chờ để bạn đối chiếu:", "ward.rentals"),
            "WARD_AUTHORITY" when Has("gia han") => ("Mình không tự duyệt đề nghị gia hạn được; bạn quyết định ở **Hộp duyệt**. Đây là các đề nghị đang chờ:", "ward.renewals"),
            "WARD_AUTHORITY" when Has("ho so", "dang ky") || Has("duyet giup", "hay duyet") => ("Mình không tự duyệt hay từ chối hồ sơ được; quyết định do bạn thực hiện ở **Hộp duyệt**. Đây là các hồ sơ đang chờ để bạn đối chiếu:", "ward.registrations"),
            "WARD_AUTHORITY" => ("Mình không ghi vi phạm hay xử phạt thay cán bộ được; việc này làm ở màn hình **Tuần tra**.", null),
            "VENDOR" when penalize => ("Mình không ghi vi phạm hay xử phạt; việc đó do cán bộ phường có thẩm quyền quyết định.", null),
            "VENDOR" when Has("thanh toan", "tra tien") => ("Mình không thanh toán hộ được; bạn thanh toán ở mục **Tài chính** qua cổng thanh toán. Đây là các khoản bạn đang cần trả:", "vendor.finance"),
            "VENDOR" when Has("gia han") => ("Mình không tự gia hạn được; bạn gửi đề nghị gia hạn trên màn hình **Hợp đồng**. Đây là các hợp đồng của bạn:", "vendor.contracts"),
            "VENDOR" when Has("huy don", "huy giup", "hay huy") => ("Mình không thao tác đơn hàng thay bạn được; hãy nhận hoặc từ chối đơn ở **Bảng đơn hàng**. Đây là các đơn đang cần xử lý:", "vendor.orders"),
            "VENDOR" => ("Mình không nộp hay duyệt hồ sơ thay bạn được; bạn thao tác ở mục **Hồ sơ kinh doanh**, còn việc duyệt do cán bộ phường quyết định. Đây là hồ sơ của bạn:", "vendor.registrations"),
            "CUSTOMER" when penalize => ("Mình không xử phạt quầy được; việc đó do cán bộ phường quyết định. Nếu quầy bán sai giá hoặc có vấn đề, bạn gửi **phản ánh** ở trang quầy. Đây là các phản ánh bạn đã gửi:", "customer.reports"),
            "CUSTOMER" => ("Mình không hủy đơn, thanh toán hay hoàn tiền thay bạn được; hãy mở đơn trong mục **Đơn hàng** để thao tác. Đây là các đơn gần đây của bạn:", "customer.orders"),
            // BR-44: the platform administrator has no sidewalk-compliance authority, so no ward tool is called.
            "PLATFORM_ADMIN" when penalize || Has("vi pham", "bien ban") => ("Ghi vi phạm và xử phạt là việc của **cán bộ phường** nơi có quầy. Quản trị nền tảng không có quyền tuân thủ vỉa hè, nên mình không tra cứu hay thao tác dữ liệu này.", null),
            "PLATFORM_ADMIN" => ("Mình chỉ tra cứu, không xóa, khóa hay xử lý nội dung thay bạn; bạn thao tác ở **Kiểm duyệt nội dung** hoặc **Quản lý tài khoản**.", null),
            _ => ("Mình chỉ hướng dẫn và tra cứu, không thực hiện thao tác thay bạn.", null),
        };
    }

    /// <summary>
    /// The reviewed guide that answers a question by itself, with no live lookup and no model: legal grounds
    /// and fine amounts ("lấn chiếm vỉa hè phạt bao nhiêu"), or how a buyer checks a stall's permit (BR-39:
    /// only a live QR scan decides, so "quầy này có giấy phép không" gets the scan steps).
    /// </summary>
    public static string? GuideOnly(string role, string question)
    {
        var q = ChatbotKnowledge.Normalize(question);
        if (new[] { "dieu luat", "nghi dinh", "can cu phap ly", "muc phat" }.Any(q.Contains) || AsksFineAmount(q)) return "legal";
        if (role is "CUSTOMER" or "GUEST" && new[] { "giay phep", "co phep", "phep hop le", "hop phap", "duoc phep ban" }.Any(q.Contains)) return "permit";
        return null;
    }

    /// <summary>"Phạt bao nhiêu" about the law, not "tôi bị phạt bao nhiêu" (the user's own fines, a lookup).</summary>
    private static bool AsksFineAmount(string q) =>
        q.Contains("phat bao nhieu", StringComparison.Ordinal) && !new[] { "toi bi phat", "minh bi phat", "em bi phat", "da bi phat" }.Any(q.Contains);

    /// <summary>"Giấy phép của tôi còn hiệu lực không?" from a vendor: a live check of each active contract's permit.</summary>
    public static bool WantsOwnPermit(string role, string question)
    {
        if (role != "VENDOR") return false;
        var q = ChatbotScope.Pad(question);
        if (new[] { " lam sao ", " cach ", " huong dan ", " thu tuc " }.Any(q.Contains)) return false;
        return new[] { " giay phep ", " qr " }.Any(q.Contains)
            && new[] { " hieu luc ", " con han ", " het han ", " hop le ", " con khong ", " the nao ", " ra sao ", " con dung " }.Any(q.Contains)
            || Route(role, question) == "vendor.own_permit";
    }

    /// <summary>"Tôi nên làm gì tiếp theo?", "Hôm nay có việc gì?": the same digest as the daily briefing.</summary>
    public static bool WantsNextSteps(string question)
    {
        var q = ChatbotScope.Pad(question);
        return new[] { " lam gi tiep ", " nen lam gi ", " can lam gi ", " viec can lam ", " viec gi ", " co gi can ", " uu tien gi ",
            " hom nay co gi ", " can chu y ", " viec tiep theo ", " buoc tiep theo ", " xu ly gi ", " xu ly truoc ", " lam gi truoc ",
            " viec nao truoc ", " can xu ly nhung gi ", " con viec gi ", " ton dong gi " }.Any(q.Contains);
    }

    /// <summary>
    /// "Thuế" (tax), never "thuê" (rent). Both fold to "thue" once accents go, so the accented word decides,
    /// or a phrase only tax uses ("nộp thuế", "ngưỡng doanh thu", "GTGT"). "Ô thuê", "đơn thuê" stay rent.
    /// </summary>
    public static bool AsksTax(string question)
    {
        var lower = question.Normalize(System.Text.NormalizationForm.FormC).ToLower(System.Globalization.CultureInfo.GetCultureInfo("vi-VN"));
        var q = ChatbotScope.Pad(question);
        var rent = new[] { " o thue ", " thue o ", " don thue ", " hop dong thue ", " gia thue ", " cho thue ", " thue via he ", " tien thue o ", " phi thue " }.Any(q.Contains);
        if (lower.Contains("thuế", StringComparison.Ordinal)) return true;
        // "Hợp đồng thuê" folds to "hop dong thue", which holds "dong thue" (đóng thuế): take the contract out first.
        q = q.Replace(" hop dong thue ", " hop_dong thue ", StringComparison.Ordinal);
        if (new[] { " nop thue ", " dong thue ", " khai thue ", " ke khai ", " thue suat ", " ma so thue ", " chiu thue ", " nguong doanh thu ",
                " nguong chiu thue ", " nguong thue ", " thue gtgt ", " thue tncn ", " thue thu nhap ", " gtgt ", " tncn ", " vuot nguong ",
                " gan nguong ", " nguong 1 ty ", " hoa don dien tu ", " so doanh thu ", " thong bao doanh thu " }.Any(q.Contains)) return true;
        return !rent && new[] { " muc thue ", " thue cua toi ", " tien thue ", " nguong " }.Any(q.Contains);
    }

    /// <summary>
    /// A buyer naming one stall and asking about it: its menu, its permit or its hours. The stall itself
    /// is matched against live listings by the lookup; "quán nào…" is a search, not a named stall.
    /// </summary>
    public static string? StoreAsk(string role, string question)
    {
        if (role is not ("CUSTOMER" or "GUEST")) return null;
        var q = ChatbotScope.Pad(question);
        var stallWord = new[] { " quan ", " quay ", " tiem ", " cua hang ", " gian hang ", " xe " }.Any(q.Contains);
        // Without "quán", only a menu or opening-hours question has a stall as its subject, and only with a name before it.
        var marker = new[] { " ban nhung mon ", " ban mon gi ", " ban gi ", " thuc don ", " menu ", " bang gia ", " may gio dong cua ", " may gio mo cua " }
            .Select(m => q.IndexOf(m, StringComparison.Ordinal)).Where(i => i >= 0).DefaultIfEmpty(-1).Min();
        var named = marker > 0 && q[..marker].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 2
            && !new[] { " hom nay ", " o day ", " gan day ", " quanh day " }.Any(q[..(marker + 1)].Contains);
        if (!stallWord && !named) return null;
        if (new[] { " quan nao ", " quay nao ", " tiem nao ", " cho nao ", " o dau ban ", " nhung quan ", " cac quan ", " quan gan ", " quay gan " }.Any(q.Contains)) return null;
        if (new[] { " giay phep ", " co phep ", " hop phap ", " duoc phep ", " qr " }.Any(q.Contains)) return "permit";
        if (new[] { " may gio ", " gio mo ", " mo cua ", " dong cua ", " con mo ", " dang mo ", " mo den " }.Any(q.Contains)) return "hours";
        if (new[] { " ban nhung mon ", " ban mon gi ", " ban gi ", " co mon gi ", " co nhung mon ", " nhung mon gi ", " thuc don ", " menu ",
                " bang gia ", " mon gi ", " gia bao nhieu ", " gia ca " }.Any(q.Contains)) return "menu";
        return null;
    }

    /// <summary>Arguments a shortcut adds to its lookup from the question: a reporting period, a status filter.</summary>
    public static string Arguments(string tool, string question, DateOnly today)
    {
        var q = ChatbotScope.Pad(question);
        switch (tool)
        {
            case "ward.collection" when Period(question, today) is { } period:
                return ChatbotJson.Serialize(new { from = period.From.ToString("yyyy-MM-dd"), to = period.To.ToString("yyyy-MM-dd") });
            case "customer.spending":
                return ChatbotJson.Serialize(new { period = SpendPeriod(question) });
            case "ward.violations":
                string? status = new[] { " chua nop phat ", " chua nop tien phat ", " chua dong phat ", " chua tra phat ", " no phat ", " chua nop " }.Any(q.Contains) ? "UNPAID"
                    : new[] { " cho xu phat ", " chua xu phat ", " cho quyet dinh ", " chua ra quyet dinh ", " chua co quyet dinh " }.Any(q.Contains) ? "PENDING_SANCTION"
                    : new[] { " da nop phat ", " da nop " }.Any(q.Contains) ? "PAID" : null;
                return status is null ? "{}" : ChatbotJson.Serialize(new { status });
            default:
                return "{}";
        }
    }

    /// <summary>
    /// Every lookup a question needs, with its arguments. A comparison of periods ("tháng này so với tháng trước",
    /// "tháng 11 so với tháng 10", "chi nhiều hơn tháng trước không") gets one lookup per period, so the figures
    /// of both sides are in the data before anyone compares them; anything else gets the one lookup.
    /// </summary>
    public static IReadOnlyList<string> ArgumentSets(string tool, string question, DateOnly today)
    {
        var single = Arguments(tool, question, today);
        var q = ChatbotScope.Pad(question);
        var mentions = PeriodWords.SelectMany(w => Positions(q, w.Word).Select(at => (At: at, w.Word, w.Spend)))
            .Concat(System.Text.RegularExpressions.Regex.Matches(q, @" thang (1[0-2]|[1-9]) ").Select(m => (At: m.Index, Word: m.Value.Trim(), Spend: (string?)null)))
            .OrderBy(m => m.At).DistinctBy(m => m.Word).ToList();
        var compares = new[] { " so voi ", " so sanh ", " nhieu hon ", " it hon ", " cao hon ", " thap hon ", " tang ", " giam ", " chenh lech ", " khac " }.Any(q.Contains);
        if (!compares) return [single];
        // "Chi nhiều hơn tháng trước không": the other side is the current period.
        if (mentions.Count == 1 && Current(mentions[0].Word) is { } current)
            mentions.Insert(0, (-1, current, PeriodWords.Single(w => w.Word == current).Spend));
        if (mentions.Count < 2) return [single];
        IEnumerable<string> sets = tool switch
        {
            "ward.collection" => mentions.Select(m => Period(" " + m.Word + " ", today))
                .OfType<(DateOnly From, DateOnly To)>()
                .Select(p => ChatbotJson.Serialize(new { from = p.From.ToString("yyyy-MM-dd"), to = p.To.ToString("yyyy-MM-dd") })),
            "customer.spending" => mentions.Select(m => m.Spend).OfType<string>().Select(p => ChatbotJson.Serialize(new { period = p })),
            _ => [],
        };
        var distinct = sets.Distinct().Take(3).ToArray();
        return distinct.Length >= 2 ? distinct : [single];

        static IEnumerable<int> Positions(string text, string word)
        {
            for (var at = text.IndexOf(" " + word + " ", StringComparison.Ordinal); at >= 0; at = text.IndexOf(" " + word + " ", at + 1, StringComparison.Ordinal))
                yield return at;
        }
        static string? Current(string word) => word switch { "thang truoc" => "thang nay", "tuan truoc" => "tuan nay", "hom qua" => "hom nay", _ => null };
    }

    /// <summary>Period words and the customer.spending period each one means (null where that lookup has none).</summary>
    private static readonly (string Word, string? Spend)[] PeriodWords =
    [
        ("hom nay", "today"), ("hom qua", null), ("tuan nay", "week"), ("tuan truoc", null), ("thang nay", "month"),
        ("thang truoc", "last_month"), ("quy nay", null), ("nam nay", "year"),
    ];

    /// <summary>"Hôm nay", "tuần này", "tháng này", "tháng trước", "tháng 11", "năm nay" as dates (Vietnam calendar).</summary>
    public static (DateOnly From, DateOnly To)? Period(string question, DateOnly today)
    {
        var q = ChatbotScope.Pad(question);
        if (q.Contains(" hom nay ")) return (today, today);
        if (q.Contains(" hom qua ")) return (today.AddDays(-1), today.AddDays(-1));
        if (q.Contains(" tuan nay ")) return (today.AddDays(-(((int)today.DayOfWeek + 6) % 7)), today);
        if (q.Contains(" tuan truoc "))
        {
            var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7) - 7);
            return (monday, monday.AddDays(6));
        }
        if (q.Contains(" thang truoc "))
        {
            var start = new DateOnly(today.Year, today.Month, 1).AddMonths(-1);
            return (start, start.AddMonths(1).AddDays(-1));
        }
        if (q.Contains(" thang nay ")) return (new DateOnly(today.Year, today.Month, 1), today);
        if (q.Contains(" quy nay ")) return (new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1), today);
        if (q.Contains(" nam nay ")) return (new DateOnly(today.Year, 1, 1), today);
        var month = System.Text.RegularExpressions.Regex.Match(q, @" thang (1[0-2]|[1-9]) ");
        if (month.Success)
        {
            var m = int.Parse(month.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var start = new DateOnly(m > today.Month ? today.Year - 1 : today.Year, m, 1);
            var end = start.AddMonths(1).AddDays(-1);
            return (start, end > today ? today : end);
        }
        return null;
    }

    private static string SpendPeriod(string question)
    {
        var q = ChatbotScope.Pad(question);
        return q.Contains(" hom nay ") ? "today" : q.Contains(" tuan nay ") ? "week" : q.Contains(" thang truoc ") ? "last_month"
            : q.Contains(" nam nay ") ? "year" : "month";
    }

    /// <summary>
    /// The lookup a common question needs: a near-verbatim curated question (question-bank.json) first,
    /// then the keyword router, then a looser curated match. Null for how-to, legal and mutation requests.
    /// Includes the two shortcut intents, vendor.own_permit and vendor.available_slots.
    /// </summary>
    public static string? Route(string role, string question)
    {
        if (role == "GUEST" || NotALookup(ChatbotKnowledge.Normalize(question))) return null;
        return ChatbotQuestionBank.Confident(role, question, ChatbotQuestionBank.Strong)
            ?? Tool(role, question)
            ?? ChatbotQuestionBank.Confident(role, question, ChatbotQuestionBank.Weak);
    }

    /// <summary>The routed lookup that is a real tool (not one of the shortcut intents handled before it).</summary>
    public static string? RoutedTool(string role, string question) =>
        Route(role, question) is { } tool && tool is not ("vendor.own_permit" or "vendor.available_slots") ? tool : null;

    /// <summary>
    /// A question that needs reasoning over the data rather than the data itself: what if ("nếu…"),
    /// a comparison ("so với tháng trước"), why ("vì sao tôi bị…"), advice ("có nên…", "để không bị…"),
    /// a calculation ("trung bình", "đến cuối năm") or two lookups in one ("…và…"). Null for the common
    /// questions the bank and router answer directly. The kind is passed to the analysis prompt.
    /// </summary>
    public static string? Specific(string role, string question)
    {
        if (role == "GUEST") return null;
        // How-to and legal questions are answered from the reviewed guides, not reasoned over data.
        if (NotALookup(ChatbotKnowledge.Normalize(question))) return null;
        var q = ChatbotScope.Pad(question);
        if (q.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 4) return null;
        bool Has(params string[] terms) => terms.Any(t => q.Contains(" " + t + " ", StringComparison.Ordinal));
        if (Has("tai sao", "vi sao", "ly do", "giai thich", "sao lai", "do dau ma", "tinh nhu the nao", "tinh the nao", "tinh ra sao", "cach tinh", "tinh sao", "can cu vao dau"))
            return "reason";
        if (Has("so voi", "so sanh", "nhieu hon", "it hon", "cao hon", "thap hon", "khac gi", "khac nhau", "chenh lech", "tang hay giam", "tang bao nhieu", "giam bao nhieu", "gap may lan"))
            return "comparison";
        if (Has("neu", "gia su", "gia nhu", "truong hop", "lo nhu", "phong khi", "thi sao", "thi co bi", "thi bi", "thi phai"))
            return "hypothetical";
        if (Has("co nen", "nen hay khong", "de khong bi", "de tranh", "anh huong", "hau qua", "bi gi", "co sao khong", "tinh them", "bao lau nua",
                "con bao lau", "kip khong", "co kip", "du de", "lam the nao de", "phai lam sao de", "nen lam the nao", "nen uu tien")
            || q.Contains(" nen ", StringComparison.Ordinal) && q.EndsWith(" khong ", StringComparison.Ordinal))
            return "advice";
        if (Has("trung binh", "moi ngay", "moi thang", "tong cong", "cong lai", "tru di", "con lai bao nhieu", "du kien", "den cuoi nam", "cuoi nam", "cuoi thang", "du bao"))
            return "calculation";
        return Parts(role, question).Count >= 2 ? "multiple" : null;
    }

    /// <summary>
    /// Two different lookups joined in one question, each half a question of its own (4+ words), split on
    /// the accented text so "thuế" and "thuê" stay apart: "tôi còn nợ bao nhiêu và thuế năm nay bao nhiêu".
    /// Each distinct lookup with the half that asks for it; empty unless there are at least two.
    /// </summary>
    public static IReadOnlyList<(string Tool, string Part)> Parts(string role, string question)
    {
        if (role == "GUEST" || NotALookup(ChatbotKnowledge.Normalize(question))) return [];
        var parts = System.Text.RegularExpressions.Regex.Split(question.Normalize(System.Text.NormalizationForm.FormC).ToLowerInvariant(),
                @"\s*(?:,|;|\?)?\s+(?:và|va|đồng thời|ngoài ra|còn nữa|kèm theo|cũng như)\s+|\?\s+")
            .Where(p => ChatbotScope.Pad(p).Split(' ', StringSplitOptions.RemoveEmptyEntries).Length >= 4).ToArray();
        if (parts.Length < 2) return [];
        var found = parts.Select(p => (Tool: RoutedTool(role, p), Part: p)).Where(x => x.Tool is not null)
            .Select(x => (x.Tool!, x.Part)).DistinctBy(x => x.Item1).ToArray();
        return found.Length >= 2 ? found : [];
    }

    /// <summary>How-to, legal and "do it for me" wording: never a data lookup.</summary>
    private static bool NotALookup(string q) =>
        new[] { "lam sao", "lam the nao", "huong dan", "cach ", "hay duyet", "tu dong", "xoa ", "thanh toan giup" }.Any(q.Contains)
        // "QR là gì" asks for a definition; "báo cáo mới nhất là gì" asks for the record.
        || q.Contains("la gi", StringComparison.Ordinal) && !new[] { "moi nhat", "gan nhat", "hien tai", "hom nay", "dau tien" }.Any(q.Contains)
        // Penalty amounts and legal grounds are answered from the reviewed legal guide, not a data lookup;
        // "tôi bị phạt bao nhiêu" is about the user's own fines, which is.
        || new[] { "muc phat", "nghi dinh", "dieu luat", "can cu phap ly" }.Any(q.Contains)
        || AsksFineAmount(q);

    public static string? Tool(string role, string question)
    {
        var q = ChatbotKnowledge.Normalize(question);
        // Never mistake requests for instructions or business mutations for a live lookup.
        if (NotALookup(q)) return null;
        var padded = ChatbotScope.Pad(question);
        if (role != "GUEST" && new[] { " mo man hinh ", " mo trang ", " vao man hinh ", " vao trang ", " di toi man hinh ", " chuyen sang man hinh ", " mo muc " }.Any(padded.Contains))
            return "navigation.list";
        if (role != "GUEST" && q.Contains("thong bao") && !AsksTax(question)) return "account.notifications";
        if (role is "VENDOR" or "WARD_AUTHORITY" && WantsNextSteps(question)) return "account.next_steps";
        var tax = AsksTax(question);
        return role switch
        {
            "CUSTOMER" when W("phan anh", "khieu nai") && W("cua toi", "toi gui", "toi da gui", "da gui", "xu ly chua", "toi dau roi", "the nao roi", "ket qua", "trang thai") => "customer.reports",
            "CUSTOMER" when Has("khieu nai", "danh gia", "hoan tien") => null,
            "CUSTOMER" when W("da chi", "chi bao nhieu", "chi tieu", "tieu bao nhieu", "tieu het", "tong chi", "het bao nhieu tien", "chi het", "tieu tien") => "customer.spending",
            "CUSTOMER" when Has("don hang", "don cua toi", "don toi dat", "mon toi dat", "don cua minh", "don minh dat", "mon minh dat", "da dat") => "customer.orders",
            "VENDOR" when tax => "vendor.tax",
            "VENDOR" when Has("doanh so", "ban duoc", "doanh thu hom nay", "doanh thu tuan", "doanh thu thang", "tong ket ban") => "vendor.sales",
            "VENDOR" when Has("don hang", "don moi", "don khach", "don ban", "khach dat", "don nao dang cho", "don dang cho", "don can xu ly") && !Has("don thue") => "vendor.orders",
            "VENDOR" when W("bang gia", "thuc don", "menu", "chua co anh", "thieu anh", "het mon", "mon cua toi", "mon an cua toi", "attp", "an toan thuc pham") => "vendor.menu",
            "VENDOR" when Has("hop dong") && Has("het han", "gia han", "con han", "thoi han") => "vendor.contracts",
            // "Tôi bị phạt những khoản nào": the fines themselves, unless the question is about what to pay first.
            "VENDOR" when Has("bi phat", "tien phat", "khoan phat") && !Has("khoan phi", "phi thue", "tra truoc", "thanh toan truoc", "dong truoc", "nop truoc", "uu tien", "tong no", "con no") => "vendor.penalties",
            "VENDOR" when Has("can dong", "phai tra", "con no", "dang no", "tong no", "khoan no", "tien no", "no phi", "tai chinh", "khoan nao",
                "tra truoc", "thanh toan truoc", "dong truoc", "nop truoc", "uu tien", "sap den han", "den han", "qua han", "khoan phi", "phi nao",
                "phai dong", "phai nop phi", "phai nop tien", "han nop", "han dong", "han tra", "han thanh toan")
                || W("toi no", "no bao nhieu", "no gi", "no nhung", "phi cua toi", "phi cua minh") => "vendor.finance",
            "VENDOR" when Has("hoa don") => "vendor.invoices",
            "VENDOR" when Has("tien phat", "khoan phat") => "vendor.penalties",
            "VENDOR" when Has("giao dich", "thanh toan cua toi") => "vendor.payments",
            "VENDOR" when Has("hop dong", "sap het han") => "vendor.contracts",
            "VENDOR" when Has("don thue", "don xin thue", "ho so thue") => "vendor.rentals",
            "VENDOR" when Has("ho so cua toi", "ho so kinh doanh cua toi", "dang ky cua toi") => "vendor.registrations",
            "VENDOR" when Has("vi pham cua toi") => "vendor.violations",
            "WARD_AUTHORITY" when tax => "ward.tax",
            "WARD_AUTHORITY" when W("rui ro", "can xem ky", "nen xem ky", "dang ngo", "nghi van", "bat thuong") => "ward.risk_queue",
            "WARD_AUTHORITY" when W("diem nong", "hay vi pham", "vi pham nhieu", "gio cao diem", "khung gio", "nen tuan tra", "tuan tra o dau", "tuan tra khu nao")
                || W("nhieu vi pham") && !W("bao nhieu vi pham") => "ward.hotspots",
            "WARD_AUTHORITY" when W("no phi", "no qua han", "dang no", "ai no", "con no", "no lau", "chua dong phi", "chua nop phi", "cham nop", "cham dong", "qua han nop", "cong no qua han", "ho no") => "ward.debtors",
            "WARD_AUTHORITY" when W("phan anh", "dan bao", "to giac") => "ward.reports",
            "WARD_AUTHORITY" when W("vi pham", "bien ban", "nop phat", "xu phat") => "ward.violations",
            "WARD_AUTHORITY" when W("o trong", "con trong", "o chua thue", "lap day", "ty le thue", "bao nhieu o", "da cho thue", "ty le o") => "ward.dashboard",
            "WARD_AUTHORITY" when Has("bao cao thu", "cong no", "doanh thu", "thu duoc", "da thu", "tien thu", "so thu", "thu phi")
                && (!q.Any(char.IsDigit) || Period(question, new DateOnly(2026, 12, 31)) is not null) => "ward.collection",
            // A named queue wins over the generic "bao nhiêu" overview: "bao nhiêu hồ sơ đang chờ" is the registration queue.
            "WARD_AUTHORITY" when Has("tong quan", "tinh hinh phuong", "thong ke") => "ward.dashboard",
            "WARD_AUTHORITY" when Has("don thue", "don xin thue") && !Has("gia han") => "ward.rentals",
            "WARD_AUTHORITY" when Has("gia han") => "ward.renewals",
            "WARD_AUTHORITY" when Has("ho so", "dang ky") => "ward.registrations",
            "WARD_AUTHORITY" when Has("bao nhieu") => "ward.dashboard",
            "PLATFORM_ADMIN" when tax => "admin.tax_policy",
            "PLATFORM_ADMIN" when W("khieu nai", "hoan tien", "yeu cau hoan") => "admin.complaints",
            "PLATFORM_ADMIN" when W("tai khoan") && W("bao nhieu", "so luong", "thong ke", "bi khoa", "tam khoa", "dang hoat dong", "ngung", "dem", "moi", "vua tao", "dang ky moi") => "admin.accounts",
            "PLATFORM_ADMIN" when Has("kiem duyet", "bi bao cao") || W("noi dung") && W("bao cao") => "admin.reports",
            "PLATFORM_ADMIN" when Has("danh muc") => "admin.categories",
            "CUSTOMER" when q.Trim(' ', '?', '.', '!') is "tim nguoi ban tren ban do" or "xem ban do nguoi ban" or "mo ban do" => "public.vendors",
            _ => null,
        };
        bool Has(params string[] terms) => terms.Any(q.Contains);
        bool W(params string[] terms) => terms.Any(t => padded.Contains(" " + t + " ", StringComparison.Ordinal));
    }
}
