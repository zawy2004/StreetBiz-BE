namespace StreetBiz.Application.Common.Models;

/// <summary>A ward officer account as the platform administrator sees it.</summary>
public sealed record PlatformOfficerRow(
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
    /// <summary>Bước 5: RECEPTION/SPECIALIST/APPROVER held (empty = none recorded, which counts as all three).</summary>
    public IReadOnlyList<string> Functions { get; init; } = [];
}

public sealed record NewOfficer(
    string PhoneNumber,
    string FullName,
    int WardUnitId,
    string? SanctionAuthorityTitle,
    string PasswordHash,
    IReadOnlyList<string>? Functions = null);

public enum OfficerChangeOutcome
{
    Updated,
    NotFound,
    Conflict,
    PhoneTaken,
    WardNotFound,
}

public sealed record OfficerChangeResult(OfficerChangeOutcome Outcome, PlatformOfficerRow? Officer);

/// <summary>An order refund: raised automatically (order rejected or cancelled after payment) or by a complaint decision.</summary>
public sealed record PlatformRefundRow(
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
    DateTime? CustomerConfirmedAt,
    DateTime? DisputedAt,
    string? DisputeNote);

public enum RefundMarkOutcome
{
    Updated,
    NotFound,
    Conflict,
    /// <summary>A payOS order was paid into the household's own account: the household refunds and records it.</summary>
    HouseholdRefunds,
}

public sealed record RefundMarkResult(RefundMarkOutcome Outcome, PlatformRefundRow? Refund);

/// <summary>What the audit log page filters on; every field is optional.</summary>
public sealed record AuditLogFilter(
    long? ActorUserId,
    string? ActorRole,
    string? ActorSearch,
    string? Action,
    string? EntityType,
    long? EntityId,
    DateTime? FromUtc,
    DateTime? ToUtc,
    bool IncludeSignIns);

/// <summary>One audit row with who did it (name, role and, for an officer, their ward).</summary>
public sealed record AuditLogRow(
    long AuditId,
    DateTime CreatedAt,
    long ActorUserId,
    string? ActorName,
    string ActorPhone,
    string ActorRole,
    string? ActorWardName,
    string Action,
    string EntityType,
    long EntityId,
    string? Details);

public sealed record AuditFacetRow(string Value, int Count);

/// <summary>The action codes and entity types actually present, for the filter pickers.</summary>
public sealed record AuditLogFacets(IReadOnlyList<AuditFacetRow> Actions, IReadOnlyList<AuditFacetRow> EntityTypes);
