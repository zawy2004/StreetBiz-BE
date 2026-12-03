using Moq;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.DTOs.AdministrativeUnits;
using StreetBiz.Application.Features.Chatbot;

namespace StreetBiz.Application.Tests;

public class ChatbotSlotSuggestionsTests
{
    private const string Question = "Tôi ở phường Hải Châu gợi ý tôi một ô thuê phù hợp với tôi";

    [Fact]
    public async Task Vendor_gets_one_available_slot_in_requested_ward_and_its_detail_link()
    {
        var units = new Mock<IAdministrativeUnitRepository>();
        units.Setup(x => x.ListWardsAsync(default)).ReturnsAsync([new WardDto(10, "Phường Hải Châu", null)]);
        var slots = new Mock<ISidewalkSlotRepository>(MockBehavior.Strict);
        var available = new SlotRow(17, "NVL-17", 5, "Nguyễn Văn Linh", 10, 16, 108, 2, 3, "AVAILABLE",
            "WARD_DEFINED", 30000, null, null, null, [], true, true, false, null, null, null);
        slots.Setup(x => x.SearchAsync(new SlotSearchArea(null, null, null, null, 10, null, false), default))
            .ReturnsAsync([available with { SlotId = 1, HoldExpiresAt = DateTime.UtcNow.AddHours(1) },
                available with { SlotId = 2, SlotStatus = "PENDING_APPLICATION" }, available]);
        var clock = new Mock<IDateTimeProvider>();
        clock.SetupGet(x => x.UtcNow).Returns(DateTime.UtcNow);
        var handler = new RecommendSlotsHandler(units.Object, slots.Object, clock.Object);
        using var fixture = new ChatbotServiceTests.Fixture();
        fixture.Actors.Setup(x => x.RequireAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new ChatbotActor(1, 2, "VENDOR", null, 1));
        fixture.Sender.Setup(x => x.Send(It.IsAny<RecommendSlotsQuery>(), It.IsAny<CancellationToken>()))
            .Returns((RecommendSlotsQuery q, CancellationToken _) => handler.Handle(q, default));
        var answer = (await fixture.Service().SendAsync("conversation", fixture.Request with { Content = Question }, default)).AssistantMessage;
        var card = Assert.Single(answer.Cards);
        Assert.Contains("NVL-17", card.Title);
        Assert.Contains(answer.Actions, a => a.Id == card.ActionId && a.Route == "/vendor/slots/17");
        Assert.False(ChatbotIntent.WantsAvailableSlot("VENDOR", "Xem các đơn thuê ô của tôi"));
    }
}
