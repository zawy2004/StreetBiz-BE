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
    int ActiveSessions);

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
    DateTime? CompletedAt);
