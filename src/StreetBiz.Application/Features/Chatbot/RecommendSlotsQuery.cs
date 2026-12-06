using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.DTOs.AdministrativeUnits;

namespace StreetBiz.Application.Features.Chatbot;

/// <param name="Question">This turn's words.</param>
/// <param name="Earlier">
/// The slot question this one follows up ("còn ô nào rẻ hơn không" after "ô rẻ có điện nước ở Hải Châu"):
/// the ward and the conditions it named still apply unless this turn names others.
/// </param>
public sealed record RecommendSlotsQuery(string Question, string? Earlier = null) : IRequest<SlotSuggestions>;

/// <param name="Kept">The conditions carried over from the earlier question, in plain words, for the lead.</param>
/// <param name="NoneCheaper">"Rẻ hơn" was asked and no free slot costs less than the ones already suggested.</param>
public sealed record SlotSuggestions(string? Ward, IReadOnlyList<SlotRow> Slots,
    IReadOnlyList<string>? Kept = null, bool NoneCheaper = false, bool FollowUp = false);

public sealed class RecommendSlotsHandler(IAdministrativeUnitRepository units, ISidewalkSlotRepository slots, IDateTimeProvider clock)
    : IRequestHandler<RecommendSlotsQuery, SlotSuggestions>
{
    public async Task<SlotSuggestions> Handle(RecommendSlotsQuery request, CancellationToken ct)
    {
        var q = ChatbotScope.Pad(request.Question);
        var before = string.IsNullOrWhiteSpace(request.Earlier) ? null : ChatbotScope.Pad(request.Earlier);
        var wards = await units.ListWardsAsync(ct);
        WardDto? WardIn(string text)
        {
            var found = wards.Where(w =>
            {
                var name = ChatbotScope.Pad(w.UnitName).Trim();
                if (name.StartsWith("phuong ")) name = name[7..];
                return text.Contains($" {name} ");
            }).ToArray();
            return found.Length == 1 ? found[0] : null;
        }

        // A ward named now wins; otherwise the conversation's ward still holds.
        var named = WardIn(q);
        var ward = named ?? (before is null ? null : WardIn(before));
        if (ward is null) return new(null, []);
        // Earlier conditions carry over only while the talk stays in the same ward.
        var carried = before is not null && (named is null || WardIn(before)?.UnitId == named.UnitId) ? before : null;

        var rows = await slots.SearchAsync(new SlotSearchArea(null, null, null, null, ward.UnitId, null, false), ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.AddHours(7));
        var free = rows.Where(s => s.SlotStatus == SlotStatuses.Available && s.HoldExpiresAt is null
            && s.TenantName is null && !(s.ApplicationDeadline < today) && !(s.EventEndDate < today)).ToArray();

        var wanted = Conditions.Of(q);
        var kept = new List<string>();
        if (carried is not null)
        {
            var old = Conditions.Of(carried);
            if (old.Power && !wanted.Power) kept.Add("có điện");
            if (old.Water && !wanted.Water) kept.Add("có nước");
            if (old.Category is { } c && wanted.Category is null) kept.Add(CategoryLabel(c));
            wanted = wanted.With(old);
        }
        var take = q.Contains(" mot o ") || q.Contains(" 1 o ") ? 1 : 3;
        var matching = Rank(free, wanted).ToArray();
        if (carried is null) return new(ward.UnitName, matching.Take(take).ToArray(), kept);

        // What was just suggested is not suggested again; "rẻ hơn" means cheaper than all of it.
        var shownTake = carried.Contains(" mot o ") || carried.Contains(" 1 o ") ? 1 : 3;
        var shown = Rank(free, Conditions.Of(carried)).Take(shownTake).ToArray();
        var rest = matching.Where(s => shown.All(x => x.SlotId != s.SlotId));
        var cheaper = new[] { " re hon ", " gia thap hon ", " thap hon ", " bot hon ", " mem hon " }.Any(q.Contains);
        if (cheaper && shown.Length > 0)
        {
            var floor = shown.Min(s => s.Pricing.MonthlyPrice);
            var lower = rest.Where(s => s.Pricing.MonthlyPrice < floor).Take(take).ToArray();
            return new(ward.UnitName, lower, kept, NoneCheaper: lower.Length == 0, FollowUp: true);
        }
        return new(ward.UnitName, rest.Take(take).ToArray(), kept, FollowUp: true);
    }

    private static IEnumerable<SlotRow> Rank(IEnumerable<SlotRow> free, Conditions wanted) => free
        .Where(s => (!wanted.Power || s.HasPower) && (!wanted.Water || s.HasWater)
            && (wanted.Category is null || s.BusinessCategory == wanted.Category || s.BusinessCategory == BusinessCategories.General))
        .OrderByDescending(s => wanted.Category is not null && s.BusinessCategory == wanted.Category)
        .ThenBy(s => s.Pricing.BillsByMonth ? 0 : 1)
        .ThenBy(s => s.Pricing.BillsByMonth ? s.Pricing.MonthlyPrice : s.Pricing.PricePerDay)
        .ThenBy(s => s.SlotId);

    internal static string CategoryLabel(string category) => category switch
    {
        BusinessCategories.FoodBeverage => "ngành ẩm thực & đồ uống",
        BusinessCategories.Retail => "ngành bán lẻ",
        BusinessCategories.Services => "ngành dịch vụ",
        BusinessCategories.Crafts => "ngành thủ công & lưu niệm",
        _ => "đa ngành",
    };

    /// <summary>What a question asks of a slot: power, water, a trade.</summary>
    private sealed record Conditions(bool Power, bool Water, string? Category)
    {
        public static Conditions Of(string padded)
        {
            // "có điện nước", "điện và nước", "cần nước": both utilities when named together.
            var both = new[] { " dien nuoc ", " nuoc dien ", " dien va nuoc ", " nuoc va dien ", " dien voi nuoc ", " dien lan nuoc ", " dien, nuoc " }
                .Any(padded.Contains);
            var power = both || new[] { " co dien ", " can dien ", " co san dien ", " co nguon dien " }.Any(padded.Contains);
            var water = both || new[] { " co nuoc ", " can nuoc ", " co san nuoc ", " co nguon nuoc " }.Any(padded.Contains);
            return new(power, water, RequestedCategory(padded));
        }

        public Conditions With(Conditions earlier) =>
            new(Power || earlier.Power, Water || earlier.Water, Category ?? earlier.Category);
    }

    private static string? RequestedCategory(string question)
    {
        if (new[] { " am thuc ", " do an ", " do uong ", " ca phe ", " an uong " }.Any(question.Contains))
            return BusinessCategories.FoodBeverage;
        if (question.Contains(" ban le ")) return BusinessCategories.Retail;
        if (question.Contains(" dich vu ")) return BusinessCategories.Services;
        if (question.Contains(" thu cong ") || question.Contains(" luu niem ")) return BusinessCategories.Crafts;
        return null;
    }
}
