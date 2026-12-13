namespace StreetBiz.Application.Common.Models;

/// <summary>
/// Everything the printed sidewalk-slot rental contract (hợp đồng thuê ô kinh doanh trên vỉa hè)
/// fills in, read from the database by the repository so
/// <see cref="IRentalContractDocumentGenerator"/> stays a pure formatter. Bên A is the ward
/// (the slot belongs to it and the rent is paid into its account); Bên B is the household
/// business holding the contract.
/// </summary>
public sealed record RentalContractDocumentData(
    long ContractId,
    long VendorId,
    string ContractStatus,
    DateOnly StartDate,
    DateOnly EndDate,
    int TermDays,
    /// <summary>When the ward approved the application and the contract came into being (UTC).</summary>
    DateTime SignedAt,
    RentalContractLessor Lessor,
    RentalContractLessee Lessee,
    RentalContractSlot Slot,
    ZonePricing Pricing,
    bool PriceSetForSlot,
    IReadOnlyList<FeeComponentRow> Components,
    /// <summary>The contract's current fee schedule, oldest instalment first; empty when none yet.</summary>
    IReadOnlyList<RentalContractInstalment> Instalments,
    /// <summary>When the household accepted the slot commitments with its application (UTC).</summary>
    DateTime? CommitmentsAcceptedAt,
    /// <summary>Điều 6 khoản 2 điểm c: so many sanction decisions in force within so many days, as
    /// written into the contract when it was signed; null when the ward had no threshold then.</summary>
    int? RevocationThresholdCount = null,
    int? RevocationThresholdDays = null);

/// <summary>Bên A: the ward, who represents it, and the account the rent is paid into: the ward's own
/// fee-collection account (the one payOS reports payments for), not the Treasury account fines go to.</summary>
public sealed record RentalContractLessor(
    string WardName,
    string? RepresentativeName,
    string? RepresentativeTitle,
    string? ContactPhone,
    string? AccountNumber,
    string? AccountName,
    string? BankName);

/// <summary>Bên B: the household business and its owner, as declared in its registration.</summary>
public sealed record RentalContractLessee(
    string BusinessName,
    string? OwnerFullName,
    DateOnly? OwnerDateOfBirth,
    string? OwnerGender,
    string? IdType,
    string? IdNumber,
    DateOnly? IdIssuedDate,
    string? IdIssuedPlace,
    string? PermanentAddress,
    string? ContactAddress,
    string? Phone,
    string? Email,
    string? BusinessLine);

/// <summary>The slot rented: where it is, its size, its hours and what it comes with.</summary>
public sealed record RentalContractSlot(
    string SlotCode,
    string ZoneName,
    string? ZoneCode,
    string? SegmentFrom,
    string? SegmentTo,
    decimal Latitude,
    decimal Longitude,
    decimal? WidthMeters,
    decimal? LengthMeters,
    TimeOnly? OpenFrom,
    TimeOnly? OpenTo,
    bool HasPower,
    bool HasWater,
    bool HasTrashBin,
    string? BusinessCategory,
    string? RegulationRef,
    string? FeeLegalBasis);

/// <summary>One instalment of the fee schedule; <c>Amount</c> includes <c>DepositAmount</c>.</summary>
public sealed record RentalContractInstalment(DateOnly DueDate, decimal Amount, decimal DepositAmount);

public interface IRentalContractDocumentGenerator
{
    /// <summary>The contract as a .docx; <paramref name="printedAtUtc"/> is stamped on the copy.</summary>
    byte[] BuildDocx(RentalContractDocumentData data, DateTime printedAtUtc);
}
