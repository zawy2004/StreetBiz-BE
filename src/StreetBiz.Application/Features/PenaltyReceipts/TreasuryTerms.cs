using System.Globalization;
using System.Text;

namespace StreetBiz.Application.Features.PenaltyReceipts;

/// <summary>
/// The payment terms of a fine under Luật Xử lý vi phạm hành chính: the decision is carried out
/// within 10 days of receiving it, or the longer time it states (Điều 73), and every day late adds
/// 0,05% of the unpaid fine (Điều 78 khoản 3). StreetBiz shows these figures; it collects nothing.
/// </summary>
public static class PenaltyPaymentTerms
{
    public const int DefaultDueDays = 10;
    public const int MaxDueDays = 180;

    /// <summary>0,05% of the unpaid fine for each day late.</summary>
    public const decimal LateRatePerDay = 0.0005m;

    public static DateOnly DueDate(DateOnly decidedOn, int? dueDays) =>
        decidedOn.AddDays(Math.Clamp(dueDays ?? DefaultDueDays, DefaultDueDays, MaxDueDays));

    /// <summary>Days late and the late-payment amount on <paramref name="asOf"/> (the paid day, or today).</summary>
    public static LatePayment Late(decimal amount, DateOnly? dueDate, DateOnly asOf)
    {
        if (dueDate is not { } due || asOf <= due || amount <= 0)
        {
            return new LatePayment(0, 0m);
        }

        var days = asOf.DayNumber - due.DayNumber;
        return new LatePayment(days, decimal.Round(amount * LateRatePerDay * days, 0, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// The transfer description that lets the Treasury (and the ward, on the statement) tell which
    /// decision the money is for: "NOP PHAT QD 12/QD-XPHC NGUYEN VAN A", without accents.
    /// </summary>
    public static string TransferContent(string? decisionNumber, string? payerName)
    {
        var text = $"NOP PHAT QD {decisionNumber ?? "(SO QD)"} {payerName}".Trim();
        return Ascii(text).ToUpperInvariant();
    }

    public static string Ascii(string text)
    {
        var normalized = text.Replace('đ', 'd').Replace('Đ', 'D').Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(c);
            }
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }
}

public sealed record LatePayment(int DaysLate, decimal Amount);

/// <summary>The State Treasury account fines of a ward are paid into, as the decisions name it.</summary>
public sealed record TreasuryAccount(string? AccountNumber, string? AccountName, string? BankName)
{
    public bool IsSet => !string.IsNullOrWhiteSpace(AccountNumber);
}
