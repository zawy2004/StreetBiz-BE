namespace StreetBiz.Application.DTOs.PlatformAdministration;

/// <summary>A ward officer account. The phone number is shown in full: it is the officer's work sign-in, provisioned here.</summary>
public sealed record PlatformOfficerDto(
    long UserId,
    string? FullName,
    string PhoneNumber,
    int? WardUnitId,
    string? WardName,
    string AccountStatus,
    string? SanctionAuthorityTitle,
    DateTime CreatedAt,
    DateTime? LastLoginAt,
    int ActiveSessions)
{
    /// <summary>Bước 5: the officer's functions in the registration procedure (RECEPTION, SPECIALIST, APPROVER).</summary>
    public IReadOnlyList<string> Functions { get; init; } = [];
}

/// <summary>Returned once, when an officer account is created or its password reset; the temporary password is never stored in clear.</summary>
public sealed record PlatformOfficerCredentialDto(PlatformOfficerDto Officer, string TemporaryPassword);

public sealed record PlatformRefundDto(
    long RefundId,
    long OrderId,
    string OrderCode,
    string? CustomerName,
    string StorefrontName,
    decimal Amount,
    string RefundReason,
    long? ComplaintId,
    string Provider,
    string Status,
    string? Reference,
    DateTime RequestedAt,
    DateTime? CompletedAt,
    /// <summary>payOS: the household refunds by hand, so the administrator only follows it.</summary>
    bool RefundedByHousehold,
    /// <summary>payOS, still owed: when the household's time runs out (a "not received" restarts it).</summary>
    DateTime? DueAt,
    bool Overdue,
    DateTime? CustomerConfirmedAt,
    DateTime? DisputedAt,
    string? DisputeNote);

/// <summary>One audit entry. The actor's phone is masked; the details are the JSON the module wrote (trimmed if very long).</summary>
public sealed record AuditLogDto(
    long AuditId,
    DateTime CreatedAt,
    long ActorUserId,
    string? ActorName,
    string ActorMaskedPhone,
    string ActorRole,
    string? ActorWardName,
    string Action,
    string EntityType,
    long EntityId,
    string? Details);

public sealed record AuditFacetDto(string Value, int Count);

public sealed record AuditLogFacetsDto(IReadOnlyList<AuditFacetDto> Actions, IReadOnlyList<AuditFacetDto> EntityTypes);
