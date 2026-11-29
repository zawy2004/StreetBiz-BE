using Moq;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.DTOs.AdministrativeUnits;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Tests;

/// <summary>The officer's header names the ward itself, not its id.</summary>
public sealed class WardProfileTests
{
    private static Mock<IWardActorContext> Actor(int wardId)
    {
        var actor = new Mock<IWardActorContext>();
        actor.Setup(a => a.RequireAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WardActor(2, wardId, "Nguyễn Thị Hồng Vân", "Chủ tịch UBND phường"));
        return actor;
    }

    [Fact]
    public async Task Returns_the_name_of_the_officers_ward()
    {
        var units = new Mock<IAdministrativeUnitRepository>();
        units.Setup(u => u.ListWardsAsync(It.IsAny<CancellationToken>())).ReturnsAsync(
        [
            new WardDto(9, "Phường Thạch Thang", "Đà Nẵng"),
            new WardDto(10, "Phường Hải Châu 1", "Đà Nẵng"),
        ]);

        var profile = await new GetWardProfileQueryHandler(Actor(10).Object, units.Object).Handle(new GetWardProfileQuery(), default);

        Assert.Equal("Phường Hải Châu 1", profile.WardName);
        Assert.Equal(10, profile.WardId);
        Assert.Equal("Nguyễn Thị Hồng Vân", profile.Name);
        Assert.Equal("Chủ tịch UBND phường", profile.SanctionAuthorityTitle);
    }

    [Fact]
    public async Task Leaves_the_name_empty_for_a_ward_it_cannot_find()
    {
        var units = new Mock<IAdministrativeUnitRepository>();
        units.Setup(u => u.ListWardsAsync(It.IsAny<CancellationToken>())).ReturnsAsync([]);

        Assert.Null((await new GetWardProfileQueryHandler(Actor(99).Object, units.Object).Handle(new GetWardProfileQuery(), default)).WardName);
        Assert.Null((await new GetWardProfileQueryHandler(Actor(99).Object).Handle(new GetWardProfileQuery(), default)).WardName);
    }
}
