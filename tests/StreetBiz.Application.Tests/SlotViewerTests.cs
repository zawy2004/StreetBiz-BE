using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.SidewalkSlots.GetSlot;

namespace StreetBiz.Application.Tests;

/// <summary>
/// Which slots are the caller's own (rented, applied for, held). Only a vendor has any: anybody
/// else browsing the map, and a vendor account with no vendor row, gets none and costs no query.
/// </summary>
public sealed class SlotViewerTests
{
    private readonly Mock<ICurrentUser> user = new();
    private readonly Mock<IVendorRepository> vendors = new();
    private readonly Mock<ISidewalkSlotRepository> slots = new();

    private SlotViewer Viewer() => new(user.Object, vendors.Object, slots.Object);

    private void SignedInAs(string role, long userId = 7)
    {
        user.SetupGet(u => u.UserId).Returns(userId);
        user.SetupGet(u => u.RoleCode).Returns(role);
        user.SetupGet(u => u.IsAuthenticated).Returns(true);
    }

    [Fact]
    public async Task A_vendor_is_told_which_of_the_slots_are_theirs()
    {
        SignedInAs(RoleCodes.Vendor);
        vendors.Setup(v => v.GetVendorIdByUserAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync(100);
        slots.Setup(s => s.GetViewerRelationsAsync(100, It.Is<IReadOnlyCollection<long>>(ids => ids.SequenceEqual(new long[] { 1, 2 })), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<long, string> { [2] = SlotViewerRelations.Holding });

        var relations = await Viewer().RelationsAsync([1, 2], default);

        relations.Should().Equal(new Dictionary<long, string> { [2] = SlotViewerRelations.Holding });
    }

    [Theory]
    [InlineData(RoleCodes.WardAuthority)]
    [InlineData(RoleCodes.Customer)]
    public async Task Anyone_but_a_vendor_has_no_slots_of_their_own(string role)
    {
        SignedInAs(role);

        (await Viewer().RelationsAsync([1, 2], default)).Should().BeEmpty();
        slots.Verify(s => s.GetViewerRelationsAsync(It.IsAny<long>(), It.IsAny<IReadOnlyCollection<long>>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task A_vendor_account_without_a_vendor_row_has_none_either()
    {
        SignedInAs(RoleCodes.Vendor);
        vendors.Setup(v => v.GetVendorIdByUserAsync(7, It.IsAny<CancellationToken>())).ReturnsAsync((long?)null);

        (await Viewer().RelationsAsync([1], default)).Should().BeEmpty();
    }

    [Fact]
    public async Task No_slots_asked_about_means_no_query()
    {
        SignedInAs(RoleCodes.Vendor);

        (await Viewer().RelationsAsync([], default)).Should().BeEmpty();
        vendors.Verify(v => v.GetVendorIdByUserAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task One_slot_s_details_say_how_the_viewer_stands_to_it()
    {
        var row = new SlotRow(
            5, "NVL-05", 1, "Đường Nguyễn Văn Linh", 10, 16.06m, 108.22m, 2m, 3m, "ACTIVE", "WARD",
            30_000m, null, null, null, [], false, false, false, null, "Hộ Lan", null);
        slots.Setup(s => s.GetByIdAsync(5, It.IsAny<CancellationToken>())).ReturnsAsync(row);
        var viewer = new Mock<ISlotViewer>();
        viewer.Setup(v => v.RelationsAsync(It.Is<IReadOnlyCollection<long>>(ids => ids.Single() == 5), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<long, string> { [5] = SlotViewerRelations.Renting });

        var dto = await new GetSlotQueryHandler(slots.Object, viewer.Object).Handle(new GetSlotQuery(5), default);

        dto.ViewerRelation.Should().Be(SlotViewerRelations.Renting);
    }
}
