using StreetBiz.Application.Common.Exceptions;

namespace StreetBiz.Application.Features.WardSlots;

/// <param name="SanctionAuthorityTitle">From UserAccounts.sanction_authority_title: null unless this
/// officer may sign a WARD-13 sanction decision.</param>
public sealed record WardActor(long UserId, int WardId, string Name, string? SanctionAuthorityTitle = null);
public sealed record GeoPoint(double Latitude, double Longitude);
public sealed record GeocodeResult(string Label, GeoPoint Point);
public sealed record GeofenceResult(bool Inside, int WardId, string BoundaryVersion);
/// <summary>One evidence document attached to a case (REG-02). PRI-02: reviewer-only.</summary>
public sealed record WardDocument(string EvidenceType, string FileUrl, DateTime UploadedAt);

public sealed record WardCase(
    string Id, string Kind, string Title, string Status, string SlotCode,
    string Applicant, string Summary, GeoPoint? Location, string? EvidenceUrl,
    DateTime CreatedAt, string? Reason, string[] Blockers, string[] Actions,
    int? QueuePosition = null, string? ContractTerm = null, decimal? Outstanding = null,
    WardDocument[]? Documents = null, bool FastTrack = false, WardTransferDetail? Transfer = null);

/// <summary>
/// SIDE-08 / WARD-12: what the officer needs beside a transfer request to decide it -- the
/// contract being handed over (term, price, slot), both households, and what has been billed,
/// paid and is still owed on it.
/// </summary>
public sealed record WardTransferDetail(
    long ContractId,
    string ContractStatus,
    DateOnly StartDate,
    DateOnly EndDate,
    int TermDays,
    DateTime ContractCreatedAt,
    DateTime? AcceptedAt,
    WardTransferSlot Slot,
    WardTransferParty From,
    WardTransferParty To,
    WardTransferMoney Money,
    IReadOnlyList<WardTransferInstalment> Instalments,
    int ViolationCount);

/// <summary>The slot as the zone prices and lays it out today.</summary>
public sealed record WardTransferSlot(
    long SlotId,
    string SlotCode,
    string ZoneName,
    string? ZoneCode,
    double Latitude,
    double Longitude,
    decimal? WidthMeters,
    decimal? LengthMeters,
    decimal? BearingDegrees,
    TimeOnly? OpenFrom,
    TimeOnly? OpenTo,
    string? BusinessCategory,
    string RentalMode,
    decimal PricePerDay,
    decimal MonthlyPrice,
    bool PriceSetForSlot);

/// <summary>One side of the transfer: the account and its latest approved registration in this ward.</summary>
public sealed record WardTransferParty(
    long VendorId,
    string? FullName,
    string? Phone,
    string? BusinessName,
    string? VendorType,
    string? RegistrationStatus,
    string? BusinessAddress);

/// <summary>The contract's current fee schedule and its unpaid fines, in VND.</summary>
public sealed record WardTransferMoney(
    decimal FeesBilled,
    decimal FeesPaid,
    decimal FeesOutstanding,
    int OverdueInstalments,
    decimal Deposit,
    decimal PenaltiesUnpaid);

public sealed record WardTransferInstalment(DateOnly DueDate, decimal Amount, decimal DepositAmount, string Status);
public sealed record CasePage(IReadOnlyList<WardCase> Items, int Page, bool HasMore);
public sealed record ReviewDecision(string Decision, string Reason, string ExpectedStatus);

public interface IWardActorResolver
{
    Task<WardActor?> ResolveAsync(long userId, CancellationToken ct);
}

public interface IWardSlots
{
    Task<CasePage> ListAsync(WardActor actor, string kind, int page, CancellationToken ct);
    Task<WardCase> GetAsync(WardActor actor, string kind, long id, CancellationToken ct);
    Task<WardCase> DecideAsync(WardActor actor, string kind, long id, ReviewDecision decision, CancellationToken ct);
    Task<WardCase> PinAsync(WardActor actor, long id, GeoPoint point, CancellationToken ct);
    /// <summary>The contract a transfer request in the officer's ward hands over; not found otherwise.</summary>
    Task<long> TransferContractIdAsync(WardActor actor, long transferId, CancellationToken ct);
}

public interface IGeolocation
{
    GeofenceResult Verify(int wardId, GeoPoint point);
}

public sealed class WardException(int status, string code, string message) : AppException(message)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public override int StatusCode => Status;
    public override string ErrorCode => Code;
}

public static class WardRules
{
    public static void Coordinates(GeoPoint point)
    {
        if (!double.IsFinite(point.Latitude) || !double.IsFinite(point.Longitude) ||
            point.Latitude is < -90 or > 90 || point.Longitude is < -180 or > 180)
            throw new WardException(400, "invalid_coordinates", "Tọa độ không hợp lệ.");
    }

    public static void Decision(ReviewDecision decision)
    {
        if (string.IsNullOrWhiteSpace(decision.Reason) || decision.Reason.Trim().Length > 500)
            throw new WardException(400, "invalid_reason", "Nhập lý do quyết định từ 1 đến 500 ký tự.");
        if (string.IsNullOrWhiteSpace(decision.ExpectedStatus))
            throw new WardException(400, "missing_status", "Thiếu trạng thái hồ sơ đang xem.");
    }

    public static void Conflict(string message) => throw new WardException(409, "review_conflict", message);
    public static void NotFound() => throw new WardException(404, "not_found", "Không tìm thấy hồ sơ trong phường của bạn.");
}
