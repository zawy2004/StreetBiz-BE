using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.WardConfiguration;

#region WARD-03 Penalty schedule
public sealed record ListWardPenaltyOverviewQuery : IRequest<IReadOnlyList<WardPenaltyTypeDto>>;

public sealed class ListWardPenaltyOverviewQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<ListWardPenaltyOverviewQuery, IReadOnlyList<WardPenaltyTypeDto>>
{
    public async Task<IReadOnlyList<WardPenaltyTypeDto>> Handle(ListWardPenaltyOverviewQuery request, CancellationToken ct) =>
        await service.ListPenaltyOverviewAsync(await actorContext.RequireAsync(ct), ct);
}

public sealed record ListWardPenaltyHistoryQuery(string ViolationType) : IRequest<IReadOnlyList<PenaltyRateDto>>;

public sealed class ListWardPenaltyHistoryQueryValidator : AbstractValidator<ListWardPenaltyHistoryQuery>
{
    public ListWardPenaltyHistoryQueryValidator() =>
        RuleFor(x => x.ViolationType).NotEmpty().MaximumLength(50);
}

public sealed class ListWardPenaltyHistoryQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<ListWardPenaltyHistoryQuery, IReadOnlyList<PenaltyRateDto>>
{
    public async Task<IReadOnlyList<PenaltyRateDto>> Handle(ListWardPenaltyHistoryQuery request, CancellationToken ct) =>
        await service.ListPenaltyHistoryAsync(await actorContext.RequireAsync(ct), request.ViolationType, ct);
}

public sealed record SetWardPenaltyRateCommand(SetPenaltyRateRequest Request) : IRequest<WardPenaltyTypeDto>;

public sealed class SetWardPenaltyRateCommandValidator : AbstractValidator<SetWardPenaltyRateCommand>
{
    // Luật XLVPHC Điều 23 khoản 1: 50.000đ - 1.000.000.000đ đối với cá nhân.
    private const long LegalMinimum = 50_000;
    private const long LegalMaximum = 1_000_000_000;

    public SetWardPenaltyRateCommandValidator()
    {
        RuleFor(x => x.Request.ViolationType).NotEmpty().MaximumLength(50);
        RuleFor(x => x.Request.DocumentRef).NotEmpty().WithMessage("Nhập số hiệu văn bản làm căn cứ.").MaximumLength(150);
        RuleFor(x => x.Request.Article).NotEmpty().WithMessage("Nhập Điều.").MaximumLength(10);
        RuleFor(x => x.Request.Clause).NotEmpty().WithMessage("Nhập Khoản.").MaximumLength(10);
        RuleFor(x => x.Request.Point).MaximumLength(10);
        RuleFor(x => x.Request.Behavior).NotEmpty().WithMessage("Nhập mô tả hành vi theo văn bản.").MaximumLength(300);
        RuleFor(x => x.Request.BracketMin)
            .InclusiveBetween(LegalMinimum, LegalMaximum)
            .WithMessage("Mức tối thiểu phải từ 50.000đ đến 1.000.000.000đ (Luật XLVPHC Điều 23 khoản 1).");
        RuleFor(x => x.Request.BracketMax)
            .InclusiveBetween(LegalMinimum, LegalMaximum)
            .WithMessage("Mức tối đa phải từ 50.000đ đến 1.000.000.000đ (Luật XLVPHC Điều 23 khoản 1).")
            .GreaterThanOrEqualTo(x => x.Request.BracketMin)
            .WithMessage("Mức tối đa không được nhỏ hơn mức tối thiểu.");
        RuleFor(x => LegalBasisText.Format(
                x.Request.DocumentRef ?? "", x.Request.Article ?? "", x.Request.Clause ?? "", x.Request.Point,
                x.Request.Behavior ?? "", x.Request.BracketMin, x.Request.BracketMax).Length)
            .LessThanOrEqualTo(LegalBasisText.MaxLength)
            .WithName("LegalBasis")
            .WithMessage("Căn cứ pháp lý sau khi ghép vượt quá 500 ký tự, hãy rút gọn mô tả hành vi.");
        RuleFor(x => x.Request.PermitSuspensionMinMonths)
            .NotNull()
            .When(x => x.Request.PermitSuspensionMaxMonths is not null)
            .WithMessage("Nhập đủ khung thời hạn tước giấy phép (từ ... đến ... tháng).");
        RuleFor(x => x.Request.PermitSuspensionMaxMonths)
            .NotNull()
            .When(x => x.Request.PermitSuspensionMinMonths is not null)
            .WithMessage("Nhập đủ khung thời hạn tước giấy phép (từ ... đến ... tháng).");
        RuleFor(x => x.Request.PermitSuspensionMinMonths)
            .InclusiveBetween(PermitSuspensionTerms.MinMonths, PermitSuspensionTerms.MaxMonths)
            .When(x => x.Request.PermitSuspensionMinMonths is not null)
            .WithMessage("Khung tước giấy phép từ 1 đến 24 tháng (Điều 25 Luật XLVPHC).");
        RuleFor(x => x.Request.PermitSuspensionMaxMonths)
            .InclusiveBetween(PermitSuspensionTerms.MinMonths, PermitSuspensionTerms.MaxMonths)
            .When(x => x.Request.PermitSuspensionMaxMonths is not null)
            .WithMessage("Khung tước giấy phép từ 1 đến 24 tháng (Điều 25 Luật XLVPHC).")
            .GreaterThanOrEqualTo(x => x.Request.PermitSuspensionMinMonths ?? 0)
            .When(x => x.Request.PermitSuspensionMaxMonths is not null)
            .WithMessage("Thời hạn tối đa không được nhỏ hơn thời hạn tối thiểu.");
    }
}

public sealed class SetWardPenaltyRateCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<SetWardPenaltyRateCommand, WardPenaltyTypeDto>
{
    public async Task<WardPenaltyTypeDto> Handle(SetWardPenaltyRateCommand request, CancellationToken ct) =>
        await service.SetPenaltyRateAsync(await actorContext.RequireAsync(ct), request.Request, ct);
}

public sealed record CancelWardPenaltyRateCommand(int ScheduleId) : IRequest<WardPenaltyTypeDto>;

public sealed class CancelWardPenaltyRateCommandValidator : AbstractValidator<CancelWardPenaltyRateCommand>
{
    public CancelWardPenaltyRateCommandValidator() => RuleFor(x => x.ScheduleId).GreaterThan(0);
}

public sealed class CancelWardPenaltyRateCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<CancelWardPenaltyRateCommand, WardPenaltyTypeDto>
{
    public async Task<WardPenaltyTypeDto> Handle(CancelWardPenaltyRateCommand request, CancellationToken ct) =>
        await service.CancelScheduledPenaltyRateAsync(await actorContext.RequireAsync(ct), request.ScheduleId, ct);
}
#endregion

#region WARD-02 Pricing zones
public sealed record ListWardZonesQuery : IRequest<IReadOnlyList<WardZoneDto>>;

public sealed class ListWardZonesQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<ListWardZonesQuery, IReadOnlyList<WardZoneDto>>
{
    public async Task<IReadOnlyList<WardZoneDto>> Handle(ListWardZonesQuery request, CancellationToken ct) =>
        await service.ListZonesAsync(await actorContext.RequireAsync(ct), ct);
}

public sealed record GetWardZoneQuery(int ZoneId) : IRequest<WardZoneDto>;

public sealed class GetWardZoneQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<GetWardZoneQuery, WardZoneDto>
{
    public async Task<WardZoneDto> Handle(GetWardZoneQuery request, CancellationToken ct) =>
        await service.GetZoneAsync(await actorContext.RequireAsync(ct), request.ZoneId, ct);
}

public sealed record CreateWardZoneCommand(UpsertZoneRequest Request) : IRequest<WardZoneDto>;

public sealed record UpdateWardZoneCommand(int ZoneId, UpsertZoneRequest Request) : IRequest<WardZoneDto>;

/// <summary>
/// The bounds a zone's prices, fees, dates and hours must stay within, so a slip of the keyboard
/// (30 for 30.000, an extra zero) cannot reach the fee engine. The web form checks the same bounds.
/// </summary>
public static class ZoneLimits
{
    public const long PriceStep = 1_000;
    public const long MinPricePerDay = 1_000;
    public const long MaxPricePerDay = 200_000;
    public const long MinPricePerMonth = MinPricePerDay * 30;
    public const long MaxPricePerMonth = MaxPricePerDay * 30;
    /// <summary>Any single fee line but the deposit: no more than a day at the highest price.</summary>
    public const long MaxFeeComponent = MaxPricePerDay;
    /// <summary>A deposit: no more than a month at the highest price.</summary>
    public const long MaxDeposit = MaxPricePerMonth;
    public const decimal MaxQuarterDiscountPercent = 50m;
    /// <summary>An event zone's first to last day, both counted.</summary>
    public const int MaxEventDays = 90;
    public const int MinOpenMinutes = 60;
    /// <summary>How far either side of a zone's centre lines its area reaches: a slot may only be
    /// placed inside it. 15 m covers both sidewalks of an ordinary street; a boulevard needs more.</summary>
    public const decimal DefaultAreaHalfWidthMeters = 15m;
    public const decimal MinAreaHalfWidthMeters = 5m;
    public const decimal MaxAreaHalfWidthMeters = 40m;

    /// <summary>How long the selling window is open, overnight windows included.</summary>
    public static int OpenMinutes(TimeOnly from, TimeOnly to) => (int)(to - from).TotalMinutes;
}

internal static class ZoneRules
{
    public static void Apply<T>(AbstractValidator<T> v, Func<T, UpsertZoneRequest> get, TimeProvider clock)
    {
        v.RuleFor(x => get(x).ZoneName).NotEmpty().WithMessage("Nhập tên khu vực.").MaximumLength(150);
        v.RuleFor(x => get(x).ZoneCode).NotEmpty().WithMessage("Nhập mã khu vực.").MaximumLength(20)
            .Matches("^[A-Z0-9-]+$").WithMessage("Mã khu vực chỉ gồm chữ in hoa, số và dấu gạch ngang.");
        v.RuleFor(x => get(x).PriceDisplayUnit).Must(u => u is PriceDisplayUnits.Day or PriceDisplayUnits.Month)
            .WithMessage("Đơn vị giá phải là DAY hoặc MONTH.");
        v.RuleFor(x => get(x).RentalMode).Must(m => m is RentalModes.Standard or RentalModes.Event)
            .WithMessage("Hình thức thuê phải là STANDARD hoặc EVENT.");
        // price_per_day stays the only value the fee engine reads -- required when the officer
        // is entering it directly; when entering a monthly price, that one is required instead
        // and price_per_day is derived server-side (WardConfigurationService.ApplyZoneFields).
        v.RuleFor(x => get(x).PricePerDay)
            .InclusiveBetween(ZoneLimits.MinPricePerDay, ZoneLimits.MaxPricePerDay)
            .WithMessage("Giá thuê/ngày phải từ 1.000 đ đến 200.000 đ.")
            .Must(p => p % ZoneLimits.PriceStep == 0).WithMessage("Giá thuê/ngày phải là số tròn nghìn.")
            .When(x => get(x).PriceDisplayUnit == PriceDisplayUnits.Day);
        v.RuleFor(x => get(x).PricePerMonth).NotNull().WithMessage("Giá thuê/tháng phải lớn hơn 0.")
            .InclusiveBetween(ZoneLimits.MinPricePerMonth, ZoneLimits.MaxPricePerMonth)
            .WithMessage("Giá thuê/tháng phải từ 30.000 đ đến 6.000.000 đ.")
            .Must(p => p is null || p % ZoneLimits.PriceStep == 0).WithMessage("Giá thuê/tháng phải là số tròn nghìn.")
            .When(x => get(x).PriceDisplayUnit == PriceDisplayUnits.Month);
        // An event's day-by-day pricing has no monthly equivalent worth entering.
        v.RuleFor(x => get(x).PriceDisplayUnit).Equal(PriceDisplayUnits.Day)
            .WithMessage("Khu vực sự kiện chỉ tính giá theo ngày.")
            .When(x => get(x).RentalMode == RentalModes.Event);
        v.RuleFor(x => get(x).QuarterDiscountPercent)
            .GreaterThan(0m).LessThanOrEqualTo(ZoneLimits.MaxQuarterDiscountPercent)
            .WithMessage("Mức giảm khi thuê theo quý phải lớn hơn 0% và không quá 50%.")
            .When(x => get(x).QuarterDiscountPercent is not null);
        v.RuleFor(x => get(x).AreaHalfWidthMeters)
            .InclusiveBetween(ZoneLimits.MinAreaHalfWidthMeters, ZoneLimits.MaxAreaHalfWidthMeters)
            .WithMessage("Bề rộng vùng khu phải từ 5 m đến 40 m mỗi bên tim đường.")
            .Must(w => w is null || decimal.Round(w.Value, 1) == w.Value)
            .WithMessage("Bề rộng vùng khu lấy tối đa 1 chữ số thập phân.")
            .When(x => get(x).AreaHalfWidthMeters is not null);
        // An event rents day by day, so it has no quarter to discount.
        v.RuleFor(x => get(x).QuarterDiscountPercent).Null()
            .WithMessage("Khu vực sự kiện không áp dụng khuyến mãi thuê theo quý.")
            .When(x => get(x).RentalMode == RentalModes.Event);
        v.RuleFor(x => get(x))
            .Must(r => r.EventStartDate is not null && r.EventEndDate is not null && r.EventEndDate > r.EventStartDate)
            .WithName("EventStartDate")
            .WithMessage("Khu vực sự kiện cần nhập đủ ngày bắt đầu và ngày kết thúc, kết thúc phải sau bắt đầu.")
            .When(x => get(x).RentalMode == RentalModes.Event);
        v.RuleFor(x => get(x))
            .Must(r => r.EventEndDate!.Value.DayNumber - r.EventStartDate!.Value.DayNumber + 1 <= ZoneLimits.MaxEventDays)
            .WithName("EventEndDate")
            .WithMessage("Khu vực sự kiện kéo dài tối đa 90 ngày.")
            .When(x => get(x).RentalMode == RentalModes.Event
                       && get(x).EventStartDate is not null && get(x).EventEndDate is not null);
        v.RuleFor(x => get(x))
            .Must(r => (r.AvailableFrom is null) == (r.AvailableTo is null))
            .WithName("AvailableFrom")
            .WithMessage("Giờ bắt đầu và giờ kết thúc phải cùng được nhập hoặc cùng để trống.")
            .Must(r => r.AvailableFrom is null || r.AvailableFrom != r.AvailableTo)
            .WithName("AvailableTo")
            .WithMessage("Giờ bắt đầu và giờ kết thúc không được trùng nhau.")
            .Must(r => r.AvailableFrom is null || r.AvailableTo is null || r.AvailableFrom == r.AvailableTo
                       || ZoneLimits.OpenMinutes(r.AvailableFrom.Value, r.AvailableTo.Value) >= ZoneLimits.MinOpenMinutes)
            .WithName("AvailableTo")
            .WithMessage("Khung giờ bán phải dài ít nhất 1 tiếng.");
        v.RuleFor(x => get(x).RegulationNumber).MaximumLength(50);
        v.RuleFor(x => get(x).RegulationIssuer).MaximumLength(80);
        v.RuleFor(x => get(x).RegulationIssuedOn)
            .Must(d => d is null || d.Value <= BusinessCalendar.Today(clock))
            .WithMessage("Ngày ban hành văn bản không được ở tương lai.");
        v.RuleFor(x => get(x))
            .Must(r => (r.RegulationNumber is null && r.RegulationIssuedOn is null && r.RegulationIssuer is null)
                       || (!string.IsNullOrWhiteSpace(r.RegulationNumber) && r.RegulationIssuedOn is not null
                           && !string.IsNullOrWhiteSpace(r.RegulationIssuer)))
            .WithName("RegulationNumber")
            .WithMessage("Nhập đủ số hiệu, ngày ban hành và cơ quan ban hành của văn bản cho phép.");
        v.RuleFor(x => get(x))
            .Must(r => r.RegulationNumber is null || r.RegulationIssuedOn is null || r.RegulationIssuer is null
                       || ZoneRegulationText.Compose(r.RegulationNumber, r.RegulationIssuedOn!.Value, r.RegulationIssuer!).Length <= ZoneRegulationText.MaxLength)
            .WithName("RegulationNumber")
            .WithMessage("Căn cứ văn bản sau khi ghép vượt quá 120 ký tự.");
        v.RuleFor(x => get(x).SegmentFrom).MaximumLength(150);
        v.RuleFor(x => get(x).SegmentTo).MaximumLength(150);
        v.RuleFor(x => get(x).ChangeReason).MaximumLength(500);
        v.RuleFor(x => get(x).FeeLegalBasis).MaximumLength(500);
        v.RuleFor(x => get(x).FeeComponents).NotNull().Must(c => c.Count <= 20).WithMessage("Tối đa 20 khoản phụ phí.");
        v.RuleForEach(x => get(x).FeeComponents).ChildRules(c =>
        {
            c.RuleFor(x => x.ComponentName).NotEmpty().MaximumLength(150);
            c.RuleFor(x => x.CalcBasis).Must(b => FeeBases.ComponentBases.Contains(b))
                .WithMessage("Cách tính phụ phí phải là PER_DAY, PER_TERM, ONE_TIME hoặc DEPOSIT.");
            c.RuleFor(x => x.UnitAmount).GreaterThanOrEqualTo(0);
            c.RuleFor(x => x.LegalBasis).MaximumLength(300);
            c.RuleFor(x => x.UnitAmount).LessThanOrEqualTo(ZoneLimits.MaxFeeComponent)
                .WithMessage("Mỗi khoản phụ phí không quá 200.000 đ.")
                .When(x => x.CalcBasis != FeeBases.Deposit);
            c.RuleFor(x => x.UnitAmount).LessThanOrEqualTo(ZoneLimits.MaxDeposit)
                .WithMessage("Tiền đặt cọc không quá 6.000.000 đ.")
                .When(x => x.CalcBasis == FeeBases.Deposit);
        });
    }
}

public sealed class CreateWardZoneCommandValidator : AbstractValidator<CreateWardZoneCommand>
{
    public CreateWardZoneCommandValidator(TimeProvider? clock = null)
    {
        clock ??= TimeProvider.System;
        ZoneRules.Apply(this, x => x.Request, clock);
        // Only a new zone: an existing one may keep a deadline that has since passed.
        RuleFor(x => x.Request.ApplicationDeadline)
            .Must(d => d is null || d.Value >= BusinessCalendar.Today(clock))
            .WithMessage("Hạn nhận đơn không được ở quá khứ.");
    }
}

public sealed class UpdateWardZoneCommandValidator : AbstractValidator<UpdateWardZoneCommand>
{
    public UpdateWardZoneCommandValidator(TimeProvider? clock = null)
    {
        RuleFor(x => x.ZoneId).GreaterThan(0);
        ZoneRules.Apply(this, x => x.Request, clock ?? TimeProvider.System);
        RuleFor(x => x.Request.VersionToken).NotEmpty().WithMessage("Thiếu phiên bản dữ liệu, vui lòng tải lại.");
        RuleFor(x => x.Request.ChangeReason).NotEmpty().WithMessage("Nhập lý do thay đổi.");
    }
}

public sealed class CreateWardZoneCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<CreateWardZoneCommand, WardZoneDto>
{
    public async Task<WardZoneDto> Handle(CreateWardZoneCommand request, CancellationToken ct) =>
        await service.CreateZoneAsync(await actorContext.RequireAsync(ct), request.Request, ct);
}

public sealed class UpdateWardZoneCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<UpdateWardZoneCommand, WardZoneDto>
{
    public async Task<WardZoneDto> Handle(UpdateWardZoneCommand request, CancellationToken ct) =>
        await service.UpdateZoneAsync(await actorContext.RequireAsync(ct), request.ZoneId, request.Request, ct);
}

internal static class StreetAxisRules
{
    public static void Apply<T>(AbstractValidator<T> v, Func<T, ZoneStreetAxisDto> get)
    {
        v.RuleFor(x => get(x)).NotNull().WithMessage("Thiếu hai đầu của đoạn đường.");
        v.RuleFor(x => get(x).StartLatitude).InclusiveBetween(-90, 90).When(x => get(x) is not null);
        v.RuleFor(x => get(x).EndLatitude).InclusiveBetween(-90, 90).When(x => get(x) is not null);
        v.RuleFor(x => get(x).StartLongitude).InclusiveBetween(-180, 180).When(x => get(x) is not null);
        v.RuleFor(x => get(x).EndLongitude).InclusiveBetween(-180, 180).When(x => get(x) is not null);
    }
}

public sealed record AddWardZoneStreetSegmentCommand(int ZoneId, AddZoneStreetSegmentRequest Request) : IRequest<WardZoneDto>;

public sealed class AddWardZoneStreetSegmentCommandValidator : AbstractValidator<AddWardZoneStreetSegmentCommand>
{
    public AddWardZoneStreetSegmentCommandValidator()
    {
        RuleFor(x => x.ZoneId).GreaterThan(0);
        RuleFor(x => x.Request.VersionToken).NotEmpty().WithMessage("Thiếu phiên bản dữ liệu, vui lòng tải lại.");
        StreetAxisRules.Apply(this, x => x.Request.Axis);
    }
}

public sealed class AddWardZoneStreetSegmentCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<AddWardZoneStreetSegmentCommand, WardZoneDto>
{
    public async Task<WardZoneDto> Handle(AddWardZoneStreetSegmentCommand request, CancellationToken ct) =>
        await service.AddZoneStreetSegmentAsync(await actorContext.RequireAsync(ct), request.ZoneId, request.Request, ct);
}

public sealed record AddWardZoneStreetSegmentsCommand(int ZoneId, AddZoneStreetSegmentsRequest Request) : IRequest<WardZoneDto>;

public sealed class AddWardZoneStreetSegmentsCommandValidator : AbstractValidator<AddWardZoneStreetSegmentsCommand>
{
    public AddWardZoneStreetSegmentsCommandValidator()
    {
        RuleFor(x => x.ZoneId).GreaterThan(0);
        RuleFor(x => x.Request.VersionToken).NotEmpty().WithMessage("Thiếu phiên bản dữ liệu, vui lòng tải lại.");
        RuleFor(x => x.Request.Axes).NotEmpty().WithMessage("Thiếu đoạn đường.");
        RuleForEach(x => x.Request.Axes).ChildRules(axis => StreetAxisRules.Apply(axis, a => a));
    }
}

public sealed class AddWardZoneStreetSegmentsCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<AddWardZoneStreetSegmentsCommand, WardZoneDto>
{
    public async Task<WardZoneDto> Handle(AddWardZoneStreetSegmentsCommand request, CancellationToken ct) =>
        await service.AddZoneStreetSegmentsAsync(await actorContext.RequireAsync(ct), request.ZoneId, request.Request, ct);
}

public sealed record UpdateWardZoneStreetSegmentCommand(int ZoneId, int SegmentId, UpdateZoneStreetSegmentRequest Request)
    : IRequest<WardZoneDto>;

public sealed class UpdateWardZoneStreetSegmentCommandValidator : AbstractValidator<UpdateWardZoneStreetSegmentCommand>
{
    public UpdateWardZoneStreetSegmentCommandValidator()
    {
        RuleFor(x => x.ZoneId).GreaterThan(0);
        RuleFor(x => x.SegmentId).GreaterThan(0);
        RuleFor(x => x.Request.VersionToken).NotEmpty().WithMessage("Thiếu phiên bản dữ liệu, vui lòng tải lại.");
        StreetAxisRules.Apply(this, x => x.Request.Axis);
        RuleFor(x => x.Request.PlannedSlotsA).InclusiveBetween(0, 200).When(x => x.Request.PlannedSlotsA.HasValue)
            .WithMessage("Số ô mỗi dãy từ 0 đến 200.");
        RuleFor(x => x.Request.PlannedSlotsB).InclusiveBetween(0, 200).When(x => x.Request.PlannedSlotsB.HasValue)
            .WithMessage("Số ô mỗi dãy từ 0 đến 200.");
    }
}

public sealed class UpdateWardZoneStreetSegmentCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<UpdateWardZoneStreetSegmentCommand, WardZoneDto>
{
    public async Task<WardZoneDto> Handle(UpdateWardZoneStreetSegmentCommand request, CancellationToken ct) =>
        await service.UpdateZoneStreetSegmentAsync(
            await actorContext.RequireAsync(ct), request.ZoneId, request.SegmentId, request.Request, ct);
}

public sealed record SplitWardZoneStreetSegmentCommand(int ZoneId, int SegmentId, SplitZoneStreetSegmentRequest Request)
    : IRequest<WardZoneDto>;

public sealed class SplitWardZoneStreetSegmentCommandValidator : AbstractValidator<SplitWardZoneStreetSegmentCommand>
{
    public SplitWardZoneStreetSegmentCommandValidator()
    {
        RuleFor(x => x.ZoneId).GreaterThan(0);
        RuleFor(x => x.SegmentId).GreaterThan(0);
        RuleFor(x => x.Request.VersionToken).NotEmpty().WithMessage("Thiếu phiên bản dữ liệu, vui lòng tải lại.");
        RuleFor(x => x.Request.Pieces).NotNull().Must(p => p is { Count: >= 2 })
            .WithMessage("Tách một đoạn cần ít nhất hai phần.");
        RuleForEach(x => x.Request.Pieces).ChildRules(piece =>
        {
            StreetAxisRules.Apply(piece, p => p.Axis);
            piece.RuleFor(p => p.PlannedSlotsA).InclusiveBetween(0, 200).When(p => p.PlannedSlotsA.HasValue)
                .WithMessage("Số ô mỗi dãy từ 0 đến 200.");
            piece.RuleFor(p => p.PlannedSlotsB).InclusiveBetween(0, 200).When(p => p.PlannedSlotsB.HasValue)
                .WithMessage("Số ô mỗi dãy từ 0 đến 200.");
        }).When(x => x.Request.Pieces is not null);
    }
}

public sealed class SplitWardZoneStreetSegmentCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<SplitWardZoneStreetSegmentCommand, WardZoneDto>
{
    public async Task<WardZoneDto> Handle(SplitWardZoneStreetSegmentCommand request, CancellationToken ct) =>
        await service.SplitZoneStreetSegmentAsync(
            await actorContext.RequireAsync(ct), request.ZoneId, request.SegmentId, request.Request, ct);
}

public sealed record DeleteWardZoneStreetSegmentCommand(int ZoneId, int SegmentId, string VersionToken) : IRequest<WardZoneDto>;

public sealed class DeleteWardZoneStreetSegmentCommandValidator : AbstractValidator<DeleteWardZoneStreetSegmentCommand>
{
    public DeleteWardZoneStreetSegmentCommandValidator()
    {
        RuleFor(x => x.ZoneId).GreaterThan(0);
        RuleFor(x => x.SegmentId).GreaterThan(0);
        RuleFor(x => x.VersionToken).NotEmpty().WithMessage("Thiếu phiên bản dữ liệu, vui lòng tải lại.");
    }
}

public sealed class DeleteWardZoneStreetSegmentCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<DeleteWardZoneStreetSegmentCommand, WardZoneDto>
{
    public async Task<WardZoneDto> Handle(DeleteWardZoneStreetSegmentCommand request, CancellationToken ct) =>
        await service.DeleteZoneStreetSegmentAsync(
            await actorContext.RequireAsync(ct), request.ZoneId, request.SegmentId, request.VersionToken, ct);
}

public sealed record DeleteWardZoneCommand(int ZoneId, string VersionToken) : IRequest<Unit>;

public sealed class DeleteWardZoneCommandValidator : AbstractValidator<DeleteWardZoneCommand>
{
    public DeleteWardZoneCommandValidator()
    {
        RuleFor(x => x.ZoneId).GreaterThan(0);
        RuleFor(x => x.VersionToken).NotEmpty();
    }
}

public sealed class DeleteWardZoneCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<DeleteWardZoneCommand, Unit>
{
    public async Task<Unit> Handle(DeleteWardZoneCommand request, CancellationToken ct)
    {
        await service.DeleteZoneAsync(await actorContext.RequireAsync(ct), request.ZoneId, request.VersionToken, ct);
        return Unit.Value;
    }
}

public sealed record PreviewWardZoneImpactQuery(int ZoneId, ZoneImpactPreviewRequest Request) : IRequest<ZoneImpactPreviewDto>;

public sealed class PreviewWardZoneImpactQueryValidator : AbstractValidator<PreviewWardZoneImpactQuery>
{
    public PreviewWardZoneImpactQueryValidator()
    {
        RuleFor(x => x.ZoneId).GreaterThan(0);
        RuleFor(x => x.Request.PricePerDay).GreaterThan(0);
        RuleFor(x => x.Request.FeeComponents).NotNull().Must(c => c.Count <= 20).WithMessage("Tối đa 20 khoản phụ phí.");
        RuleForEach(x => x.Request.FeeComponents).ChildRules(c =>
        {
            c.RuleFor(x => x.ComponentName).NotEmpty().MaximumLength(150);
            c.RuleFor(x => x.CalcBasis).Must(b => FeeBases.ComponentBases.Contains(b))
                .WithMessage("Cách tính phụ phí phải là PER_DAY, PER_TERM, ONE_TIME hoặc DEPOSIT.");
            c.RuleFor(x => x.UnitAmount).GreaterThanOrEqualTo(0);
        });
    }
}

public sealed class PreviewWardZoneImpactQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<PreviewWardZoneImpactQuery, ZoneImpactPreviewDto>
{
    public async Task<ZoneImpactPreviewDto> Handle(PreviewWardZoneImpactQuery request, CancellationToken ct) =>
        await service.PreviewZoneImpactAsync(await actorContext.RequireAsync(ct), request.ZoneId, request.Request, ct);
}

public sealed record ListWardZoneHistoryQuery(int ZoneId) : IRequest<IReadOnlyList<ConfigHistoryEntryDto>>;

public sealed class ListWardZoneHistoryQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<ListWardZoneHistoryQuery, IReadOnlyList<ConfigHistoryEntryDto>>
{
    public async Task<IReadOnlyList<ConfigHistoryEntryDto>> Handle(ListWardZoneHistoryQuery request, CancellationToken ct) =>
        await service.ListZoneHistoryAsync(await actorContext.RequireAsync(ct), request.ZoneId, ct);
}
#endregion

#region WARD-01 Slot grid & street features
internal static class SlotRules
{
    public const decimal MaxDimension = 999.99m;

    public static readonly string[] Categories =
    [
        BusinessCategories.FoodBeverage, BusinessCategories.Retail, BusinessCategories.Services,
        BusinessCategories.Crafts, BusinessCategories.General,
    ];

    public static IRuleBuilderOptions<T, decimal> Latitude<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.InclusiveBetween(-90m, 90m).WithMessage("Vĩ độ không hợp lệ.");

    public static IRuleBuilderOptions<T, decimal> Longitude<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.InclusiveBetween(-180m, 180m).WithMessage("Kinh độ không hợp lệ.");

    public static IRuleBuilderOptions<T, decimal> Dimension<T>(this IRuleBuilder<T, decimal> rule) =>
        rule.GreaterThan(0m).LessThanOrEqualTo(MaxDimension).WithMessage("Kích thước ô phải lớn hơn 0 và không quá 999,99 m.");

    /// <summary>A slot is a rectangle, so a bearing and the same bearing + 180 are one orientation.</summary>
    public static IRuleBuilderOptions<T, decimal?> Bearing<T>(this IRuleBuilder<T, decimal?> rule) =>
        rule.Must(b => b is null or >= 0m and < 180m).WithMessage("Hướng ô phải từ 0 đến dưới 180 độ.");

    public static IRuleBuilderOptions<T, string?> Category<T>(this IRuleBuilder<T, string?> rule) =>
        rule.Must(c => c is null || Categories.Contains(c)).WithMessage("Ngành hàng không hợp lệ.");
}

public sealed record GetWardSlotGridQuery(int? ZoneId) : IRequest<WardSlotGridDto>;

public sealed class GetWardSlotGridQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<GetWardSlotGridQuery, WardSlotGridDto>
{
    public async Task<WardSlotGridDto> Handle(GetWardSlotGridQuery request, CancellationToken ct) =>
        await service.GetSlotGridAsync(await actorContext.RequireAsync(ct), request.ZoneId, ct);
}

public sealed record CheckWardSlotPlacementQuery(SlotPlacementInput Input, long? IgnoreSlotId) : IRequest<PlacementCheckDto>;

public sealed class CheckWardSlotPlacementQueryValidator : AbstractValidator<CheckWardSlotPlacementQuery>
{
    public CheckWardSlotPlacementQueryValidator()
    {
        RuleFor(x => x.Input.ZoneId).GreaterThan(0);
        RuleFor(x => x.Input.Latitude).Latitude();
        RuleFor(x => x.Input.Longitude).Longitude();
        RuleFor(x => x.Input.WidthMeters).Dimension();
        RuleFor(x => x.Input.LengthMeters).Dimension();
        RuleFor(x => x.Input.BearingDegrees).Bearing();
    }
}

public sealed class CheckWardSlotPlacementQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<CheckWardSlotPlacementQuery, PlacementCheckDto>
{
    public async Task<PlacementCheckDto> Handle(CheckWardSlotPlacementQuery request, CancellationToken ct) =>
        await service.CheckPlacementAsync(await actorContext.RequireAsync(ct), request.Input, request.IgnoreSlotId, ct);
}

public sealed record CreateWardSlotCommand(CreateSlotRequest Request) : IRequest<SlotMutationResultDto>;

public sealed class CreateWardSlotCommandValidator : AbstractValidator<CreateWardSlotCommand>
{
    public CreateWardSlotCommandValidator()
    {
        RuleFor(x => x.Request.ZoneId).GreaterThan(0);
        RuleFor(x => x.Request.SlotCode).MaximumLength(30);
        RuleFor(x => x.Request.Latitude).Latitude();
        RuleFor(x => x.Request.Longitude).Longitude();
        RuleFor(x => x.Request.WidthMeters).Dimension();
        RuleFor(x => x.Request.LengthMeters).Dimension();
        RuleFor(x => x.Request.BusinessCategory).Category();
        RuleFor(x => x.Request.BearingDegrees).Bearing();
        RuleFor(x => x.Request.WarningReason).MaximumLength(500);
        RuleFor(x => x.Request.WarningReason).NotEmpty().When(x => x.Request.AcknowledgeWarnings)
            .WithMessage("Nhập lý do khi xác nhận bỏ qua cảnh báo.");
    }
}

public sealed class CreateWardSlotCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<CreateWardSlotCommand, SlotMutationResultDto>
{
    public async Task<SlotMutationResultDto> Handle(CreateWardSlotCommand request, CancellationToken ct) =>
        await service.CreateSlotAsync(await actorContext.RequireAsync(ct), request.Request, ct);
}

public sealed record UpdateWardSlotCommand(long SlotId, UpdateSlotRequest Request) : IRequest<SlotMutationResultDto>;

public sealed class UpdateWardSlotCommandValidator : AbstractValidator<UpdateWardSlotCommand>
{
    public UpdateWardSlotCommandValidator()
    {
        RuleFor(x => x.SlotId).GreaterThan(0);
        RuleFor(x => x.Request.ZoneId).GreaterThan(0);
        RuleFor(x => x.Request.SlotCode).NotEmpty().MaximumLength(30);
        RuleFor(x => x.Request.Latitude).Latitude();
        RuleFor(x => x.Request.Longitude).Longitude();
        RuleFor(x => x.Request.WidthMeters).Dimension();
        RuleFor(x => x.Request.LengthMeters).Dimension();
        RuleFor(x => x.Request.BusinessCategory).Category();
        RuleFor(x => x.Request.BearingDegrees).Bearing();
        RuleFor(x => x.Request.VersionToken).NotEmpty();
        RuleFor(x => x.Request.WarningReason).MaximumLength(500);
        RuleFor(x => x.Request.WarningReason).NotEmpty().When(x => x.Request.AcknowledgeWarnings)
            .WithMessage("Nhập lý do khi xác nhận bỏ qua cảnh báo.");
    }
}

public sealed class UpdateWardSlotCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<UpdateWardSlotCommand, SlotMutationResultDto>
{
    public async Task<SlotMutationResultDto> Handle(UpdateWardSlotCommand request, CancellationToken ct) =>
        await service.UpdateSlotAsync(await actorContext.RequireAsync(ct), request.SlotId, request.Request, ct);
}

public sealed record SetWardSlotStatusCommand(long SlotId, SetSlotStatusRequest Request) : IRequest<WardSlotDto>;

public sealed class SetWardSlotStatusCommandValidator : AbstractValidator<SetWardSlotStatusCommand>
{
    public SetWardSlotStatusCommandValidator()
    {
        RuleFor(x => x.SlotId).GreaterThan(0);
        RuleFor(x => x.Request.Status).Must(s => s is SlotStatuses.Available or SlotStatuses.Suspended)
            .WithMessage("Chỉ được chuyển ô sang AVAILABLE hoặc SUSPENDED.");
        RuleFor(x => x.Request.Reason).NotEmpty().WithMessage("Nhập lý do.").MaximumLength(500);
        RuleFor(x => x.Request.VersionToken).NotEmpty();
    }
}

public sealed class SetWardSlotStatusCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<SetWardSlotStatusCommand, WardSlotDto>
{
    public async Task<WardSlotDto> Handle(SetWardSlotStatusCommand request, CancellationToken ct) =>
        await service.SetSlotStatusAsync(await actorContext.RequireAsync(ct), request.SlotId, request.Request, ct);
}

public sealed record DeleteWardSlotCommand(long SlotId, string VersionToken) : IRequest<Unit>;

public sealed class DeleteWardSlotCommandValidator : AbstractValidator<DeleteWardSlotCommand>
{
    public DeleteWardSlotCommandValidator()
    {
        RuleFor(x => x.SlotId).GreaterThan(0);
        RuleFor(x => x.VersionToken).NotEmpty();
    }
}

public sealed class DeleteWardSlotCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<DeleteWardSlotCommand, Unit>
{
    public async Task<Unit> Handle(DeleteWardSlotCommand request, CancellationToken ct)
    {
        await service.DeleteSlotAsync(await actorContext.RequireAsync(ct), request.SlotId, request.VersionToken, ct);
        return Unit.Value;
    }
}

public sealed record PreviewWardSlotBatchQuery(BatchPreviewRequest Request) : IRequest<BatchPreviewDto>;

public sealed class PreviewWardSlotBatchQueryValidator : AbstractValidator<PreviewWardSlotBatchQuery>
{
    public PreviewWardSlotBatchQueryValidator()
    {
        RuleFor(x => x.Request.ZoneId).GreaterThan(0);
        RuleFor(x => x.Request.StartLatitude).Latitude();
        RuleFor(x => x.Request.StartLongitude).Longitude();
        RuleFor(x => x.Request.EndLatitude).Latitude();
        RuleFor(x => x.Request.EndLongitude).Longitude();
        RuleFor(x => x.Request.WidthMeters).Dimension();
        RuleFor(x => x.Request.LengthMeters).Dimension();
        RuleFor(x => x.Request.GapMeters).InclusiveBetween(0m, 100m).WithMessage("Khoảng cách giữa các ô từ 0 đến 100 m.");
    }
}

public sealed class PreviewWardSlotBatchQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<PreviewWardSlotBatchQuery, BatchPreviewDto>
{
    public async Task<BatchPreviewDto> Handle(PreviewWardSlotBatchQuery request, CancellationToken ct) =>
        await service.PreviewBatchAsync(await actorContext.RequireAsync(ct), request.Request, ct);
}

public sealed record CreateWardSlotBatchCommand(BatchCreateRequest Request) : IRequest<IReadOnlyList<WardSlotDto>>;

public sealed class CreateWardSlotBatchCommandValidator : AbstractValidator<CreateWardSlotBatchCommand>
{
    public const int MaxBatchSize = 50;

    public CreateWardSlotBatchCommandValidator()
    {
        RuleFor(x => x.Request.ZoneId).GreaterThan(0);
        RuleFor(x => x.Request.Positions).NotEmpty()
            .Must(p => p.Count <= MaxBatchSize).WithMessage("Tối đa 50 ô mỗi lần rải.");
        RuleForEach(x => x.Request.Positions).ChildRules(p =>
        {
            p.RuleFor(x => x.Latitude).Latitude();
            p.RuleFor(x => x.Longitude).Longitude();
        });
        RuleFor(x => x.Request.WidthMeters).Dimension();
        RuleFor(x => x.Request.LengthMeters).Dimension();
        RuleFor(x => x.Request.BusinessCategory).Category();
        RuleFor(x => x.Request.WarningReason).MaximumLength(500);
        RuleFor(x => x.Request.WarningReason).NotEmpty().When(x => x.Request.AcknowledgeWarnings)
            .WithMessage("Nhập lý do khi xác nhận bỏ qua cảnh báo.");
    }
}

public sealed class CreateWardSlotBatchCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<CreateWardSlotBatchCommand, IReadOnlyList<WardSlotDto>>
{
    public async Task<IReadOnlyList<WardSlotDto>> Handle(CreateWardSlotBatchCommand request, CancellationToken ct) =>
        await service.CreateBatchAsync(await actorContext.RequireAsync(ct), request.Request, ct);
}

public sealed record ListWardSlotHistoryQuery(long SlotId) : IRequest<IReadOnlyList<ConfigHistoryEntryDto>>;

public sealed class ListWardSlotHistoryQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<ListWardSlotHistoryQuery, IReadOnlyList<ConfigHistoryEntryDto>>
{
    public async Task<IReadOnlyList<ConfigHistoryEntryDto>> Handle(ListWardSlotHistoryQuery request, CancellationToken ct) =>
        await service.ListSlotHistoryAsync(await actorContext.RequireAsync(ct), request.SlotId, ct);
}

/// <summary>Who rents the slot, for the slot's own page: the running contract, a renewal or an
/// application waiting, and earlier tenants.</summary>
public sealed record GetWardSlotTenancyQuery(long SlotId) : IRequest<WardSlotTenancyDto>;

public sealed class GetWardSlotTenancyQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<GetWardSlotTenancyQuery, WardSlotTenancyDto>
{
    public async Task<WardSlotTenancyDto> Handle(GetWardSlotTenancyQuery request, CancellationToken ct) =>
        await service.GetSlotTenancyAsync(await actorContext.RequireAsync(ct), request.SlotId, ct);
}

internal static class FeatureRules
{
    public static void Apply<T>(AbstractValidator<T> v, Func<T, UpsertStreetFeatureRequest> get)
    {
        v.RuleFor(x => get(x).ZoneId).GreaterThan(0);
        v.RuleFor(x => get(x).FeatureType).Must(t => StreetFeatureTypes.All.Contains(t))
            .WithMessage("Loại chướng ngại vật không hợp lệ.");
        v.RuleFor(x => get(x).Label).NotEmpty().WithMessage("Nhập tên chướng ngại vật.").MaximumLength(150);
        v.RuleFor(x => get(x).Note).MaximumLength(200);
        v.RuleFor(x => get(x).Latitude).Latitude();
        v.RuleFor(x => get(x).Longitude).Longitude();
    }
}

public sealed record CreateWardStreetFeatureCommand(UpsertStreetFeatureRequest Request) : IRequest<StreetFeatureMutationResultDto>;

public sealed class CreateWardStreetFeatureCommandValidator : AbstractValidator<CreateWardStreetFeatureCommand>
{
    public CreateWardStreetFeatureCommandValidator() => FeatureRules.Apply(this, x => x.Request);
}

public sealed class CreateWardStreetFeatureCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<CreateWardStreetFeatureCommand, StreetFeatureMutationResultDto>
{
    public async Task<StreetFeatureMutationResultDto> Handle(CreateWardStreetFeatureCommand request, CancellationToken ct) =>
        await service.CreateFeatureAsync(await actorContext.RequireAsync(ct), request.Request, ct);
}

public sealed record UpdateWardStreetFeatureCommand(int FeatureId, UpsertStreetFeatureRequest Request) : IRequest<StreetFeatureMutationResultDto>;

public sealed class UpdateWardStreetFeatureCommandValidator : AbstractValidator<UpdateWardStreetFeatureCommand>
{
    public UpdateWardStreetFeatureCommandValidator()
    {
        RuleFor(x => x.FeatureId).GreaterThan(0);
        FeatureRules.Apply(this, x => x.Request);
        RuleFor(x => x.Request.VersionToken).NotEmpty();
    }
}

public sealed class UpdateWardStreetFeatureCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<UpdateWardStreetFeatureCommand, StreetFeatureMutationResultDto>
{
    public async Task<StreetFeatureMutationResultDto> Handle(UpdateWardStreetFeatureCommand request, CancellationToken ct) =>
        await service.UpdateFeatureAsync(await actorContext.RequireAsync(ct), request.FeatureId, request.Request, ct);
}

public sealed record DeleteWardStreetFeatureCommand(int FeatureId, string VersionToken) : IRequest<Unit>;

public sealed class DeleteWardStreetFeatureCommandValidator : AbstractValidator<DeleteWardStreetFeatureCommand>
{
    public DeleteWardStreetFeatureCommandValidator()
    {
        RuleFor(x => x.FeatureId).GreaterThan(0);
        RuleFor(x => x.VersionToken).NotEmpty();
    }
}

public sealed class DeleteWardStreetFeatureCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<DeleteWardStreetFeatureCommand, Unit>
{
    public async Task<Unit> Handle(DeleteWardStreetFeatureCommand request, CancellationToken ct)
    {
        await service.DeleteFeatureAsync(await actorContext.RequireAsync(ct), request.FeatureId, request.VersionToken, ct);
        return Unit.Value;
    }
}
#endregion

#region WardCompliancePolicy (Phase A)
public sealed record GetWardCompliancePolicyQuery : IRequest<WardCompliancePolicyDto>;

public sealed class GetWardCompliancePolicyQueryHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<GetWardCompliancePolicyQuery, WardCompliancePolicyDto>
{
    public async Task<WardCompliancePolicyDto> Handle(GetWardCompliancePolicyQuery request, CancellationToken ct) =>
        await service.GetCompliancePolicyAsync(await actorContext.RequireAsync(ct), ct);
}

public sealed record UpsertWardCompliancePolicyCommand(UpsertWardCompliancePolicyRequest Request) : IRequest<WardCompliancePolicyDto>;

public sealed class UpsertWardCompliancePolicyCommandValidator : AbstractValidator<UpsertWardCompliancePolicyCommand>
{
    public UpsertWardCompliancePolicyCommandValidator()
    {
        RuleFor(x => x.Request.ViolationThresholdCount).GreaterThan(0)
            .When(x => x.Request.ViolationThresholdCount is not null)
            .WithMessage("Ngưỡng số lần vi phạm phải lớn hơn 0.");
        RuleFor(x => x.Request.ViolationWindowDays).GreaterThan(0)
            .When(x => x.Request.ViolationWindowDays is not null)
            .WithMessage("Cửa sổ thời gian phải lớn hơn 0 ngày.");
        RuleFor(x => x.Request.UnpaidPenaltyGraceDays).GreaterThan(0)
            .When(x => x.Request.UnpaidPenaltyGraceDays is not null)
            .WithMessage("Số ngày ân hạn phải lớn hơn 0.");
        RuleFor(x => x.Request)
            .Must(r => r.ViolationThresholdCount is null || r.ViolationWindowDays is not null)
            .WithName("ViolationWindowDays")
            .WithMessage("Đã nhập ngưỡng số lần vi phạm thì phải nhập cả cửa sổ thời gian.");
    }
}

public sealed class UpsertWardCompliancePolicyCommandHandler(IWardActorContext actorContext, IWardConfigurationService service)
    : IRequestHandler<UpsertWardCompliancePolicyCommand, WardCompliancePolicyDto>
{
    public async Task<WardCompliancePolicyDto> Handle(UpsertWardCompliancePolicyCommand request, CancellationToken ct) =>
        await service.UpsertCompliancePolicyAsync(await actorContext.RequireAsync(ct), request.Request, ct);
}
#endregion
