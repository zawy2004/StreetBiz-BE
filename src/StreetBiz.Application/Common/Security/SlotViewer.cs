using StreetBiz.Application.Common.Interfaces;

namespace StreetBiz.Application.Common.Security;

/// <summary>Which slots the caller of the slot map holds, has applied for or rents.</summary>
public interface ISlotViewer
{
    /// <summary>
    /// The caller's own slots among <paramref name="slotIds"/>, keyed by slot id with a
    /// <see cref="SlotViewerRelations"/> value. Empty for anyone who is not a vendor.
    /// </summary>
    Task<IReadOnlyDictionary<long, string>> RelationsAsync(IReadOnlyCollection<long> slotIds, CancellationToken cancellationToken);
}

/// <summary>
/// Browsing slots is open to every signed-in role, so this never refuses: a caller who is not a
/// vendor (or a vendor account with no vendor row) simply has no slots of their own.
/// </summary>
public sealed class SlotViewer(ICurrentUser currentUser, IVendorRepository vendors, ISidewalkSlotRepository slots) : ISlotViewer
{
    private static readonly IReadOnlyDictionary<long, string> None = new Dictionary<long, string>();

    public async Task<IReadOnlyDictionary<long, string>> RelationsAsync(
        IReadOnlyCollection<long> slotIds, CancellationToken cancellationToken)
    {
        if (slotIds.Count == 0 || currentUser.RoleCode != RoleCodes.Vendor || currentUser.UserId is not { } userId)
            return None;

        var vendorId = await vendors.GetVendorIdByUserAsync(userId, cancellationToken);
        return vendorId is { } id
            ? await slots.GetViewerRelationsAsync(id, slotIds, cancellationToken)
            : None;
    }
}
