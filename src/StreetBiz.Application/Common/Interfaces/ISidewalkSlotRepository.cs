using StreetBiz.Application.Common.Geo;
using StreetBiz.Application.Common.Models;

namespace StreetBiz.Application.Common.Interfaces;

public interface ISidewalkSlotRepository
{
    /// <summary>
    /// AVAILABLE ward-defined slots, plus vendor-proposed slots already APPROVED by a ward
    /// officer (SIDE-01). A pending or rejected proposal never appears here.
    /// </summary>
    Task<IReadOnlyList<SlotRow>> SearchAsync(SlotSearchArea area, CancellationToken cancellationToken);

    Task<SlotRow?> GetByIdAsync(long slotId, CancellationToken cancellationToken);

    /// <summary>
    /// Which of <paramref name="slotIds"/> are the vendor's own, and how (a
    /// <see cref="Security.SlotViewerRelations"/> value). Slots that are not theirs are left out.
    /// </summary>
    Task<IReadOnlyDictionary<long, string>> GetViewerRelationsAsync(
        long vendorId, IReadOnlyCollection<long> slotIds, CancellationToken cancellationToken);

    Task<bool> ZoneExistsAsync(int zoneId, CancellationToken cancellationToken);

    /// <summary>
    /// SIDE-11: inserts a VENDOR_PROPOSED slot pending WARD-16 review. Throws a typed
    /// AppException (via SqlErrorTranslator) if <paramref name="slotCode"/> collides.
    /// </summary>
    Task<long> ProposeAsync(long registrationId, NewSlotProposal proposal, string slotCode, CancellationToken cancellationToken);

    /// <summary>
    /// Every slot inside the box, whatever its zone, status or source, except rejected proposals:
    /// what a new proposal must not land on (SIDE-11).
    /// </summary>
    Task<IReadOnlyList<SlotFootprintRow>> ListFootprintsInAsync(SlotSearchArea area, CancellationToken cancellationToken);

    /// <summary>The zone's street centre lines, which orient a slot with no bearing of its own.</summary>
    Task<IReadOnlyList<StreetStretch>> ListZoneStretchesAsync(int zoneId, CancellationToken cancellationToken);

    Task<SlotProposalRow?> GetProposalByIdAsync(long slotId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SlotProposalRow>> ListProposalsByVendorAsync(long vendorId, CancellationToken cancellationToken);
}
