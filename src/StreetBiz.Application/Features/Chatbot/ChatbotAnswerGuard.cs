using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StreetBiz.Application.Features.Chatbot;

/// <summary>The analysis answer after the check: the text to show, or null and why it was refused.</summary>
public sealed record ChatbotAnswerCheck(string? Text, string Outcome, string? Detail = null)
{
    public bool Passed => Text is not null;
}

/// <summary>
/// The grounding check for an AI-written analysis answer. Every figure in it (money, count, percent,
/// date, slot code) must be in this turn's data or the question, or follow from them in one simple step
/// (a sum or difference of two figures, a figure times a number of days, one figure as a percent of
/// another, a rounded "22,6 triệu"). No promises, no claim that the assistant acted, no personal
/// numbers, no links or markup. One failed rule and the reviewed template answers instead, so the
/// model can explain and reason but can never introduce a number of its own.
/// </summary>
public static class ChatbotAnswerGuard
{
    public const int MaxLength = 1600;

    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    private static readonly string[] Promises =
    [
        "chắc chắn", "đảm bảo", "bảo đảm", "cam kết", "100%", "tuyệt đối", "không bao giờ bị", "sẽ không bị phạt", "sẽ được duyệt",
        "guarantee", "certainly", "definitely",
    ];

    /// <summary>"Mình đã thanh toán…", "tôi vừa duyệt…": the assistant never acts.</summary>
    private static readonly Regex ActionClaim = new(
        @"\b(mình|tôi|trợ lý|streetbiz)\s+(đã|vừa|sẽ|đang)\s+(duyệt|từ chối|thanh toán|nộp|hủy|huỷ|gửi|ghi|lập|xử lý|gia hạn|khóa|khoá|xóa|xoá|đình chỉ|cấp|hoàn|chuyển|đặt|nhắc)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>
    /// Heavy consequences (folded, no accents). The answer may name one only if this turn's data states it
    /// as something that happens, not only as something that does not ("không tự đình chỉ"): a model
    /// asked "what if" otherwise fills the gap with the sanction it expects.
    /// </summary>
    private static readonly string[] Consequences =
    [
        "dinh chi", "thu hoi", "cham dut hop dong", "huy hop dong", "khoa tai khoan", "cuong che", "ghi vi pham", "lap bien ban",
        "phat bo sung", "phat them", "tich thu", "tuoc", "anh huong giay phep",
    ];

    /// <summary>"Ảnh hưởng đến việc duy trì giấy phép" and the like, read as one consequence.</summary>
    private static readonly Regex PermitEffect = new(@" anh huong (?:\w+ ){0,4}giay phep ", RegexOptions.CultureInvariant);

    private static string Fold(string text) => PermitEffect.Replace(ChatbotScope.Pad(text), " anh huong giay phep ");

    private static readonly Regex NameSplit = new(@"\s*(?:·|\||\(|\)|,|;|:|—|–|""|“|”)\s*", RegexOptions.CultureInvariant);

    private static readonly Regex Markup = new(@"https?:|www\.|<\s*[a-z/!]|```|^\s*#|\]\(|\|\s*-{3}", RegexOptions.IgnoreCase | RegexOptions.Multiline);

    /// <summary>A phone number (0905 000 101, 0905.000.101) or a long bare digit run (ID card, tax code, account).</summary>
    private static readonly Regex Personal = new(@"(?<![\d.,])(0\d{2,3}[\s.-]?\d{3}[\s.-]?\d{3,4}|\d{9,})(?![\d.,])");

    private static readonly Regex SlotCode = new(@"(?<![\p{L}\d])([A-Za-z]{1,4}-\d{1,4})(?![\p{L}\d])");
    private static readonly Regex Date = new(@"(?<![\d/])(\d{1,2})/(\d{1,2})(?:/(\d{4}))?(?![\d/])");
    private static readonly Regex IsoDate = new(@"(\d{4})-(\d{2})-(\d{2})");
    private static readonly Regex Time = new(@"(?<!\d)\d{1,2}(?::\d{2}|h\d{2})(?!\d)");

    /// <summary>A Vietnamese-formatted number: 1.234.567 or 1234 or 106,67, with an optional unit after it.</summary>
    private static readonly Regex Number = new(
        @"(?<![\p{L}\d.,])(\d{1,3}(?:\.\d{3})+|\d+)(?:,(\d+))?(?![\d])(\s*%|\s*(?:triệu|tr\b|tỷ|tỉ|nghìn|ngàn|k\b))?",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static ChatbotAnswerCheck Check(string? answer, IReadOnlyList<ChatbotEvidence> evidence, string question, DateOnly today)
    {
        if (string.IsNullOrWhiteSpace(answer)) return new(null, "empty");
        var text = Tidy(answer);
        if (text.Length == 0) return new(null, "empty");
        if (text.Length > MaxLength) return new(null, "too_long");
        if (Markup.IsMatch(text)) return new(null, "markup");
        if (Personal.Match(text) is { Success: true } personal) return new(null, "personal_data", personal.Value);
        var lower = text.ToLowerInvariant();
        if (Promises.FirstOrDefault(lower.Contains) is { } promise) return new(null, "promise", promise);
        if (ActionClaim.Match(text) is { Success: true } claim) return new(null, "action_claim", claim.Value);
        if ((text.Length - text.Replace("**", "", StringComparison.Ordinal).Length) / 2 % 2 != 0) return new(null, "markup", "**");

        var ground = Ground.From(evidence, question, today);
        if (Unfounded(text, ground) is { } consequence) return new(null, "consequence", consequence);
        if (ground.Misspelt(text) is { } name) return new(null, "name", name);
        var rest = text;
        foreach (Match slot in SlotCode.Matches(rest))
            if (!ground.HasText(slot.Value)) return new(null, "slot", slot.Value);
        rest = SlotCode.Replace(rest, " ");
        foreach (Match date in Date.Matches(rest))
            if (!ground.HasDate(date)) return new(null, "date", date.Value);
        rest = Date.Replace(rest, " ");
        rest = IsoDate.Replace(rest, " ");
        foreach (Match time in Time.Matches(rest))
            if (!ground.HasText(time.Value)) return new(null, "time", time.Value);
        rest = Time.Replace(rest, " ");
        foreach (Match number in Number.Matches(rest))
            if (!ground.HasNumber(number)) return new(null, "number", number.Value.Trim());
        return new(text, "ai");
    }

    /// <summary>A heavy consequence the answer states as happening that the data never states as happening.</summary>
    private static string? Unfounded(string answer, Ground ground)
    {
        var said = Fold(answer);
        foreach (var term in Consequences)
            if (Affirms(said, term) && !ground.States(term)) return term;
        return null;
    }

    /// <summary>
    /// The folded text names the term at least once not directly negated: "không tự đình chỉ", "chưa bị thu hồi"
    /// are negated; "không đóng thì phường sẽ thu hồi" is not (the "không" belongs to another verb).
    /// </summary>
    private static bool Affirms(string folded, string term)
    {
        var needle = " " + term + " ";
        for (var at = folded.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = folded.IndexOf(needle, at + 1, StringComparison.Ordinal))
            if (!Negation.IsMatch(folded[..(at + 1)])) return true;
        return false;
    }

    private static readonly Regex Negation = new(@"\b(khong|chua)( (bi|tu|tu dong|the|duoc|phai|co|lam|dan den))? $", RegexOptions.CultureInvariant);

    /// <summary>Quotes, a trailing "as of lookup" line (the server adds its own) and blank runs removed.</summary>
    internal static string Tidy(string answer)
    {
        var text = answer.Replace("\r\n", "\n", StringComparison.Ordinal).Trim().Trim('"', '“', '”').Trim();
        text = Regex.Replace(text, @"\n*\s*_?Dữ liệu phản ánh thời điểm tra cứu\.?_?\s*$", "", RegexOptions.IgnoreCase).TrimEnd();
        return Regex.Replace(text, @"\n{3,}", "\n\n");
    }

    /// <summary>"1.234.567" → 1234567, "106,67" → 106.67, with "triệu"/"tỷ"/"nghìn" applied.</summary>
    internal static (decimal Value, bool Percent, bool Rounded) Parse(Match number)
    {
        var whole = decimal.Parse(number.Groups[1].Value.Replace(".", "", StringComparison.Ordinal), Invariant);
        var value = number.Groups[2].Success ? decimal.Parse($"{whole}.{number.Groups[2].Value}", Invariant) : whole;
        var unit = number.Groups[3].Success ? number.Groups[3].Value.Trim().ToLowerInvariant() : "";
        return unit switch
        {
            "%" => (value, true, false),
            "triệu" or "tr" => (value * 1_000_000m, false, true),
            "tỷ" or "tỉ" => (value * 1_000_000_000m, false, true),
            "nghìn" or "ngàn" or "k" => (value * 1_000m, false, true),
            _ => (value, false, false),
        };
    }

    /// <summary>What the answer may draw on: the figures, dates and text of this turn's data and the question.</summary>
    private sealed class Ground
    {
        private readonly HashSet<decimal> values = [];
        private readonly HashSet<(int Day, int Month, int? Year)> dates = [];
        private readonly HashSet<decimal> asked = [];
        private readonly StringBuilder corpus = new();
        private string text = "";
        private string? folded;
        private int dataLength;
        private readonly HashSet<string> names = new(StringComparer.Ordinal);
        private decimal[] money = [];
        private decimal[] all = [];

        public static Ground From(IReadOnlyList<ChatbotEvidence> evidence, string question, DateOnly today)
        {
            var ground = new Ground();
            foreach (var item in evidence)
            {
                ground.Text(item.Source.Title);
                try
                {
                    using var document = JsonDocument.Parse(item.Json);
                    ground.Walk(document.RootElement);
                }
                catch (JsonException)
                {
                    ground.Text(item.Json);
                }
                foreach (var card in item.Cards)
                {
                    ground.Text(card.Title);
                    if (card.Subtitle is { } subtitle) ground.Text(subtitle);
                    foreach (var field in card.Fields) ground.Text(field.Value);
                }
            }
            // Consequences count only when the data states them, never because the question names one.
            ground.dataLength = ground.corpus.Length;
            ground.Text(question);
            foreach (Match number in Number.Matches(Date.Replace(question, " ")))
                ground.asked.Add(decimal.Round(Parse(number).Value, 4));
            ground.dates.Add((today.Day, today.Month, today.Year));
            ground.values.Add(today.Year);
            ground.text = ground.corpus.ToString();
            ground.all = ground.values.Take(600).ToArray();
            ground.money = ground.all.Where(v => Math.Abs(v) >= 1000).Take(120).ToArray();
            return ground;
        }

        private void Walk(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject()) Walk(property.Value);
                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray()) Walk(item);
                    break;
                case JsonValueKind.String:
                    Text(element.GetString() ?? "");
                    break;
                case JsonValueKind.Number when element.TryGetDecimal(out var number):
                    values.Add(decimal.Round(number, 4));
                    corpus.Append(' ').Append(number.ToString(Invariant)).Append(' ');
                    break;
            }
        }

        private void Text(string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            corpus.Append(' ').Append(value).Append(" |");
            // Proper names of stalls and people: 3–6 words, two or more capitalised, no digits ("Gánh bún Minh Khôi",
            // "Xe nước mía Tám Ù"); a label such as "Số khoản quá hạn" has one capital and is ordinary wording.
            foreach (var segment in NameSplit.Split(value))
            {
                var name = segment.Trim().Normalize(NormalizationForm.FormC);
                var words = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length is >= 3 and <= 6 && char.IsUpper(name[0]) && !name.Any(char.IsDigit)
                    && words.Count(w => char.IsUpper(w[0])) >= 2) names.Add(name);
            }
            foreach (Match iso in IsoDate.Matches(value))
            {
                var (y, m, d) = (int.Parse(iso.Groups[1].Value, Invariant), int.Parse(iso.Groups[2].Value, Invariant), int.Parse(iso.Groups[3].Value, Invariant));
                dates.Add((d, m, y));
                values.Add(y);
            }
            var rest = IsoDate.Replace(value, " ");
            foreach (Match date in Date.Matches(rest))
            {
                var day = int.Parse(date.Groups[1].Value, Invariant);
                var month = int.Parse(date.Groups[2].Value, Invariant);
                int? year = date.Groups[3].Success ? int.Parse(date.Groups[3].Value, Invariant) : null;
                dates.Add((day, month, year));
                // "Kỳ 2/3", "12/2026": the parts are figures too.
                values.Add(day); values.Add(month);
                if (year is { } y) values.Add(y);
            }
            rest = Date.Replace(rest, " ");
            foreach (Match number in Number.Matches(rest))
            {
                var (parsed, percent, _) = Parse(number);
                values.Add(decimal.Round(parsed, 4));
                if (percent) values.Add(decimal.Round(parsed / 100m, 6));
            }
        }

        public bool HasText(string value) => text.Contains(value, StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// A name from the data written with other letters: a run of the answer that starts with the name's first
        /// word and ends with its last two (accents aside), but is not the name itself ("Gánh buôn Minh Khôi" for
        /// "Gánh bún Minh Khôi", "Tâm Ũ" for "Tâm Ú"). Names are copied, never retyped.
        /// </summary>
        public string? Misspelt(string answer)
        {
            var exact = answer.Normalize(NormalizationForm.FormC);
            var said = ChatbotScope.Pad(answer).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            foreach (var name in names)
            {
                if (exact.Contains(name, StringComparison.OrdinalIgnoreCase)) continue;
                var parts = ChatbotScope.Pad(name).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 3) continue;
                for (var i = 0; i < said.Length; i++)
                {
                    if (said[i] != parts[0]) continue;
                    for (var end = i + parts.Length - 2; end <= Math.Min(said.Length - 1, i + parts.Length + 1); end++)
                        if (end >= i + 2 && said[end - 1] == parts[^2] && said[end] == parts[^1]) return name;
                }
            }
            return null;
        }

        /// <summary>The data (not the question) names the consequence as happening at least once.</summary>
        public bool States(string term) => Affirms(folded ??= Fold(text[..dataLength]), term);

        public bool HasDate(Match date)
        {
            var day = int.Parse(date.Groups[1].Value, Invariant);
            var month = int.Parse(date.Groups[2].Value, Invariant);
            int? year = date.Groups[3].Success ? int.Parse(date.Groups[3].Value, Invariant) : null;
            if (dates.Any(d => d.Day == day && d.Month == month && (year is null || d.Year is null || d.Year == year))) return true;
            // "Kỳ 2/3", "tháng 12/2026": copied as written.
            return HasText(date.Value);
        }

        public bool HasNumber(Match number)
        {
            var (value, percent, rounded) = Parse(number);
            // Small whole numbers are list markers, steps and ordinals ("bước 2", "khoản thứ 1").
            if (!percent && !rounded && value is >= 0 and <= 10 && value == decimal.Truncate(value)) return true;
            if (HasExact(value)) return true;
            if (percent && (HasClose(value / 100m, 0.00005m) || HasClose(value, 0.005m) || IsRatio(value, Tolerance(number)))) return true;
            // "22,6 triệu", "khoảng 1,07 tỷ": a rounded form of a figure, within half a percent.
            if (rounded && money.Any(v => v != 0 && Math.Abs(v - value) <= Math.Abs(v) * 0.005m)) return true;
            return !percent && Derived(value);
        }

        private bool HasExact(decimal value) => values.Contains(decimal.Round(value, 4));

        private bool HasClose(decimal value, decimal tolerance) => all.Any(v => Math.Abs(v - value) <= tolerance);

        /// <summary>How far a percent may be from the exact ratio: "112 %" is 111,6 rounded, "111,61 %" is not 111,7.</summary>
        private static decimal Tolerance(Match number) => number.Groups[2].Success
            ? number.Groups[2].Value.Length == 1 ? 0.1m : 0.01m
            : 1m;

        /// <summary>One amount as a percent of another, or the change between two as a percent of the first.</summary>
        private bool IsRatio(decimal percent, decimal tolerance)
        {
            foreach (var a in money)
                foreach (var b in money)
                {
                    if (b == 0) continue;
                    if (Math.Abs(a / b * 100m - percent) <= tolerance) return true;
                    if (Math.Abs(Math.Abs(a - b) / Math.Abs(b) * 100m - percent) <= tolerance) return true;
                }
            return false;
        }

        /// <summary>
        /// A sum or difference of two figures of the same kind (two amounts, or two counts), a sum of three
        /// amounts, or a figure times a count: a count the user gave ("trễ 10 ngày"), or a day count times a
        /// small per-day amount (the 0,05% late charge). An amount is never multiplied by a count picked
        /// from the data at random.
        /// </summary>
        private bool Derived(decimal value)
        {
            for (var i = 0; i < all.Length; i++)
                for (var j = i; j < all.Length; j++)
                {
                    var (a, b) = (all[i], all[j]);
                    var sameKind = Math.Abs(a) >= 1000 == Math.Abs(b) >= 1000;
                    if (sameKind && (a + b == value || Math.Abs(a - b) == value)) return true;
                    var (small, other) = Math.Abs(a) <= Math.Abs(b) ? (Math.Abs(a), Math.Abs(b)) : (Math.Abs(b), Math.Abs(a));
                    var count = small is > 0 and <= 366 && small == decimal.Truncate(small);
                    if (count && (asked.Contains(small) || other <= 100_000) && Math.Abs(small * other - Math.Abs(value)) <= 1) return true;
                }
            if (value < 1000) return false;
            // An average: an amount divided by a count in the data (45.000 VND over 2 orders = 22.500 VND).
            foreach (var amount in money)
                foreach (var count in all)
                    if (count is >= 2 and <= 366 && count == decimal.Truncate(count) && Math.Abs(amount / count - value) <= 1) return true;
            for (var i = 0; i < money.Length; i++)
                for (var j = i + 1; j < money.Length; j++)
                    for (var k = j + 1; k < money.Length; k++)
                        if (money[i] + money[j] + money[k] == value) return true;
            return false;
        }
    }
}
