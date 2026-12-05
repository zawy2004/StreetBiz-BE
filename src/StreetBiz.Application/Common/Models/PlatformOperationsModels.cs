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
    int ActiveSessions);

public sealed record NewOfficer(
    string PhoneNumber,
    string FullName,
    int WardUnitId,
    string? SanctionAuthorityTitle,
    string PasswordHash);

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
    DateTime? CompletedAt);

public enum RefundMarkOutcome
{
    Updated,
    NotFound,
    Conflict,
}

public sealed record RefundMarkResult(RefundMarkOutcome Outcome, PlatformRefundRow? Refund);
