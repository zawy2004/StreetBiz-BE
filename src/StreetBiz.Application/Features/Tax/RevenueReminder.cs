using MediatR;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Features.Tax;

/// <summary>
/// The end-of-day nudge to record direct sales. StreetBiz counts its own orders by itself, but cash
/// at the stall and transfers to the household's own account never pass through it: if the
/// household does not write them down, its revenue book (and every threshold warning built on it)
/// is short. From <see cref="FromHour"/> (Vietnamese time) until midnight, every household that may
/// trade today (an ACTIVE contract covering today) and has recorded nothing for today gets one
/// notification. It is keyed on the day, so the background timer can run as often as it likes:
/// a household hears it at most once a day, and not at all once it has recorded something.
/// </summary>
public sealed record RemindUnrecordedSalesCommand(int FromHour) : IRequest<int>;

public sealed class RemindUnrecordedSalesCommandHandler(
    ITaxRepository repository,
    TimeProvider clock) : IRequestHandler<RemindUnrecordedSalesCommand, int>
{
    public const string NotificationType = "TAX";

    /// <summary>The related record of the notification: one per Vietnamese calendar day.</summary>
    public const string RelatedType = "TAX_REVENUE_DAY";

    public const string Title = "Hôm nay bạn đã ghi doanh thu bán trực tiếp chưa?";

    public const string Body =
        "Tiền khách trả thẳng cho bạn (tiền mặt, chuyển khoản vào tài khoản của bạn) không đi qua StreetBiz. " +
        "Ghi vào Sổ doanh thu để số liệu thuế cuối năm đúng. Hôm nay nghỉ bán thì bỏ qua tin này.";

    public async Task<int> Handle(RemindUnrecordedSalesCommand request, CancellationToken cancellationToken)
    {
        var nowUtc = clock.GetUtcNow();
        var local = TimeZoneInfo.ConvertTime(nowUtc, BusinessCalendar.TimeZone);
        if (local.Hour < request.FromHour)
        {
            return 0;
        }

        var today = DateOnly.FromDateTime(local.DateTime);
        var vendors = await repository.ListTradingVendorsWithoutEntryAsync(today, cancellationToken);
        var relatedId = DayKey(today);
        var sent = 0;
        foreach (var (_, userId) in vendors)
        {
            if (await repository.NotifyOnceAsync(
                    userId, NotificationType, Title, Body, RelatedType, relatedId, nowUtc.UtcDateTime, cancellationToken))
            {
                sent++;
            }
        }

        return sent;
    }

    /// <summary>20261204 for 4 December 2026.</summary>
    public static long DayKey(DateOnly day) => day.Year * 10000L + day.Month * 100 + day.Day;
}
