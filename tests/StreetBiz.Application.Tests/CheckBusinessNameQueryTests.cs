using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Features.VendorRegistration.CheckBusinessName;

namespace StreetBiz.Application.Tests;

/// <summary>Mẫu số 1 mục 1 checked as it is typed: the printed name, reserved words, the ward's names (HKD-04).</summary>
public sealed class CheckBusinessNameQueryTests
{
    private readonly Mock<ICurrentUser> user = new();
    private readonly Mock<IRegistrationRulesData> data = new();

    public CheckBusinessNameQueryTests()
    {
        user.SetupGet(u => u.UserId).Returns(7);
        data.Setup(d => d.GetPolicyAsync(10, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new WardRegistrationPolicy(true, false, ["TẬP ĐOÀN"]));
    }

    private CheckBusinessNameQueryHandler Handler() => new(user.Object, data.Object);

    [Fact]
    public async Task It_prints_the_name_as_the_form_does_and_says_the_ward_already_has_it()
    {
        data.Setup(d => d.IsNameTakenInWardAsync(10, "bún bò cô Ba", 5, It.IsAny<CancellationToken>())).ReturnsAsync(true);

        var result = await Handler().Handle(new CheckBusinessNameQuery("bún bò cô Ba", 10, 5), default);

        result.Should().Be(new BusinessNameCheckDto("HỘ KINH DOANH BÚN BÒ CÔ BA", null, true));
    }

    [Theory]
    [InlineData("Công ty bún bò", "CÔNG TY")]
    [InlineData("Tập đoàn bánh mì", "TẬP ĐOÀN")]
    public async Task It_names_a_reserved_or_ward_barred_word(string name, string word) =>
        (await Handler().Handle(new CheckBusinessNameQuery(name, 10, null), default)).ForbiddenWord.Should().Be(word);

    [Fact]
    public void A_name_and_a_ward_are_needed() =>
        new CheckBusinessNameQueryValidator().Validate(new CheckBusinessNameQuery("", 0, null)).Errors.Should().HaveCount(2);
}
