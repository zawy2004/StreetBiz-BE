using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.Finance;


namespace StreetBiz.Application.Features.Chatbot;

/// <summary>One unpaid fee instalment or fine, with what the household needs to know to pay it.</summary>
public sealed record ChatbotPayable(
    string Kind,
    long Id,
    string Title,
    string Subtitle,
    string? SlotCode,
    string? Period,
    DateOnly? DueDate,
    decimal Amount,
    int? DaysOverdue,
    int? DaysLeft,
    decimal LateAmount,
    bool PayableNow,
    string Route)
{
    public const string Fee = "FEE";
    public const string Fine = "FINE";
    public bool Overdue => DaysOverdue is > 0;
}

/// <summary>
/// "Khoản nào trả trước?": every unpaid fee instalment and fine, in the order to pay them. Overdue
/// first (oldest due date first), then by the nearest due date; on the same day a fine comes before a
/// fee (it adds 0,05% a day once late, Điều 78 Luật XLVPHC) and a larger amount before a smaller one.
/// A contract's instalments are paid oldest first (FEE-01), so a later one is never ahead of an earlier
/// one of the same contract. Pure: the tool reads the data, this only orders it.
/// </summary>
public static class ChatbotPayables
{
    /// <summary>Items due within this many days count as "coming up"; later ones are only summed.</summary>
    public const int HorizonDays = 30;

    public static IReadOnlyList<ChatbotPayable> Rank(
        IEnumerable<FeeItemDto> fees, IEnumerable<PenaltyListDto> fines,
        IReadOnlyDictionary<long, DateOnly?> fineDueDates, IReadOnlyDictionary<long, decimal> lateAmounts, DateOnly today)
    {
        var outstanding = fees.Where(f => f.ItemStatus is FeeItemStatuses.Pending or FeeItemStatuses.Overdue).ToArray();
        var payableNow = outstanding.GroupBy(f => f.ContractId)
            .Select(g => g.OrderBy(f => f.DueDate).ThenBy(f => f.FeeItemId).First().FeeItemId).ToHashSet();
        var items = outstanding.Select(f => new ChatbotPayable(
                ChatbotPayable.Fee, f.FeeItemId,
                $"Phí ô {f.SlotCode} · {Instalment(f.PeriodLabel)}",
                $"Hạn {f.DueDate:dd/MM/yyyy}" + (Month(f.PeriodLabel) is { } month ? $" · {month}" : ""),
                f.SlotCode, f.PeriodLabel, f.DueDate, f.Amount,
                f.DueDate < today ? today.DayNumber - f.DueDate.DayNumber : null,
                f.DueDate >= today ? f.DueDate.DayNumber - today.DayNumber : null,
                0m, payableNow.Contains(f.FeeItemId), $"/vendor/finance/fees/{f.FeeItemId}/payment"))
            .Concat(fines.Where(p => PenaltyStatuses.IsPayable(p.PenaltyStatus)).Select(p =>
            {
                var due = fineDueDates.GetValueOrDefault(p.PenaltyId);
                return new ChatbotPayable(
                    ChatbotPayable.Fine, p.PenaltyId,
                    p.SlotCode is null ? "Tiền phạt vi phạm" : $"Tiền phạt ô {p.SlotCode}",
                    p.ViolationLabel, p.SlotCode, null, due, p.Amount,
                    due is { } d && d < today ? today.DayNumber - d.DayNumber : null,
                    due is { } e && e >= today ? e.DayNumber - today.DayNumber : null,
                    lateAmounts.GetValueOrDefault(p.PenaltyId), true, $"/vendor/finance/penalties/{p.PenaltyId}/payment");
            }));
        return items
            .OrderBy(i => i.Overdue ? 0 : 1)
            .ThenBy(i => i.DueDate ?? DateOnly.MaxValue)
            .ThenBy(i => i.Kind == ChatbotPayable.Fine ? 0 : 1)
            .ThenByDescending(i => i.Amount)
            .ThenBy(i => i.Id)
            .ToArray();
    }

    /// <summary>Overdue, or due within the horizon, or a fine (a fine is never left out of the list).</summary>
    public static bool Soon(ChatbotPayable item, DateOnly today) =>
        item.Overdue || item.Kind == ChatbotPayable.Fine || item.DueDate is { } due && due.DayNumber - today.DayNumber <= HorizonDays;

    /// <summary>"Kỳ 2/3 · Tháng 12/2026" → "Kỳ 2/3".</summary>
    private static string Instalment(string label) => label.Split('·')[0].Trim();

    /// <summary>"Kỳ 2/3 · Tháng 12/2026" → "tháng 12/2026".</summary>
    private static string? Month(string label)
    {
        var parts = label.Split('·');
        return parts.Length > 1 ? parts[1].Trim().ToLowerInvariant() : null;
    }
}
