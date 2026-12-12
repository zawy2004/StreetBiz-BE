using StreetBiz.Application.Common.Models;
using StreetBiz.Application.DTOs.Sidewalk;

namespace StreetBiz.Application.Common.Interfaces;

public interface IRentalContractRepository
{
    /// <summary>BR-12: true when the registration already holds an ACTIVE storefront-adjacent contract.</summary>
    Task<bool> HasActiveAdjacentContractAsync(long registrationId, CancellationToken cancellationToken);

    /// <summary>BR-12 per business location (Bước 2): true when the location already holds an ACTIVE adjacent contract.</summary>
    Task<bool> HasActiveAdjacentContractAtLocationAsync(long locationId, CancellationToken cancellationToken);

    Task<IReadOnlyList<RentalContractRow>> ListByVendorAsync(long vendorId, string? status, CancellationToken cancellationToken);

    Task<RentalContractRow?> GetByIdAsync(long contractId, CancellationToken cancellationToken);

    /// <summary>The ground the contract lets, with its neighbours and landmarks.</summary>
    Task<SlotSurveyDto?> GetSlotSurveyAsync(long contractId, CancellationToken cancellationToken);

    /// <summary>What the printed contract fills in (the ward, the household, the slot, the fees); null when no such contract.</summary>
    Task<RentalContractDocumentData?> GetDocumentDataAsync(long contractId, CancellationToken cancellationToken);

    /// <summary>True when the contract has an OVERDUE fee item or an UNPAID penalty (blocks SIDE-07 return).</summary>
    Task<bool> HasOutstandingDebtAsync(long contractId, CancellationToken cancellationToken);

    /// <summary>
    /// SIDE-07: marks the contract CANCELLED and frees its slot back to AVAILABLE. Throws a
    /// typed AppException (via SqlErrorTranslator) if TR_RentalContracts_NoCancelWithDebt fires
    /// despite the caller's own pre-check, e.g. under a race with a fee just turning OVERDUE.
    /// </summary>
    Task CancelAsync(long contractId, long cancelledByUserId, string? reason, CancellationToken cancellationToken);

    /// <summary>
    /// Closes every contract whose last day is before <paramref name="today"/>: EXPIRED, slot back to
    /// AVAILABLE, vendor told. One with a renewal request still waiting for the ward keeps its slot until
    /// the ward decides. Returns how many were closed; safe to run again.
    /// </summary>
    Task<int> ExpireEndedAsync(DateOnly today, CancellationToken cancellationToken);
}
