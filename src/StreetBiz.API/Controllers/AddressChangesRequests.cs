namespace StreetBiz.API.Controllers;

public sealed record RequestAddressChangeRequest(
    long RegistrationId,
    string NewAddress,
    decimal? NewLatitude,
    decimal? NewLongitude,
    long? ReleasedContractId,
    long? RequestedNewSlotId,
    // The business location that moves; null = the head office (Bước 2).
    long? LocationId = null);
