using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.Chatbot;

public sealed record RecommendSlotsQuery(string Question) : IRequest<SlotSuggestions>;
public sealed record SlotSuggestions(string? Ward, IReadOnlyList<SlotRow> Slots);

public sealed class RecommendSlotsHandler(IAdministrativeUnitRepository units, ISidewalkSlotRepository slots, IDateTimeProvider clock)
    : IRequestHandler<RecommendSlotsQuery, SlotSuggestions>
{
    public async Task<SlotSuggestions> Handle(RecommendSlotsQuery request, CancellationToken ct)
    {
        var q = ChatbotScope.Pad(request.Question);
        var wards = await units.ListWardsAsync(ct);
        var matches = wards.Where(w =>
        {
            var name = ChatbotScope.Pad(w.UnitName).Trim();
            if (name.StartsWith("phuong ")) name = name[7..];
            return q.Contains($" {name} ");
        }).ToArray();
        if (matches.Length != 1) return new(null, []);

        var ward = matches[0];
        // Use the map's availability rules, including its exclusion of pending applications.
        var rows = await slots.SearchAsync(new SlotSearchArea(null, null, null, null, ward.UnitId, null, false), ct);
        var today = DateOnly.FromDateTime(clock.UtcNow.AddHours(7));
        var needsPower = q.Contains(" co dien ") || q.Contains(" can dien ");
        var needsWater = q.Contains(" co nuoc ") || q.Contains(" can nuoc ");
        var category = RequestedCategory(q);
        var take = q.Contains(" mot o ") || q.Contains(" 1 o ") ? 1 : 3;
        var available = rows.Where(s => s.SlotStatus == SlotStatuses.Available && s.HoldExpiresAt is null
                && s.TenantName is null && !(s.ApplicationDeadline < today) && !(s.EventEndDate < today)
                && (!needsPower || s.HasPower) && (!needsWater || s.HasWater)
                && (category is null || s.BusinessCategory == category || s.BusinessCategory == BusinessCategories.General))
            .OrderByDescending(s => category is not null && s.BusinessCategory == category)
            .ThenBy(s => s.Pricing.BillsByMonth ? 0 : 1)
            .ThenBy(s => s.Pricing.BillsByMonth ? s.Pricing.MonthlyPrice : s.Pricing.PricePerDay)
            .ThenBy(s => s.SlotId).Take(take).ToArray();
        return new(ward.UnitName, available);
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
