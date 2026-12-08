using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Tests;

/// <summary>WARD-12: the officer reads the contract a transfer request hands over.</summary>
public sealed class WardTransferContractDocumentHandlerTests
{
    private static readonly WardActor Officer = new(2, 10, "Cán bộ");
    private readonly Mock<IWardActorContext> actor = new();
    private readonly Mock<IWardSlots> slots = new();
    private readonly Mock<IRentalContractRepository> contracts = new();
    private readonly Mock<IRentalContractDocumentGenerator> generator = new();

    public WardTransferContractDocumentHandlerTests() =>
        actor.Setup(a => a.RequireAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Officer);

    private GetWardTransferContractDocumentQueryHandler Handler() =>
        new(actor.Object, slots.Object, contracts.Object, generator.Object, TimeProvider.System);

    [Fact]
    public async Task The_officer_gets_the_contract_the_transfer_hands_over()
    {
        slots.Setup(s => s.TransferContractIdAsync(Officer, 4, It.IsAny<CancellationToken>())).ReturnsAsync(50);
        var data = RentalContractDocumentHandlerTests.Data(70);
        contracts.Setup(c => c.GetDocumentDataAsync(50, It.IsAny<CancellationToken>())).ReturnsAsync(data);
        generator.Setup(g => g.BuildDocx(data, It.IsAny<DateTime>())).Returns([1, 2, 3]);

        var file = await Handler().Handle(new GetWardTransferContractDocumentQuery(4), default);

        file.FileName.Should().Be("HopDongThueO_50.docx");
        file.Content.Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task A_transfer_outside_the_ward_never_reaches_the_contract()
    {
        slots.Setup(s => s.TransferContractIdAsync(Officer, 4, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new WardException(404, "not_found", "Không tìm thấy hồ sơ."));

        await Assert.ThrowsAsync<WardException>(() => Handler().Handle(new GetWardTransferContractDocumentQuery(4), default));
        contracts.Verify(c => c.GetDocumentDataAsync(It.IsAny<long>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void The_transfer_id_must_be_positive() =>
        new GetWardTransferContractDocumentQueryValidator().Validate(new GetWardTransferContractDocumentQuery(0)).IsValid.Should().BeFalse();
}
