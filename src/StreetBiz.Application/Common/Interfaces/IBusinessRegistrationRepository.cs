using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Common.Interfaces;

public interface IBusinessRegistrationRepository
{
    /// <summary>True when the vendor has a SUBMITTED/UNDER_REVIEW registration other than <paramref name="excludeRegistrationId"/>.</summary>
    Task<bool> HasActivePendingAsync(long vendorId, CancellationToken cancellationToken, long? excludeRegistrationId = null);

    /// <summary>Bước 7: who files (and whether the household head confirmed) and the food safety facts.</summary>
    Task<RegistrationFilingParty?> GetFilingPartyAsync(long registrationId, CancellationToken cancellationToken) =>
        Task.FromResult<RegistrationFilingParty?>(null);
    Task<long> CreateAsync(long vendorId, NewBizRegistration data, CancellationToken cancellationToken);

    Task<BizRegistration?> GetByIdAsync(long registrationId, CancellationToken cancellationToken);
    Task<IReadOnlyList<BizRegistration>> ListByVendorAsync(long vendorId, CancellationToken cancellationToken);

    /// <summary>Updates editable fields and resets the status to SUBMITTED for re-review.</summary>
    Task UpdateAndResubmitAsync(long registrationId, NewBizRegistration data, CancellationToken cancellationToken);

    Task SetStatusAsync(long registrationId, string status, CancellationToken cancellationToken);

    /// <summary>
    /// Moves the registration to <paramref name="to"/> if the transition table allows it, in one
    /// conditional UPDATE. Returns false when another request changed the status first.
    /// Throws a domain-rule error for an illegal move.
    /// </summary>
    Task<bool> TryTransitionAsync(long registrationId, string to, CancellationToken cancellationToken);

    /// <summary>Audits a filing and notifies the ward officers (called once a draft becomes SUBMITTED).</summary>
    Task RecordSubmittedAsync(long registrationId, CancellationToken cancellationToken);

    Task<bool> IsEvidenceFileUsedAsync(string fileUrl, CancellationToken cancellationToken);

    Task<bool> RemoveEvidenceAsync(long registrationId, long evidenceId, CancellationToken cancellationToken);

    Task<long> AddEvidenceAsync(long registrationId, NewRegistrationEvidence evidence, CancellationToken cancellationToken);

    Task<IReadOnlyList<BizRegistrationEvidence>> ListEvidenceAsync(long registrationId, CancellationToken cancellationToken);

    /// <summary>True when an ACTIVE rental contract exists for this registration (blocks withdrawal, BR-16).</summary>
    Task<bool> HasActiveContractAsync(long registrationId, CancellationToken cancellationToken);

    /// <summary>BR-26 (SIDE-12/13): true when the vendor holds at least one APPROVED registration.</summary>
    Task<bool> HasApprovedRegistrationAsync(long vendorId, CancellationToken cancellationToken);

    /// <summary>
    /// BR-06: the vendor's live registration (any status but REJECTED, WITHDRAWN or TERMINATED,
    /// drafts included) other than <paramref name="excludeRegistrationId"/>, or null.
    /// </summary>
    Task<long?> FindLiveRegistrationAsync(long vendorId, CancellationToken cancellationToken, long? excludeRegistrationId = null);

    /// <summary>
    /// BR-06 lock (RegistrationIdentityClaims): while the registration is live it holds the
    /// identification numbers of its owner and members; once it ends it lets them go. The numbers
    /// are the table's primary key, so of two requests racing for one person only one commits.
    /// Throws a conflict (HKD-03) when another live registration holds one of the numbers.
    /// </summary>
    Task ClaimIdentitiesAsync(long registrationId, CancellationToken cancellationToken);

    /// <summary>
    /// One household business per person: true when the owner's CCCD on this registration, or the
    /// CCCD of one of its household members, already stands on another live registration (drafts
    /// included, any account; BR-06, Bước 2). <paramref name="memberIdNumbers"/> replaces the stored
    /// members' numbers when the caller is about to save new ones.
    /// </summary>
    Task<bool> HasHouseholdIdentityConflictAsync(
        long registrationId,
        IReadOnlyCollection<string?>? memberIdNumbers,
        CancellationToken cancellationToken);

    /// <summary>
    /// Separate, explicit consent to run AI-OCR on the registration's uploaded ID photo
    /// (biometric data). Luat Bao ve du lieu ca nhan 2025 / Nghi dinh 356/2025/ND-CP requires
    /// this to be its own affirmative action, not folded into a general terms checkbox.
    /// </summary>
    Task RecordBiometricConsentAsync(long registrationId, CancellationToken cancellationToken);

    /// <summary>
    /// PRI-02/PRI-07: true when an evidence file uploaded by <paramref name="ownerUserId"/> is
    /// attached to a registration in <paramref name="wardUnitId"/>, i.e. the ward officer
    /// reviewing that ward is entitled to open it.
    /// </summary>
    Task<bool> EvidenceBelongsToWardAsync(long ownerUserId, string fileUrl, int wardUnitId, CancellationToken cancellationToken);
}
