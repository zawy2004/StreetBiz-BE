using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Common.Security;

/// <summary>
/// The household-business registration procedure at the commune-level registration office, as
/// StreetBiz runs it:
/// <list type="number">
/// <item>Receiving: every filing is acknowledged with a receipt (Giấy tiếp nhận hồ sơ) that names
/// the day the result is due.</item>
/// <item>Checking, within <see cref="ReviewWorkingDays"/> working days of a complete filing: the
/// documents, the name, the business line (not a banned one), and that the fee was paid.</item>
/// <item>The result: a registration certificate when every condition is met, otherwise a written
/// notice giving the reason or what to add.</item>
/// </list>
/// </summary>
public static class HkdProcedure
{
    /// <summary>The office checks a complete filing within 03 working days of receiving it.</summary>
    public const int ReviewWorkingDays = 3;

    /// <summary>
    /// The day the result is due: <see cref="ReviewWorkingDays"/> working days after the day the
    /// filing was received (Vietnam date; the day of receipt itself is not counted).
    /// </summary>
    public static DateOnly ResultDueOn(DateTime receivedAtUtc) =>
        BusinessCalendar.AddWorkingDays(BusinessCalendar.DateOf(receivedAtUtc), ReviewWorkingDays);

    /// <summary>A filing still waiting on the office past its due day. A file sent back for more
    /// information waits on the household, so its clock is stopped until it is filed again.</summary>
    public static bool IsOverdue(string status, DateOnly? resultDueOn, DateOnly today) =>
        resultDueOn is { } due && due < today
        && RegistrationStatuses.IsWithWard(status);

    /// <summary>
    /// Bước 4: the receipt number given when the reception desk accepts a filing,
    /// "{ward code}-{yyMMdd}-{0001}". The sequence restarts each day for each ward, so the number
    /// is unique within the ward (a unique index backs it).
    /// </summary>
    public static string ReceiptNumber(int wardUnitId, DateOnly receivedOn, int sequence) =>
        string.Create(CultureInfo.InvariantCulture, $"{WardCode(wardUnitId)}-{receivedOn:yyMMdd}-{sequence:0000}");

    /// <summary>The ward's code as printed on its receipts (the unit id, five digits like a commune code).</summary>
    public static string WardCode(int wardUnitId) => wardUnitId.ToString("00000", CultureInfo.InvariantCulture);

    /// <summary>The day the result is due: <paramref name="processingDays"/> working days after the day of receipt.</summary>
    public static DateOnly DueDate(DateOnly receivedOn, int processingDays) =>
        BusinessCalendar.AddWorkingDays(receivedOn, processingDays);

    /// <summary>Working days left until <paramref name="due"/> (0 on the day itself, negative once overdue).</summary>
    public static int WorkingDaysLeft(DateOnly today, DateOnly due)
    {
        if (due == today) return 0;
        var sign = due > today ? 1 : -1;
        var (from, to) = due > today ? (today, due) : (due, today);
        var count = 0;
        for (var day = from.AddDays(1); day <= to; day = day.AddDays(1))
        {
            if (BusinessCalendar.IsWorkingDay(day)) count++;
        }
        return sign * count;
    }

    /// <summary>"12.2/TNHS": the registration and which filing of it this receipt acknowledges.</summary>
    public static string ReceiptNumber(long registrationId, int filingCount) =>
        string.Create(CultureInfo.InvariantCulture, $"{registrationId}.{filingCount}/TNHS");

    /// <summary>The certificate number, unique by construction: the ward, then the registration.</summary>
    public static string CertificateNumber(int wardUnitId, long registrationId) =>
        string.Create(CultureInfo.InvariantCulture, $"HKD-{wardUnitId}-{registrationId:000000}");

    // ---- Fee ----

    public const string FeePaid = "PAID";
    public const string FeeExempt = "EXEMPT";

    // ---- The name ----

    private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex HouseholdPrefix = new(@"^(hộ kinh doanh|hkd)\s+", RegexOptions.Compiled);

    /// <summary>
    /// The proper name of a household business, as compared for duplicates: "Hộ kinh doanh" and
    /// case and spacing do not make two names different; diacritics do ("Bà Ba" is not "Ba Ba").
    /// </summary>
    public static string NameKey(string displayName)
    {
        var name = Spaces.Replace(displayName.Trim().ToLower(CultureInfo.GetCultureInfo("vi-VN")).Normalize(NormalizationForm.FormC), " ");
        return HouseholdPrefix.Replace(name, "");
    }

    // ---- Banned business lines (Điều 6 Luật Đầu tư 2020) ----

    /// <summary>
    /// The investment-business lines the Investment Law bans outright, each with words that show
    /// a declared business line falls in it. Matched on whole words, accents ignored, so it is a
    /// screen for the officer and the applicant, not a legal classification.
    /// </summary>
    private static readonly (string Label, string[] Words)[] BannedLines =
    [
        ("Kinh doanh chất ma túy", ["ma tuy", "heroin", "can sa", "thuoc phien", "thuoc lac", "ma tuy da", "ke tamin", "ketamine"]),
        ("Kinh doanh hóa chất, khoáng vật bị cấm", ["hoa chat cam", "amiang", "xyanua", "cyanide"]),
        ("Kinh doanh mẫu vật động vật, thực vật hoang dã bị cấm",
            ["dong vat hoang da", "nga voi", "sung te giac", "sung te", "te te", "vay te te", "mat gau", "cao ho", "xuong ho"]),
        ("Kinh doanh mại dâm", ["mai dam", "ban dam"]),
        ("Mua, bán người, mô, xác, bộ phận cơ thể người, bào thai người",
            ["mua ban nguoi", "ban noi tang", "noi tang nguoi", "bo phan co the nguoi", "bao thai"]),
        ("Hoạt động kinh doanh liên quan đến sinh sản vô tính trên người", ["sinh san vo tinh"]),
        ("Kinh doanh pháo nổ", ["phao no", "phao dung", "phao cuc", "phao dan"]),
        ("Kinh doanh dịch vụ đòi nợ", ["doi no", "thu hoi no thue"]),
    ];

    private static readonly Regex[] BannedPatterns = BannedLines
        .Select(line => new Regex($@"\b({string.Join('|', line.Words.Select(Regex.Escape))})\b", RegexOptions.Compiled))
        .ToArray();

    /// <summary>The banned line a declared business line falls in, or null.</summary>
    public static string? BannedLine(string? businessLine)
    {
        if (string.IsNullOrWhiteSpace(businessLine)) return null;
        var text = Fold(businessLine);
        for (var i = 0; i < BannedLines.Length; i++)
        {
            if (BannedPatterns[i].IsMatch(text)) return BannedLines[i].Label;
        }
        return null;
    }

    /// <summary>Lower case without accents, "đ" as "d", so "Ma Túy" and "ma tuy" compare alike.</summary>
    public static string Fold(string text)
    {
        var decomposed = text.ToLowerInvariant().Replace('đ', 'd').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) builder.Append(c);
        }
        return Spaces.Replace(builder.ToString(), " ").Trim();
    }
}
