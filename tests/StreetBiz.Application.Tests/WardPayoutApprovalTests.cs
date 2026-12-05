using FluentAssertions;
using Moq;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Features.PayoutAccounts;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Tests;

/// <summary>
/// The ward's receiving account is changed with four eyes: an officer without sanction authority only
/// proposes keys; the Chairman/Vice-Chairman connects or approves them.
/// </summary>
public sealed class WardPayoutApprovalTests
{
    private static readonly DateTime Now = new(2026, 12, 4, 3, 0, 0, DateTimeKind.Utc);
    private static readonly PayeeChannelInfo Channel = new("MB Bank", "0123456789", "UBND PHUONG HAI CHAU", true);
    private static readonly ConnectPayoutAccountRequest Keys = new("client-123456", "api-key", "checksum-key");

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now);
    }

    private sealed class Wiring
    {
        public Mock<IPayeeAccountRepository> Payees { get; } = new();
        public Mock<IPayeeChannelGateway> Gateway { get; } = new();
        public Mock<ICredentialProtector> Protector { get; } = new();
        public Mock<IPayoutChangeRequestRepository> Changes { get; } = new();

        public Wiring()
        {
            Protector.SetupGet(x => x.IsConfigured).Returns(true);
            Protector.Setup(x => x.Protect(It.IsAny<string>())).Returns<string>(value => $"enc:{value}");
            Protector.Setup(x => x.Unprotect(It.IsAny<string>())).Returns<string>(value => value.Replace("enc:", ""));
            Gateway.Setup(x => x.WebhookUrlFor(It.IsAny<string>())).Returns<string>(token => $"https://api.example/cb/{token}");
            Gateway.Setup(x => x.VerifyChannelAsync(It.IsAny<PayeeCredentials>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Channel);
            Payees.Setup(x => x.SaveAsync(It.IsAny<SavePayeeAccount>(), It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PayeeAccountRow(9, "WARD", null, 10, "client-123456", "MB Bank", "0123456789",
                    "UBND PHUONG HAI CHAU", "tok", "ACTIVE", null, Now, Now, Now, Now, null));
        }

        public WardPayoutAccountHandlers Handlers(WardActor actor)
        {
            var context = new Mock<IWardActorContext>();
            context.Setup(x => x.RequireAsync(It.IsAny<CancellationToken>())).ReturnsAsync(actor);
            var service = new PayoutAccountService(Payees.Object, Gateway.Object, Protector.Object, new FixedClock(Now));
            return new WardPayoutAccountHandlers(context.Object, service, Changes.Object, Protector.Object, new FixedClock(Now));
        }
    }

    private static readonly WardActor Clerk = new(3, 10, "Cán bộ Lan");
    private static readonly WardActor Chairman = new(4, 10, "Ông Hùng", "Chủ tịch UBND Phường");

    private static PendingPayoutChangeRow Proposal(long requestedBy = 3) =>
        new(21, "client-123456", "enc:api-key", "enc:checksum-key", "MB Bank", "0123456789", "UBND PHUONG HAI CHAU",
            requestedBy, "Cán bộ Lan", Now.AddHours(-1));

    [Fact]
    public async Task An_officer_without_authority_only_proposes_the_keys_encrypted()
    {
        var w = new Wiring();
        NewPayoutChange? proposed = null;
        w.Changes.Setup(x => x.CreateAsync(It.IsAny<NewPayoutChange>(), Now, It.IsAny<CancellationToken>()))
            .Callback<NewPayoutChange, DateTime, CancellationToken>((change, _, _) => proposed = change)
            .ReturnsAsync(21);

        await w.Handlers(Clerk).Handle(new ConnectWardPayoutAccountCommand(Keys), default);

        proposed!.ApiKeyProtected.Should().Be("enc:api-key");
        proposed.ChecksumKeyProtected.Should().Be("enc:checksum-key");
        proposed.Info.AccountName.Should().Be("UBND PHUONG HAI CHAU");
        w.Payees.Verify(x => x.SaveAsync(It.IsAny<SavePayeeAccount>(), It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        w.Changes.Verify(x => x.NotifyOfficersAsync(10, 3, It.IsAny<string>(), It.IsAny<string>(), Now, It.IsAny<CancellationToken>(), true), Times.Once);
    }

    [Fact]
    public async Task The_chairman_connects_directly_and_every_officer_is_told()
    {
        var w = new Wiring();

        var dto = await w.Handlers(Chairman).Handle(new ConnectWardPayoutAccountCommand(Keys), default);

        dto.Connected.Should().BeTrue();
        w.Payees.Verify(x => x.SaveAsync(It.IsAny<SavePayeeAccount>(), 4, Now, It.IsAny<CancellationToken>()), Times.Once);
        w.Changes.Verify(x => x.CancelPendingAsync(10, Now, It.IsAny<CancellationToken>()), Times.Once);
        w.Changes.Verify(x => x.NotifyOfficersAsync(10, 4, It.IsAny<string>(), It.IsAny<string>(), Now, It.IsAny<CancellationToken>(), false), Times.Once);
    }

    [Fact]
    public async Task Approving_connects_the_proposed_keys_after_checking_them_again()
    {
        var w = new Wiring();
        w.Changes.Setup(x => x.GetPendingAsync(10, It.IsAny<CancellationToken>())).ReturnsAsync(Proposal());
        SavePayeeAccount? saved = null;
        w.Payees.Setup(x => x.SaveAsync(It.IsAny<SavePayeeAccount>(), 4, Now, It.IsAny<CancellationToken>()))
            .Callback<SavePayeeAccount, long, DateTime, CancellationToken>((a, _, _, _) => saved = a)
            .ReturnsAsync(new PayeeAccountRow(9, "WARD", null, 10, "client-123456", "MB Bank", "0123456789",
                "UBND PHUONG HAI CHAU", "tok", "ACTIVE", null, Now, Now, Now, Now, null));

        await w.Handlers(Chairman).Handle(new DecideWardPayoutChangeCommand(21, true, null), default);

        saved!.ApiKey.Should().Be("api-key");
        saved.ChecksumKey.Should().Be("checksum-key");
        w.Gateway.Verify(x => x.VerifyChannelAsync(It.IsAny<PayeeCredentials>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Once);
        w.Changes.Verify(x => x.DecideAsync(21, 4, true, null, Now, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Rejecting_keeps_the_current_account()
    {
        var w = new Wiring();
        w.Changes.Setup(x => x.GetPendingAsync(10, It.IsAny<CancellationToken>())).ReturnsAsync(Proposal());

        await w.Handlers(Chairman).Handle(new DecideWardPayoutChangeCommand(21, false, "Tên chủ tài khoản không phải của phường"), default);

        w.Payees.Verify(x => x.SaveAsync(It.IsAny<SavePayeeAccount>(), It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
        w.Changes.Verify(x => x.DecideAsync(21, 4, false, "Tên chủ tài khoản không phải của phường", Now, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Nobody_without_authority_and_never_the_proposer_may_decide()
    {
        var w = new Wiring();
        w.Changes.Setup(x => x.GetPendingAsync(10, It.IsAny<CancellationToken>())).ReturnsAsync(Proposal(requestedBy: 4));

        var byClerk = () => w.Handlers(Clerk).Handle(new DecideWardPayoutChangeCommand(21, true, null), default);
        var byProposer = () => w.Handlers(Chairman).Handle(new DecideWardPayoutChangeCommand(21, true, null), default);

        await byClerk.Should().ThrowAsync<ForbiddenException>();
        await byProposer.Should().ThrowAsync<ForbiddenException>();
        w.Payees.Verify(x => x.SaveAsync(It.IsAny<SavePayeeAccount>(), It.IsAny<long>(), It.IsAny<DateTime>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task The_account_shows_the_waiting_proposal_and_whether_the_viewer_may_decide()
    {
        var w = new Wiring();
        w.Changes.Setup(x => x.GetPendingAsync(10, It.IsAny<CancellationToken>())).ReturnsAsync(Proposal());

        var asChairman = await w.Handlers(Chairman).Handle(new GetWardPayoutAccountQuery(), default);
        var asClerk = await w.Handlers(Clerk).Handle(new GetWardPayoutAccountQuery(), default);

        asChairman.PendingChange!.CanDecide.Should().BeTrue();
        asChairman.PendingChange.AccountNumberMasked.Should().Be("••••••6789");
        asClerk.PendingChange!.CanDecide.Should().BeFalse();
    }

    [Fact]
    public void A_rejection_needs_a_reason()
    {
        var validator = new DecideWardPayoutChangeCommandValidator();

        validator.Validate(new DecideWardPayoutChangeCommand(21, true, null)).IsValid.Should().BeTrue();
        validator.Validate(new DecideWardPayoutChangeCommand(21, false, " ")).IsValid.Should().BeFalse();
    }
}
