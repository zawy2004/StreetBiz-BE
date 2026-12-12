namespace StreetBiz.API.Controllers;

public sealed record SubmitOpenSlotApplicationRequest(
    long RegistrationId, long SlotId, int RequestedTermDays, bool CommitmentsAccepted);
/// <param name="LocationId">The business location the slot is next to; null = the head office (Bước 2).</param>
public sealed record SubmitAdjacentApplicationRequest(long RegistrationId, long SlotId, int RequestedTermDays, long? LocationId = null);
