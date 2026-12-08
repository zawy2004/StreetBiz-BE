using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.RentalContracts.GetContractDocument;

namespace StreetBiz.Application.Tests;

/// <summary>SIDE-05: downloading one's own rental contract as a .docx.</summary>
public sealed class RentalContractDocumentHandlerTests
{
    private const long ContractId = 50;
    private const long OwnerVendorId = 70;

    private readonly Mock<IVendorContext> vendorContext = new();
    private readonly Mock<IRentalContractRepository> contracts = new();
    private readonly Mock<IRentalContractDocumentGenerator> generator = new();

    internal static RentalContractDocumentData Data(long vendorId) => new(
        ContractId, vendorId, ContractStatuses.Active, new DateOnly(2026, 12, 1), new DateOnly(2027, 2, 28), 90,
        new DateTime(2026, 11, 30, 3, 0, 0, DateTimeKind.Utc),
        new RentalContractLessor("Phường Hải Châu", "Nguyễn Văn A", "Phó Chủ tịch", "0236000000", "123456", "UBND PHUONG HAI CHAU", "Vietcombank"),
        new RentalContractLessee("Bánh mì Cô Ba", "Trần Thị Ba", new DateOnly(1985, 4, 12), "FEMALE", "CCCD", "048185000123",
            new DateOnly(2021, 6, 1), "Cục Cảnh sát QLHC về TTXH", "12 Lê Duẩn", null, "0905000000", null, "Bán bánh mì"),
        new RentalContractSlot("HC-01", "Bạch Đằng", "BD", "Trần Phú", "Lê Lợi", 16.0610m, 108.2180m, 2m, 3m,
            new TimeOnly(6, 0), new TimeOnly(22, 0), true, false, true, null, "Quyết định 12/QĐ-UBND", null),
        new ZonePricing(30000m, 900000m, RentalModes.Standard, 5m),
        false,
        [new FeeComponentRow(1, "Phí vệ sinh", FeeBases.PerTerm, 50000m, 1)],
        [new RentalContractInstalment(new DateOnly(2026, 12, 1), 1_450_000m, 500_000m)],
        new DateTime(2026, 11, 20, 2, 0, 0, DateTimeKind.Utc));

    private GetContractDocumentQueryHandler Handler() =>
        new(vendorContext.Object, contracts.Object, generator.Object, TimeProvider.System);

    [Fact]
    public async Task The_owner_gets_a_docx_named_after_the_contract()
    {
        vendorContext.Setup(v => v.RequireVendorIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(OwnerVendorId);
        contracts.Setup(c => c.GetDocumentDataAsync(ContractId, It.IsAny<CancellationToken>())).ReturnsAsync(Data(OwnerVendorId));
        generator.Setup(g => g.BuildDocx(It.IsAny<RentalContractDocumentData>(), It.IsAny<DateTime>())).Returns([1, 2, 3]);

        var file = await Handler().Handle(new GetContractDocumentQuery(ContractId), default);

        file.FileName.Should().Be("HopDongThueO_50.docx");
        file.ContentType.Should().Be(GetContractDocumentQueryHandler.ContentType);
        file.Content.Should().Equal(1, 2, 3);
    }

    [Fact]
    public async Task Another_households_contract_is_forbidden()
    {
        vendorContext.Setup(v => v.RequireVendorIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(OwnerVendorId + 1);
        contracts.Setup(c => c.GetDocumentDataAsync(ContractId, It.IsAny<CancellationToken>())).ReturnsAsync(Data(OwnerVendorId));

        await FluentActions.Awaiting(() => Handler().Handle(new GetContractDocumentQuery(ContractId), default))
            .Should().ThrowAsync<ForbiddenException>();
        generator.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task A_missing_contract_is_a_404()
    {
        vendorContext.Setup(v => v.RequireVendorIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(OwnerVendorId);
        contracts.Setup(c => c.GetDocumentDataAsync(ContractId, It.IsAny<CancellationToken>()))
            .ReturnsAsync((RentalContractDocumentData?)null);

        await FluentActions.Awaiting(() => Handler().Handle(new GetContractDocumentQuery(ContractId), default))
            .Should().ThrowAsync<NotFoundException>();
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void The_contract_id_must_be_positive(long id, bool valid) =>
        new GetContractDocumentQueryValidator().Validate(new GetContractDocumentQuery(id)).IsValid.Should().Be(valid);
}
