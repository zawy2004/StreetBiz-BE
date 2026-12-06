using System.Globalization;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>
/// Natural one-paragraph summaries of live lookups. Every number and status is copied from the
/// server-built cards (never from a model), so the sentence is as authoritative as the cards.
/// </summary>
public static class ChatbotSummaries
{
    private const string Missing = "Chưa ghi nhận";
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    /// <param name="question">What was asked: picks which fact leads ("bao nhiêu" → the total, "trả trước" → the first item).</param>
    public static string? Lead(IReadOnlyList<ChatbotEvidence> live, string? question = null)
    {
        var asked = ChatbotScope.Pad(question ?? "");
        bool Asks(params string[] terms) => terms.Any(t => asked.Contains(" " + t + " ", StringComparison.Ordinal));
        // A vendor with several active contracts: one live permit check each.
        if (live.Count > 1 && live.All(e => e.Tool == "vendor.permit"))
        {
            string? Field(ChatbotCard c, string label) => c.Fields.FirstOrDefault(f => f.Label == label && f.Value != Missing)?.Value;
            return $"Bạn có **{live.Count} hợp đồng đang hiệu lực**. Giấy phép lúc tra cứu: "
                + string.Join("; ", live.SelectMany(e => e.Cards).Select(c => $"{c.Title.Replace("Giấy phép của ", "")} **{Field(c, "Hiệu lực lúc tra cứu")}**"
                    + (Field(c, "Đến ngày") is { } end ? $" đến {end}" : ""))) + ".";
        }
        if (live.Count != 1) return null;
        var evidence = live[0];
        var cards = evidence.Cards;
        if (cards.Count == 0) return null;
        var first = cards[0];
        string? V(ChatbotCard card, string label) => card.Fields.FirstOrDefault(f => f.Label == label && f.Value != Missing)?.Value;
        string Count(string status, string noun) => $"{cards.Count(c => V(c, "Trạng thái ghi nhận") == status)} {noun}";
        string Statuses() => string.Join(", ", cards.GroupBy(c => V(c, "Trạng thái ghi nhận") ?? "chưa rõ trạng thái")
            .OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key.ToLower(Vi)}"));
        string Bold(string? value) => value is null ? "" : $"**{value}**";
        string Statuses2() => string.Join(", ", cards.GroupBy(c => V(c, "Trạng thái") ?? "chưa rõ trạng thái")
            .OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key.ToLower(Vi)}"));

        int Number(ChatbotCard card, string label) => int.TryParse(V(card, label), out var n) ? n : 0;
        string Item(ChatbotCard c) => $"**{c.Title}** ({V(c, "Số tiền")}" + (V(c, "Tình trạng") is { } state
            ? state.StartsWith("Quá hạn", StringComparison.Ordinal) || V(c, "Hạn") is null ? $", {state.ToLower(Vi)})" : $", hạn {V(c, "Hạn")}, {state.ToLower(Vi)})"
            : ")");

        switch (evidence.Tool)
        {
            case "vendor.finance":
            {
                var head = cards.FirstOrDefault(c => c.Kind == "stat") ?? first;
                var rows = cards.Where(c => c.Kind == "queue_item").ToArray();
                var total = V(head, "Tổng phải trả");
                if (total is null) return null;
                if (Amount(total) == 0 && rows.Length == 0) return "Hiện bạn **không có khoản phí hay tiền phạt nào phải trả**.";
                if (rows.Length == 0 && Amount(V(head, "Chưa đến hạn")) > 0 && Number(head, "Số khoản quá hạn") == 0)
                    return $"Hiện bạn **không có khoản nào quá hạn hay đến hạn trong 30 ngày tới**. Còn {Number(head, "Số kỳ chưa đến hạn")} kỳ phí chưa đến hạn, tổng {Bold(total)}"
                        + (V(head, "Hạn gần nhất") is { } nextDue ? $"; kỳ gần nhất có hạn **{nextDue}**." : ".");
                if (rows.Length == 0)
                {
                    // No itemised rows (an older card, or the list could not be read): say what the summary holds.
                    var overdue = Number(head, "Số khoản quá hạn");
                    return $"Bạn đang cần thanh toán {Bold(total)} (phí {V(head, "Phí phải trả")}, phạt {V(head, "Phạt phải trả")})."
                        + (overdue > 0 ? $" Có **{overdue} khoản quá hạn**." : "")
                        + (V(head, "Hạn gần nhất") is { } due ? $" Hạn gần nhất: **{due}**." : "");
                }
                var dueLate = Amount(V(head, "Đã quá hạn"));
                var coming = Amount(V(head, "Đến hạn trong 30 ngày"));
                var later = Amount(V(head, "Chưa đến hạn"));
                var lateCount = Number(head, "Số khoản quá hạn");
                var comingCount = Number(head, "Số khoản trong 30 ngày");
                var pick = rows.FirstOrDefault();
                var pickWhy = pick is null ? "" : V(pick, "Tình trạng")?.StartsWith("Quá hạn", StringComparison.Ordinal) == true ? " vì đã quá hạn" : " vì có hạn sớm nhất";
                var order = pick is null ? ""
                    : $"Nên trả trước {Item(pick)}{pickWhy}." + (rows.Length > 1 ? $" Tiếp theo là {Item(rows[1])}" + (rows.Length > 2 ? $", rồi {Item(rows[2])}." : ".") : "");
                var window = $"Trong 30 ngày tới (kể cả khoản quá hạn) bạn cần trả **{Money(dueLate + coming)}** cho {lateCount + comingCount} khoản.";
                var rest = later > 0
                    ? $"{Number(head, "Số kỳ chưa đến hạn")} kỳ phí còn lại ({Money(later)}" + (V(head, "Kỳ cuối") is { } last ? $", đến {last}" : "") + ") chưa đến hạn nên chưa cần trả bây giờ. "
                    : "";
                const string rule = "Phí mỗi hợp đồng trả theo thứ tự kỳ cũ trước; tiền phạt nộp vào Kho bạc theo quyết định, nộp chậm mỗi ngày thêm 0,05%.";
                if (Asks("bao nhieu", "tong", "tong cong", "het bao nhieu") && !Asks("truoc", "uu tien", "khoan nao", "phan nao"))
                    return $"Bạn còn phải trả tổng **{total}**, trong đó " + (dueLate > 0 ? $"**{Money(dueLate)} đã quá hạn**" : "không có khoản quá hạn")
                        + (coming > 0 ? $" và **{Money(coming)}** đến hạn trong 30 ngày tới" : "") + (later > 0 ? "; phần còn lại chưa đến hạn." : ".")
                        + (order.Length > 0 ? " " + order : "") + "\n\n" + rest + rule;
                if (Asks("sap den han", "sap toi han", "den han", "toi han") && !Asks("truoc", "uu tien"))
                    return window + (order.Length > 0 ? " " + order : "") + "\n\n" + rest + rule;
                return (order.Length > 0 ? order + " " : "") + window + "\n\n" + rest + rule;
            }
            case "vendor.fees":
            {
                var feeBoard = cards.FirstOrDefault(c => c.Kind == "stat");
                var rows = cards.Where(c => c.Kind == "queue_item").ToArray();
                if (feeBoard is null) break;
                if (rows.Length == 0) return "Bạn **không có kỳ phí nào chưa thanh toán**.";
                var lateRows = Number(feeBoard, "Số kỳ quá hạn");
                return $"Bạn có **{V(feeBoard, "Số kỳ chưa thanh toán")} kỳ phí chưa thanh toán**, tổng {Bold(V(feeBoard, "Tổng chưa thanh toán"))}"
                    + (lateRows > 0 ? $", trong đó **{lateRows} kỳ đã quá hạn** ({V(feeBoard, "Quá hạn")})." : ".")
                    + $" Kỳ cần trả trước: {Item(rows[0])}.";
            }
            case "vendor.tax":
            {
                var revenue = cards.FirstOrDefault(c => c.Title.StartsWith("Doanh thu năm", StringComparison.Ordinal));
                if (revenue is null) return null;
                var estimate = cards.FirstOrDefault(c => c.Title == "Thuế ước tính đến nay");
                var deadline = cards.FirstOrDefault(c => c.Kind == "queue_item" && V(c, "Việc") is not null);
                var over = revenue.Badges?.Contains("Vượt ngưỡng") == true;
                var year = revenue.Title.Replace("Doanh thu năm ", "", StringComparison.Ordinal);
                var limit = V(revenue, "Ngưỡng không chịu thuế")?.Replace("/năm", "", StringComparison.Ordinal);
                var group = V(revenue, "Nhóm")?.Split(':')[0].ToLower(Vi);
                // "Có/Chưa" only answers a yes/no question ("có phải nộp thuế không?"), never "phải đóng bao nhiêu?".
                var yesNo = Asks("khong", "chua") && !Asks("bao nhieu", "nhu nao", "the nao", "muc nao")
                    && Asks("co phai", "phai nop", "phai dong", "co bi", "chiu thue", "vuot nguong", "nop thue", "dong thue");
                var yes = yesNo ? over ? "**Có.** " : "**Chưa.** " : "";
                var text = over
                    ? $"{yes}Năm {year}, doanh thu của bạn đến nay là **{V(revenue, "Doanh thu đến nay")}**, **vượt ngưỡng {limit}** ({V(revenue, "So với ngưỡng")}), nên thuộc **{group}** và phải nộp thuế GTGT, TNCN."
                    : $"{yes}Năm {year}, doanh thu của bạn đến nay là **{V(revenue, "Doanh thu đến nay")}**, **chưa vượt ngưỡng {limit}** ({V(revenue, "So với ngưỡng")}), nên **chưa phải nộp thuế GTGT, TNCN**; còn {V(revenue, "Còn đến ngưỡng")} nữa mới chạm ngưỡng."
                        + (V(revenue, "Dự báo chạm ngưỡng") is { } cross ? $" Theo tốc độ hiện tại, doanh thu có thể chạm ngưỡng vào khoảng **{cross}**." : "");
                if (over && estimate is not null)
                    text += $" Với ngành {V(estimate, "Ngành")?.Split('(')[0].Trim().ToLower(Vi)} ({V(estimate, "Tỷ lệ theo ngành")?.Replace(" · ", ", ", StringComparison.Ordinal)}), thuế ước tính đến nay khoảng **{V(estimate, "Tổng thuế ước tính")}**"
                        + $" (GTGT {V(estimate, "Thuế GTGT")} + TNCN {V(estimate, "Thuế TNCN")}"
                        + (V(estimate, "Phần doanh thu tính TNCN") is not null ? " tính trên phần vượt ngưỡng" : "") + ").";
                if (deadline is not null)
                    text += V(deadline, "Tình trạng") is { } state && state.StartsWith("Quá hạn", StringComparison.Ordinal)
                        ? $" Việc gấp: **{deadline.Title}** (hạn {V(deadline, "Hạn")}) đang {state.ToLower(Vi)} và chưa được xác nhận đã nộp trên StreetBiz."
                        : $" Hạn tiếp theo: **{deadline.Title}**, {V(deadline, "Hạn")} ({V(deadline, "Tình trạng")?.ToLower(Vi)}).";
                return text + "\n\nSố liệu để tham khảo, tính theo doanh thu StreetBiz ghi nhận và bạn tự ghi. StreetBiz không khai, không nộp thuế thay bạn; khai báo trên cổng của cơ quan thuế.";
            }
            case "vendor.permit":
                return $"Giấy phép của {first.Title.Replace("Giấy phép của ", "")} đang {Bold(V(first, "Hiệu lực lúc tra cứu"))} lúc tra cứu"
                    + (V(first, "Đến ngày") is { } until ? $", hợp đồng đến ngày {until}." : ".");
            case "vendor.contract":
                return $"{first.Title} (ô {V(first, "Ô")}) đang {Bold(V(first, "Trạng thái"))}, từ {V(first, "Bắt đầu")} đến {V(first, "Kết thúc")}.";
            case "vendor.contracts":
                var active = cards.Where(c => V(c, "Trạng thái ghi nhận") == "Đang hiệu lực").ToArray();
                var soonest = active.Select(c => (Card: c, End: Date(V(c, "Ngày kết thúc")))).Where(x => x.End is not null)
                    .OrderBy(x => x.End).FirstOrDefault();
                return $"Bạn có **{cards.Count} hợp đồng**, trong đó {active.Length} đang hiệu lực."
                    + (soonest.Card is { } c1 ? $" Hợp đồng sắp hết hạn nhất là ô **{V(c1, "Thông tin")}**, kết thúc ngày **{soonest.End:dd/MM/yyyy}**." : "")
                    // "Gia hạn thế nào": the steps as well as the dates.
                    + (Asks("gia han") && Asks("the nao", "ra sao", "thu tuc", "can gi", "bang cach nao", "o dau")
                        ? "\n\nĐể gia hạn: mở **Hợp đồng**, chọn hợp đồng cần gia hạn và gửi **đề nghị gia hạn**; cán bộ phường xét duyệt và bạn theo dõi kết quả ngay trên hợp đồng. Các khoản phí quá hạn của hợp đồng cần được thanh toán trước khi gửi đề nghị."
                        : "");
            case "vendor.registrations":
                var revise = cards.FirstOrDefault(c => V(c, "Trạng thái ghi nhận") == "Cần bổ sung");
                var draft = cards.FirstOrDefault(c => V(c, "Trạng thái ghi nhận") == "Bản nháp");
                return $"Bạn có **{cards.Count} hồ sơ kinh doanh**: {Statuses()}."
                    + (revise is not null ? $" Việc cần làm trước: **{revise.Title} cần bổ sung**, mở hồ sơ để xem cán bộ yêu cầu gì." : "")
                    + (revise is null && draft is not null ? $" {draft.Title} vẫn là bản nháp, chưa được gửi tới phường." : "");
            case "vendor.registration":
                return $"{first.Title} đang {Bold(V(first, "Trạng thái"))}." + (V(first, "Lý do đã ghi nhận") is { } why ? $" Ghi chú của cán bộ: {why}" : "");
            case "vendor.rentals":
                return $"Bạn có **{cards.Count} đơn thuê ô**: {Statuses()}.";
            case "vendor.rental":
                return $"{first.Title} đang {Bold(V(first, "Trạng thái"))}." + (V(first, "Lý do") is { } reason ? $" Lý do đã ghi nhận: {reason}" : "");
            case "vendor.penalties":
            {
                // What is still owed comes first; paid and waived fines are history, never added into the amount owed.
                decimal Sum(IEnumerable<ChatbotCard> some) => some.Sum(c => Amount(V(c, "Số tiền")));
                // Only UNPAID is payable (PenaltyStatuses.IsPayable); PAID, WAIVED and CANCELLED are closed.
                var owing = cards.Where(c => V(c, "Trạng thái ghi nhận") == "Chưa thanh toán").ToArray();
                var paid = cards.Where(c => V(c, "Trạng thái ghi nhận") == "Đã thanh toán").ToArray();
                var waived = cards.Where(c => V(c, "Trạng thái ghi nhận") == "Được miễn").ToArray();
                var cancelled = cards.Where(c => V(c, "Trạng thái ghi nhận") == "Đã hủy").ToArray();
                var history = string.Join(", ", new[]
                {
                    paid.Length > 0 ? $"{paid.Length} khoản đã nộp ({Money(Sum(paid))})" : null,
                    waived.Length > 0 ? $"{waived.Length} khoản được miễn ({Money(Sum(waived))})" : null,
                    cancelled.Length > 0 ? $"{cancelled.Length} khoản đã hủy" : null,
                }.Where(s => s is not null));
                var head = owing.Length == 0
                    ? "Hiện bạn **không còn khoản phạt nào phải nộp**."
                    : $"Bạn còn **{owing.Length} khoản phạt chưa nộp**, tổng {Bold(Money(Sum(owing)))}: "
                        + string.Join("; ", owing.Select(c => $"{V(c, "Thông tin")} ({V(c, "Số tiền")})")) + ".";
                return head + (history.Length > 0 ? $" Đã xử lý xong: {history}." : "")
                    + (owing.Length > 0 ? " Tiền phạt nộp vào tài khoản Kho bạc ghi trong quyết định (StreetBiz không thu hộ); nộp chậm mỗi ngày thêm 0,05%." : "");
            }
            case "vendor.invoices":
                return $"Bạn có **{cards.Count} hóa đơn** đã phát hành, tổng {Bold(Money(cards.Sum(c => Amount(V(c, "Số tiền")))))}.";
            case "vendor.payments":
                return $"Có **{cards.Count} giao dịch** được hệ thống ghi nhận: {Statuses()}.";
            case "vendor.violations":
                return $"Có **{cards.Count} vi phạm** đã được ghi nhận đối với bạn. Mở từng mục để xem chi tiết và quyền giải trình.";
            case "ward.dashboard":
                if (Asks("o trong", "con trong", "o chua thue", "lap day", "bao nhieu o", "chua cho thue"))
                    return $"Phường còn **{V(first, "Ô chưa cho thuê")} ô chưa cho thuê** trên tổng {V(first, "Tổng ô")} ô (đang cho thuê {V(first, "Ô đang thuê")}, lấp đầy {V(first, "Tỷ lệ lấp đầy")})."
                        + " Mở **Ô vỉa hè** để xem vị trí từng ô trên bản đồ.";
                if (Asks("vi pham") && V(first, "Vi phạm chưa xử lý xong") is { } open)
                    return $"Phường đang có **{open} vi phạm chưa xử lý xong** (chờ quyết định xử phạt hoặc chưa nộp phạt).";
                return $"Phường đang có **{V(first, "Ô đang thuê")}/{V(first, "Tổng ô")} ô** được thuê, **{V(first, "Hồ sơ chờ")} hồ sơ** và **{V(first, "Đơn thuê chờ")} đơn thuê** đang chờ xử lý."
                    + $" Đã thu {V(first, "Đã thu")}; công nợ {V(first, "Công nợ")}.";
            case "ward.collection":
                return $"Từ {V(first, "Từ ngày")} đến {V(first, "Đến ngày")}, phường đã thu {Bold(V(first, "Phí đã thu"))} tiền phí và {Bold(V(first, "Phạt đã thu"))} tiền phạt;"
                    + $" còn {V(first, "Phí chờ thu")} chờ thu và {V(first, "Phí quá hạn")} quá hạn.";
            case "ward.slot_permit":
                return $"{first.Title} đang {Bold(V(first, "Hiệu lực lúc tra cứu"))} lúc tra cứu"
                    + (V(first, "Người bán") is { } vendor ? $", người bán: {vendor}" : "")
                    + (V(first, "Đến ngày") is { } end ? $", hợp đồng đến ngày {end}" : "") + ".";
            case "ward.violations":
            {
                var fines = cards.Sum(c => Amount(V(c, "Tiền phạt")));
                var oldest = cards[0];
                // The stage comes from a filtered list's own title; the unfiltered list's title is the tool description,
                // which names every stage and must not be read as one.
                var stage = evidence.Source.Title.StartsWith("Vi phạm trong phường đã có quyết định nhưng chưa nộp phạt", StringComparison.Ordinal) ? "chưa nộp phạt"
                    : evidence.Source.Title.StartsWith("Vi phạm trong phường đang chờ quyết định", StringComparison.Ordinal) ? "đang chờ quyết định xử phạt" : null;
                var head = stage is null
                    ? $"Có **{cards.Count} vi phạm** gần đây trong phường: {string.Join(", ", cards.GroupBy(c => V(c, "Trạng thái") ?? "chưa rõ").Select(g => $"{g.Count()} {g.Key.ToLower(Vi)}"))}."
                    : $"Có **{cards.Count} vi phạm {stage}**" + (fines > 0 ? $", tổng tiền phạt **{Money(fines)}**." : ".");
                return head + $" Ghi nhận lâu nhất: **{oldest.Title}** — {V(oldest, "Vi phạm")?.ToLower(Vi)}, ngày {V(oldest, "Ngày ghi nhận")?[6..]}"
                    + (V(oldest, "Tiền phạt") is { } fine ? $", {fine}." : ".");
            }
            case "ward.registrations" or "ward.rentals" or "ward.renewals":
            {
                var noun = evidence.Tool switch { "ward.registrations" => "hồ sơ", "ward.rentals" => "đơn thuê", _ => "đề nghị gia hạn" };
                var pendingRows = cards.Where(c => c.Metric is not null).ToArray();
                var groups = string.Join(", ", cards.GroupBy(c => V(c, "Trạng thái") ?? "chưa rõ").Select(g => $"{g.Count()} {g.Key.ToLower(Vi)}"));
                var head = pendingRows.Length > 0
                    ? $"Có **{pendingRows.Length} {noun} đang chờ xử lý** trong phường."
                    : $"Trang này có **{cards.Count} {noun}** trong phường: {groups}.";
                if (pendingRows.FirstOrDefault() is not { } oldestRow) return head;
                return head + evidence.Tool switch
                {
                    "ward.renewals" => $" Gấp nhất: **{oldestRow.Title}** ({V(oldestRow, "Người bán")}), hợp đồng hết hạn **{V(oldestRow, "Hợp đồng hiện hết hạn")}**"
                        + (V(oldestRow, "Số vi phạm đã ghi") is { } count && count != "0" ? $", đã có {count} vi phạm." : "."),
                    "ward.rentals" => $" Chờ lâu nhất: **{oldestRow.Title}** của {V(oldestRow, "Người bán")}, gửi {V(oldestRow, "Gửi lúc")?[6..]}, đã chờ **{V(oldestRow, "Đã chờ")}**.",
                    _ => $" Chờ lâu nhất: **{oldestRow.Title}**, gửi {V(oldestRow, "Gửi lúc")?[6..]}, đã chờ **{V(oldestRow, "Đã chờ")}**.",
                };
            }
            case "ward.tax":
            {
                var over = cards.FirstOrDefault(c => c.Title == "Hộ vượt ngưỡng");
                if (over is null) return null;
                var near = cards.FirstOrDefault(c => c.Title == "Hộ gần ngưỡng");
                var notice = cards.FirstOrDefault(c => c.Title == "Chưa thông báo doanh thu");
                var rows = cards.Where(c => c.Kind == "queue_item").ToArray();
                return $"Năm {V(over, "Năm")}, phường có **{V(over, "Số hộ kinh doanh")} hộ kinh doanh**; **{V(over, "Vượt ngưỡng")} hộ vượt ngưỡng {V(over, "Ngưỡng")?.Replace("/năm", "", StringComparison.Ordinal)}**"
                    + (near is not null ? $" và {V(near, "Gần ngưỡng")} hộ gần ngưỡng." : ".")
                    + (rows.Length > 0 ? " Trong các hộ đồng ý chia sẻ doanh thu: " + string.Join(", ", rows.Take(3).Select(r => $"**{r.Title}** ({V(r, "Doanh thu năm (hộ đồng ý chia sẻ)")}, {V(r, "So với ngưỡng")} ngưỡng)")) + "." : "")
                    + (notice is not null && V(notice, "Chưa thông báo") is { } missing && missing != "0" ? $" Còn {missing} hộ chưa thông báo doanh thu (hạn {V(notice, "Hạn thông báo")})." : "")
                    + "\n\nHộ không đồng ý chia sẻ thì chỉ được tính vào số đếm, không hiện doanh thu. Phường không thu thuế; số liệu để tham khảo và nhắc hộ kê khai.";
            }
            case "admin.tax_policy":
            {
                var policy = cards.FirstOrDefault(c => c.Kind == "stat");
                if (policy is null) return null;
                var rates = cards.Where(c => c.Kind == "queue_item").Select(c => $"{c.Title.Split('(')[0].Trim()} {V(c, "Thuế GTGT")} + {V(c, "Thuế TNCN")}");
                return $"Năm {V(policy, "Năm áp dụng")} đang áp dụng **chính sách thuế phiên bản {V(policy, "Phiên bản")}**: ngưỡng không chịu thuế **{V(policy, "Ngưỡng không chịu thuế")}**;"
                    + $" nhóm 2 {V(policy, "Nhóm 2")}, nhóm 3 {V(policy, "Nhóm 3")}. Tỷ lệ GTGT + TNCN trên doanh thu theo ngành: {string.Join("; ", rates)}."
                    + $" Hạn thông báo doanh thu: {V(policy, "Hạn thông báo doanh thu")}.\n\nCăn cứ: {V(policy, "Căn cứ")}";
            }
            case "customer.spending":
            {
                var spend = cards.FirstOrDefault(c => c.Kind == "stat");
                if (spend is null) return null;
                var period = V(spend, "Kỳ");
                var count = Number(spend, "Số đơn đã thanh toán");
                if (count == 0) return $"{period}: bạn **chưa có đơn nào đã thanh toán**, nên chưa chi khoản nào qua StreetBiz.";
                var refunded = Amount(V(spend, "Đã được hoàn"));
                return $"{period}: bạn đã chi **{V(spend, "Đã chi")}** cho **{count} đơn** đã thanh toán"
                    + (refunded > 0 ? $" (đã trừ {Money(refunded)} được hoàn)" : "") + "."
                    + (V(spend, "Quầy chi nhiều nhất") is { } topStore ? $" Chi nhiều nhất ở **{topStore}**." : "");
            }
            case "public.store":
            {
                var stall = cards.FirstOrDefault(c => c.Kind == "stall");
                if (stall is null) return null;
                var dishes = cards.Where(c => c.Kind == "dish").ToArray();
                var where = string.Join(", ", new[] { V(stall, "Ô") is { } slot ? "ô " + slot : null, V(stall, "Địa chỉ") }.OfType<string>());
                var openText = V(stall, "Giờ mở cửa") == "Đang mở" ? "đang mở cửa" : "hiện ngoài giờ mở cửa";
                var hours = V(stall, "Giờ hôm nay") is { } h ? $" (hôm nay {h})" : "";
                var permit = V(stall, "Giấy phép (tra cứu trực tiếp)");
                var valid = permit is not null && !permit.StartsWith("Không", StringComparison.Ordinal);
                if (evidence.Source.Title.Contains("giấy phép", StringComparison.Ordinal))
                    return valid
                        ? $"Quầy **{stall.Title}**" + (where.Length > 0 ? $" ({where})" : "") + $" có giấy phép **{permit!.ToLower(Vi)}** theo tra cứu trực tiếp lúc này. Khi đến quầy, bạn quét mã QR trên giấy phép để đối chiếu tại chỗ."
                        : $"Hệ thống **không thấy giấy phép đang hiệu lực được công khai** của quầy **{stall.Title}** lúc tra cứu. Bạn có thể quét mã QR trên giấy phép tại quầy để kiểm tra; nếu quầy không treo giấy phép, hãy gửi phản ánh ở trang quầy.";
                if (evidence.Source.Title.Contains("giờ mở cửa", StringComparison.Ordinal))
                    return $"Quầy **{stall.Title}** {openText}{hours}." + (where.Length > 0 ? $" Địa chỉ: {where}." : "");
                if (dishes.Length == 0)
                    return $"Quầy **{stall.Title}** hiện **chưa có món nào đang bán** trên bảng giá; quầy {openText}{hours}.";
                string Price(ChatbotCard d) => d.Price is { } p ? $"{p.AmountVnd.ToString("N0", Vi)}đ/{p.Unit}" : V(d, "Giá niêm yết") ?? "";
                return $"Quầy **{stall.Title}** đang niêm yết **{dishes.Length} món**, giá từ {V(stall, "Giá từ")}: "
                    + string.Join(", ", dishes.Take(5).Select(d => $"{d.Title} ({Price(d)})")) + (dishes.Length > 5 ? "…" : "") + $". Quầy {openText}{hours}."
                    + "\n\nGiá theo bảng niêm yết lúc tra cứu; chưa xác nhận quầy còn món hôm nay.";
            }
            case "customer.orders":
                var activeOrders = cards.Where(c => V(c, "Trạng thái") is "Mới đặt" or "Quầy đã nhận" or "Đang chuẩn bị" or "Sẵn sàng để lấy" or "Chờ thanh toán").ToArray();
                var ready = cards.FirstOrDefault(c => V(c, "Trạng thái") == "Sẵn sàng để lấy");
                var waitingPay = cards.FirstOrDefault(c => V(c, "Trạng thái") == "Chờ thanh toán");
                return $"Bạn có **{cards.Count} đơn gần đây**, {activeOrders.Length} đơn đang xử lý."
                    + (ready is not null ? $" **{ready.Title}** tại {V(ready, "Quầy")} đã **sẵn sàng để lấy**: mở đơn để lấy mã nhận món." : "")
                    + (waitingPay is not null ? $" **{waitingPay.Title}** đang **chờ thanh toán**." : "")
                    + (ready is null && waitingPay is null && activeOrders.FirstOrDefault() is { } inProgress
                        ? $" **{inProgress.Title}** tại {V(inProgress, "Quầy")} đang ở bước **{V(inProgress, "Trạng thái")?.ToLower(Vi)}**." : "")
                    + (activeOrders.Length == 0 ? $" Đơn mới nhất: **{first.Title}** ({V(first, "Trạng thái")?.ToLower(Vi)})." : "");
            case "account.next_steps":
                var urgent = cards.Count(c => V(c, "Mức độ") == "Cần làm sớm");
                return $"Có **{cards.Count} việc** bạn nên chú ý" + (urgent > 0 ? $", trong đó **{urgent} việc cần làm sớm**" : "") + ":\n\n"
                    + string.Join("\n", cards.Select(c => $"- **{c.Title}** — {V(c, "Chi tiết")}"));
            case "public.vendors":
                var fixedCount = cards.Count(c => V(c, "Loại") == "Cửa hàng cố định");
                return $"Bản đồ đang hiển thị **{cards.Count} người bán** đang hoạt động ({fixedCount} cửa hàng cố định, {cards.Count - fixedCount} lưu động)."
                    + (cards.Count >= 20 ? " Đây là 20 người bán đầu tiên; mở Bản đồ người bán để xem đầy đủ và lọc theo khu vực." : "");
            case "admin.categories":
                return $"Nền tảng có **{cards.Count} danh mục**: {string.Join(", ", cards.Select(c => V(c, "Thông tin")).Where(n => n is not null))}.";
            case "vendor.orders":
                var placed = cards.Count(c => V(c, "Trạng thái") == "Mới đặt");
                var readyCount = cards.Count(c => V(c, "Trạng thái") == "Sẵn sàng để lấy");
                return $"Gian hàng đang có **{cards.Count} đơn cần xử lý**: {Statuses2()}."
                    + (placed > 0 ? $" Có **{placed} đơn mới** chờ bạn nhận hoặc từ chối ở Bảng đơn hàng." : "")
                    + (readyCount > 0 ? $" {readyCount} đơn đã sẵn sàng: quét mã nhận món khi khách đến." : "");
            case "vendor.sales":
                string Line(ChatbotCard c) => $"{V(c, "Kỳ")}: {Bold(V(c, "Thực nhận"))} từ {V(c, "Đơn hoàn tất")} đơn";
                return "Doanh số gian hàng (đơn đã hoàn tất, sau hoàn tiền) — " + string.Join("; ", cards.Select(Line)) + ".";
            case "customer.reports":
                var waiting = cards.Count(c => V(c, "Trạng thái") == "Chờ xử lý");
                var late = cards.Count(c => c.Badges?.Contains("Quá hạn xử lý") == true);
                return $"Bạn đã gửi **{cards.Count} phản ánh** gần đây; {waiting} đang chờ phường xử lý"
                    + (late > 0 ? $", trong đó **{late} đã quá hạn xử lý**." : ".")
                    + (cards.FirstOrDefault(c => V(c, "Kết quả") is not null) is { } closed ? $" Gần nhất có kết quả: {closed.Title} — {V(closed, "Kết quả")?.ToLower(Vi)}." : "");
            case "vendor.menu":
                var board = cards.FirstOrDefault(c => c.Kind == "stat");
                if (board is null) return null;
                int N(string label) => int.TryParse(V(board, label), out var n) ? n : 0;
                var todo = new[] { (N("Chưa đủ hồ sơ ATTP"), "chưa đủ hồ sơ ATTP (chưa được bán)"), (N("Chưa có ảnh"), "chưa có ảnh"), (N("Hết món"), "đang báo hết món"), (N("Đang ẩn"), "đang ẩn") }
                    .Where(x => x.Item1 > 0).Select(x => $"**{x.Item1} món** {x.Item2}").ToArray();
                return $"Bảng giá của bạn có **{N("Tổng món")} món**, {N("Đang bán")} món đang bán."
                    + (todo.Length > 0 ? " Cần xem: " + string.Join(", ", todo) + "." : " Không có món nào cần bổ sung.");
            case "admin.complaints":
            {
                // The tool lists new ones first, oldest first: the first card is the one to open first.
                var fresh = cards.Count(c => V(c, "Trạng thái") == "Mới, chưa xem");
                var firstComplaint = cards[0];
                return $"Có **{cards.Count} khiếu nại đơn hàng** đang chờ quản trị nền tảng: {fresh} mới, {cards.Count - fresh} đang xem xét."
                    + (cards.Count(c => V(c, "Loại") == "Yêu cầu hoàn tiền") is > 0 and var refunds ? $" {refunds} yêu cầu hoàn tiền." : "")
                    + $" Nên xem trước: **{firstComplaint.Title}** — {V(firstComplaint, "Loại")?.ToLower(Vi)} đơn {V(firstComplaint, "Đơn")} tại {V(firstComplaint, "Quầy")}"
                    + (V(firstComplaint, "Đề nghị hoàn") is { } refund ? $", đề nghị hoàn {refund}" : "") + (V(firstComplaint, "Gửi lúc") is { } sentAt ? $", gửi {sentAt}." : ".");
            }
            case "ward.debtors":
                var overview = cards.FirstOrDefault(c => c.Kind == "stat");
                if (overview is null) return null;
                var longest = cards.FirstOrDefault(c => c.Kind == "queue_item");
                return $"Phường có **{V(overview, "Số hợp đồng nợ quá hạn")} hợp đồng** nợ phí quá hạn, tổng {Bold(V(overview, "Tổng nợ quá hạn"))}."
                    + (longest is not null ? $" Lâu nhất: **{longest.Title}** (ô {V(longest, "Ô")}), quá hạn {V(longest, "Quá hạn")}." : "");
            case "ward.reports":
            {
                var lateReports = cards.Where(c => V(c, "Trạng thái") == "Quá hạn xử lý").ToArray();
                string Report(ChatbotCard c) => $"**{c.Title}**" + (V(c, "Quầy") is { } stall ? $" về {stall}" : "") + (V(c, "Ô") is { } slot ? $" (ô {slot})" : "")
                    + (V(c, "Loại") is { } kind ? $" — {kind.ToLower(Vi)}" : "");
                var named = lateReports.Length > 0
                    ? " Quá hạn: " + string.Join("; ", lateReports.Take(3).Select(c => Report(c) + (V(c, "Hạn xử lý") is { } due ? $", hạn {due}" : ""))) + "."
                    : $" Cần xem trước: {Report(cards[0])}" + (V(cards[0], "Gửi lúc") is { } sent ? $", gửi {sent}." : ".");
                return $"Có **{cards.Count} phản ánh của người dân** đang chờ xử lý"
                    + (lateReports.Length > 0 ? $", trong đó **{lateReports.Length} đã quá hạn**." : ".")
                    + named + " Mở từng phản ánh để xem chứng cứ trước khi kết luận.";
            }
            case "ward.hotspots":
                return $"Khu hay có vi phạm nhất là **{first.Title}** với {V(first, "Vi phạm đã ghi nhận")} vi phạm đã ghi nhận, nhiều nhất khung **{V(first, "Khung giờ nhiều nhất")}** ({V(first, "Ngày nhiều nhất")?.ToLower(Vi)})."
                    + (cards.Count > 1 ? $" Tiếp theo: {string.Join(", ", cards.Skip(1).Take(2).Select(c => $"{c.Title} ({V(c, "Vi phạm đã ghi nhận")})"))}." : "")
                    + " Giờ theo giờ Việt Nam.";
            case "ward.risk_queue":
                var flagged = cards.Where(c => c.Kind == "queue_item").ToArray();
                return $"[AI] Có **{flagged.Length} hồ sơ** đang chờ duyệt được quy tắc đánh dấu nên xem kỹ"
                    + (flagged.FirstOrDefault() is { } top ? $", điểm cao nhất là {top.Title.Replace("[AI] ", "")} ({V(top, "Điểm cần xem kỹ")} điểm)" : "")
                    + ". Đây chỉ là gợi ý tham khảo; bạn đối chiếu hồ sơ gốc và tự quyết định.";
            case "admin.accounts":
                int Accounts(string role, string status) => cards.Where(c => V(c, "Vai") == role && V(c, "Trạng thái") == status)
                    .Select(c => int.TryParse(V(c, "Số tài khoản"), out var n) ? n : 0).FirstOrDefault();
                var focus = Asks("bi khoa", "tam khoa", "khoa") ? "Tạm khóa" : Asks("ngung", "ngung hoat dong", "vo hieu") ? "Ngừng hoạt động"
                    : Asks("dang hoat dong", "hoat dong") ? "Đang hoạt động" : null;
                if (focus is not null)
                {
                    var buyers = Accounts("Người mua", focus);
                    var vendors = Accounts("Hộ kinh doanh", focus);
                    return $"Có **{buyers + vendors} tài khoản {focus.ToLower(Vi)}**: {buyers} người mua và {vendors} hộ kinh doanh."
                        + " Mở **Tài khoản** và lọc theo trạng thái để xem từng tài khoản và lý do.";
                }
                return $"Người mua: **{Accounts("Người mua", "Đang hoạt động")}** đang hoạt động, {Accounts("Người mua", "Tạm khóa")} tạm khóa, {Accounts("Người mua", "Ngừng hoạt động")} ngừng."
                    + $" Hộ kinh doanh: **{Accounts("Hộ kinh doanh", "Đang hoạt động")}** đang hoạt động, {Accounts("Hộ kinh doanh", "Tạm khóa")} tạm khóa, {Accounts("Hộ kinh doanh", "Ngừng hoạt động")} ngừng.";
            case "admin.reports":
            {
                // "Đang chờ" is the count that needs a decision; closed reports are only context.
                var waitingReports = cards.Where(c => V(c, "Trạng thái") is "Chờ xử lý" or "Đang xem xét" or "Đang mở").ToArray();
                string Kinds(IEnumerable<ChatbotCard> some) => string.Join(", ", some.GroupBy(c => V(c, "Loại") ?? "chưa rõ").Select(g => $"{g.Count()} {g.Key.ToLower(Vi)}"));
                return waitingReports.Length == 0
                    ? $"Không có nội dung bị báo cáo nào đang chờ xử lý (trong {cards.Count} báo cáo gần nhất)."
                    : $"Có **{waitingReports.Length} nội dung bị báo cáo đang chờ xử lý** ({Kinds(waitingReports)}), trong {cards.Count} báo cáo gần nhất."
                        + $" Đang chờ: {string.Join(", ", waitingReports.Take(3).Select(c => $"**{c.Title}**"))}" + (waitingReports.Length > 3 ? "…" : ".");
            }
        }
        return null;
    }

    /// <summary>
    /// What to do next, read from this turn's own records: the queue in the order to work it, the slot that
    /// fits best, the contract about to end, the overdue amount and where to chase it. One sentence, or
    /// null when the answer already says it (the payment order, the file needing revision) or nothing stands out.
    /// Like <see cref="Lead"/>, every name and figure is copied from the cards.
    /// </summary>
    public static string? NextStep(IReadOnlyList<ChatbotEvidence> live, DateOnly today)
    {
        if (live.Count != 1) return null;
        var evidence = live[0];
        var cards = evidence.Cards;
        string? V(ChatbotCard card, string label) => card.Fields.FirstOrDefault(f => f.Label == label && f.Value != Missing)?.Value;
        int Count(ChatbotCard card, string label) => int.TryParse(V(card, label), out var n) ? n : 0;
        if (cards.Count == 0) return null;
        switch (evidence.Tool)
        {
            case "ward.registrations" or "ward.rentals" or "ward.renewals":
            {
                var queue = cards.Where(c => c.Metric is not null).ToArray();
                if (queue.Length == 0) return null;
                string Waited(ChatbotCard c) => V(c, "Đã chờ") is { } waited ? $"**{c.Title}** ({waited})" : $"**{c.Title}**";
                return queue.Length == 1
                    ? $"Mở **{queue[0].Title}** trong **Hộp duyệt**, đối chiếu hồ sơ gốc và giấy tờ đính kèm rồi quyết định."
                    : $"Xử lý theo thứ tự chờ lâu nhất: {string.Join(" → ", queue.Take(3).Select(Waited))}{(queue.Length > 3 ? " → …" : "")}."
                        + " Trước khi quyết định, đối chiếu hồ sơ gốc trong **Hộp duyệt**.";
            }
            case "ward.collection":
            {
                var overdue = Amount(V(cards[0], "Phí quá hạn"));
                return overdue > 0
                    ? $"Còn **{Money(overdue)}** phí quá hạn; mở **Danh sách nợ phí** để thấy hộ nào nợ lâu nhất và nhắc trước."
                    : null;
            }
            case "ward.dashboard":
            {
                var board = cards[0];
                var files = Count(board, "Hồ sơ chờ");
                var rentals = Count(board, "Đơn thuê chờ");
                if (files + rentals > 0)
                    return $"Nên giải quyết hàng chờ trong **Hộp duyệt** trước ({string.Join(", ", new[] { files > 0 ? $"{files} hồ sơ" : null, rentals > 0 ? $"{rentals} đơn thuê" : null }.OfType<string>())}), vì người bán chưa thể kinh doanh hoặc thuê ô khi chưa có kết quả.";
                return Amount(V(board, "Công nợ")) > 0 ? "Hàng chờ đã trống; có thể chuyển sang **Danh sách nợ phí** để nhắc các hộ còn nợ." : null;
            }
            case "vendor.available_slots":
            {
                decimal Price(ChatbotCard c) => Amount(V(c, "Giá/tháng") ?? V(c, "Giá/ngày"));
                var both = cards.Where(c => V(c, "Có điện") == "Có" && V(c, "Có nước") == "Có").ToArray();
                var pick = (both.Length > 0 ? both : cards).OrderBy(Price).First();
                var price = V(pick, "Giá/tháng") is { } month ? $"{month}/tháng" : V(pick, "Giá/ngày") is { } day ? $"{day}/ngày" : null;
                var code = pick.Title.Split('·')[0].Trim();
                return $"{(cards.Count > 1 ? $"Đáng xem trước là **{code}**" : $"**{code}** là lựa chọn hiện có")}"
                    + (price is not null ? $" ({price}" + (both.Contains(pick) ? ", có đủ điện và nước)" : ")") : "")
                    + ". Muốn thuê thì mở ô trên **Bản đồ ô thuê** và gửi đơn thuê; đơn thuê cần hồ sơ kinh doanh đã được duyệt.";
            }
            case "vendor.contracts":
            {
                var ending = cards.Where(c => V(c, "Trạng thái ghi nhận") == "Đang hiệu lực")
                    .Select(c => (Card: c, End: Date(V(c, "Ngày kết thúc")))).Where(x => x.End is { } end && end >= today)
                    .OrderBy(x => x.End).FirstOrDefault();
                if (ending.Card is null) return null;
                var days = ending.End!.Value.DayNumber - today.DayNumber;
                return days <= 45
                    ? $"Hợp đồng ô **{V(ending.Card, "Thông tin")}** còn **{days} ngày** là hết hạn; nếu muốn bán tiếp, gửi đề nghị gia hạn sớm trong **Hợp đồng** (thanh toán hết phí quá hạn trước)."
                    : null;
            }
            case "vendor.menu":
            {
                var board = cards.FirstOrDefault(c => c.Kind == "stat");
                if (board is null) return null;
                var attp = Count(board, "Chưa đủ hồ sơ ATTP");
                var photos = Count(board, "Chưa có ảnh");
                return attp > 0 ? $"Bổ sung hồ sơ ở mục **An toàn thực phẩm** để {attp} món chưa đủ hồ sơ được mở bán."
                    : photos > 0 ? $"Thêm ảnh cho {photos} món còn thiếu: món có ảnh dễ được khách chọn hơn trên bản đồ." : null;
            }
            case "ward.violations":
                return "Mở biên bản lâu nhất trước để xem chứng cứ và quyết định bước xử lý tiếp theo; trợ lý không kết luận vi phạm thay cán bộ.";
        }
        return null;
    }

    /// <summary>Parses the "1.234.000 VND" strings the cards carry.</summary>
    public static decimal Amount(string? value) =>
        value is null ? 0 : decimal.TryParse(new string(value.Where(char.IsDigit).ToArray()), out var amount) ? amount : 0;

    private static string Money(decimal amount) => amount.ToString("N0", Vi) + " VND";

    private static DateOnly? Date(string? value) =>
        DateOnly.TryParseExact(value, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
}
