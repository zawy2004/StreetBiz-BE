using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.PlatformAdministration;

namespace StreetBiz.Application.Tests;

/// <summary>Ward officer accounts and the order refund queue, as the platform administrator works them.</summary>
public sealed class PlatformOperationsUseCaseTests
{
    private static readonly DateTime Now = new(2026, 12, 5, 8, 0, 0, DateTimeKind.Utc);
    private readonly Mock<IPlatformAdministrationRepository> repository = new();
    private readonly Mock<IPasswordHasher> hasher = new();
    private static readonly char[] Ambiguous = ['0', 'O', 'o', '1', 'l', 'I'];

    private static Mock<IPlatformAdminContext> AdminContext()
    {
        var actor = new Mock<IPlatformAdminContext>();
        actor.Setup(x => x.RequireAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlatformAdminActor(7, "Admin"));
        return actor;
    }

    private static PlatformOfficerRow Officer(string? title = null) => new(
        11, "Cán bộ", "0911222333", 1, "Phường Hải Châu", AccountStatuses.Active, title, Now, null, 0);

    [Fact]
    public void A_temporary_password_meets_the_password_rule_and_is_not_repeated()
    {
        var passwords = Enumerable.Range(0, 200).Select(_ => TemporaryPasswords.Create()).ToList();

        passwords.Should().OnlyContain(p => AuthValidationRules.PasswordRegex().IsMatch(p));
        passwords.Should().OnlyContain(p => p.IndexOfAny(Ambiguous) < 0);
        passwords.Distinct().Should().HaveCount(passwords.Count);
    }

    [Fact]
    public async Task Creating_an_officer_hashes_a_fresh_temporary_password_and_returns_it_once()
    {
        hasher.Setup(x => x.Hash(It.IsAny<string>())).Returns<string>(p => $"hash:{p}");
        NewOfficer? sent = null;
        repository.Setup(x => x.CreateOfficerAsync(It.IsAny<NewOfficer>(), 7, It.IsAny<CancellationToken>()))
            .Callback<NewOfficer, long, CancellationToken>((officer, _, _) => sent = officer)
            .ReturnsAsync(new OfficerChangeResult(OfficerChangeOutcome.Updated, Officer()));

        var result = await new CreatePlatformOfficerCommandHandler(AdminContext().Object, repository.Object, hasher.Object)
            .Handle(new CreatePlatformOfficerCommand("+84911222333", "  Cán bộ ", 1, "   "), default);

        sent!.PhoneNumber.Should().Be("0911222333");
        sent.FullName.Should().Be("Cán bộ");
        sent.SanctionAuthorityTitle.Should().BeNull();
        sent.PasswordHash.Should().Be($"hash:{result.TemporaryPassword}");
        result.Officer.PhoneNumber.Should().Be("0911222333");
    }

    [Theory]
    [InlineData(OfficerChangeOutcome.PhoneTaken, typeof(ConflictException))]
    [InlineData(OfficerChangeOutcome.WardNotFound, typeof(DomainRuleException))]
    public async Task A_refused_officer_creation_maps_to_the_right_error(OfficerChangeOutcome outcome, Type expected)
    {
        hasher.Setup(x => x.Hash(It.IsAny<string>())).Returns("hash");
        repository.Setup(x => x.CreateOfficerAsync(It.IsAny<NewOfficer>(), 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OfficerChangeResult(outcome, null));

        var act = () => new CreatePlatformOfficerCommandHandler(AdminContext().Object, repository.Object, hasher.Object)
            .Handle(new CreatePlatformOfficerCommand("0911222333", "Cán bộ", 1, null), default);

        (await act.Should().ThrowAsync<Exception>()).Which.Should().BeOfType(expected);
    }

    [Fact]
    public async Task A_password_reset_of_an_unknown_officer_is_not_found()
    {
        hasher.Setup(x => x.Hash(It.IsAny<string>())).Returns("hash");
        repository.Setup(x => x.ResetOfficerPasswordAsync(5, "hash", 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OfficerChangeResult(OfficerChangeOutcome.NotFound, null));

        var act = () => new ResetOfficerPasswordCommandHandler(AdminContext().Object, repository.Object, hasher.Object)
            .Handle(new ResetOfficerPasswordCommand(5), default);

        await act.Should().ThrowAsync<NotFoundException>();
    }

    [Fact]
    public async Task A_blank_sanction_title_withdraws_the_authority()
    {
        repository.Setup(x => x.SetSanctionAuthorityAsync(11, null, 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OfficerChangeResult(OfficerChangeOutcome.Updated, Officer()));

        var result = await new SetOfficerSanctionAuthorityCommandHandler(AdminContext().Object, repository.Object)
            .Handle(new SetOfficerSanctionAuthorityCommand(11, "  "), default);

        result.SanctionAuthorityTitle.Should().BeNull();
        repository.VerifyAll();
    }

    [Theory]
    [InlineData("", "ACTIVE", "x", 1)]
    [InlineData("0911222333", "", "x", 1)]
    [InlineData("12345", "Tên", "x", 1)]
    [InlineData("0911222333", "Tên", "x", 0)]
    public void An_officer_needs_a_valid_phone_name_and_ward(string phone, string name, string _, int ward)
    {
        new CreatePlatformOfficerCommandValidator()
            .Validate(new CreatePlatformOfficerCommand(phone, name, ward, null))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Recording_a_refund_trims_the_reference_and_a_stale_one_is_a_conflict()
    {
        var row = new PlatformRefundRow(1, 2, "ORD-2", "Khách", "Quán", 10_000, "ORDER_REJECTED", null, "MOMO",
            PlatformRefundStatuses.Success, "FT1", Now, Now, null, null, null);
        repository.Setup(x => x.MarkRefundCompletedAsync(1, "PENDING", "FT1", 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RefundMarkResult(RefundMarkOutcome.Updated, row));
        repository.Setup(x => x.MarkRefundCompletedAsync(2, "PENDING", "FT2", 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RefundMarkResult(RefundMarkOutcome.Conflict, null));
        repository.Setup(x => x.MarkRefundCompletedAsync(3, "PENDING", "FT3", 7, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RefundMarkResult(RefundMarkOutcome.HouseholdRefunds, null));
        var handler = new MarkRefundCompletedCommandHandler(AdminContext().Object, repository.Object, TimeProvider.System);

        var done = await handler.Handle(new MarkRefundCompletedCommand(1, " FT1 ", "PENDING"), default);
        var stale = () => handler.Handle(new MarkRefundCompletedCommand(2, "FT2", "PENDING"), default);

        var payOs = () => handler.Handle(new MarkRefundCompletedCommand(3, "FT3", "PENDING"), default);

        done.Status.Should().Be(PlatformRefundStatuses.Success);
        done.RefundedByHousehold.Should().BeFalse();
        await stale.Should().ThrowAsync<ConflictException>();
        await payOs.Should().ThrowAsync<DomainRuleException>()
            .WithMessage(PlatformOperationsMessages.RefundByHousehold);
    }

    [Fact]
    public async Task A_payOS_refund_is_followed_with_its_household_deadline_and_flagged_once_overdue()
    {
        var requested = new DateTime(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);
        PlatformRefundRow Row(long id, DateTime? disputedAt) => new(
            id, 2, "ORD-2", "Khách", "Quán", 10_000, "ORDER_REJECTED", null, PaymentProviders.PayOs,
            PlatformRefundStatuses.Pending, null, requested, null, null, disputedAt, disputedAt is null ? null : "Chưa thấy");
        repository.Setup(x => x.ListRefundsAsync("PENDING", 1, 20, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PlatformPage<PlatformRefundRow>([Row(1, null), Row(2, requested.AddDays(3))], 1, 20, 2));
        var clock = new Mock<TimeProvider>();
        clock.Setup(x => x.GetUtcNow()).Returns(new DateTimeOffset(requested.AddDays(4)));

        var page = await new ListPlatformRefundsQueryHandler(AdminContext().Object, repository.Object, clock.Object)
            .Handle(new ListPlatformRefundsQuery("pending"), default);

        var late = page.Items[0];
        late.RefundedByHousehold.Should().BeTrue();
        late.DueAt.Should().Be(requested.AddDays(3));
        late.Overdue.Should().BeTrue();
        // A "not received" restarts the household's three days.
        page.Items[1].DueAt.Should().Be(requested.AddDays(6));
        page.Items[1].Overdue.Should().BeFalse();
    }

    [Theory]
    [InlineData("", "PENDING")]
    [InlineData("FT", "PENDING")]
    [InlineData("FT123", "SUCCESS")]
    public void A_refund_record_needs_a_reference_and_a_pending_refund(string reference, string expected)
    {
        new MarkRefundCompletedCommandValidator()
            .Validate(new MarkRefundCompletedCommand(1, reference, expected))
            .IsValid.Should().BeFalse();
    }
}
