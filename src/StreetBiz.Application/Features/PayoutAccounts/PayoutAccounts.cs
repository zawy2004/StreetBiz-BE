using System.Security.Cryptography;
using FluentValidation;
using MediatR;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.Application.Features.PayoutAccounts;

/// <summary>
/// A receiving account as its owner sees it. The keys are never returned; the Client ID and the
/// bank account number are masked. <c>WebhookConfigured</c> is false when the server has no
/// public URL for payOS to call (local development): payments are then settled by asking payOS.
/// </summary>
public sealed record PayoutAccountDto(
    bool Connected,
    string? Status,
    string Provider,
    string? BankName,
    string? AccountNumberMasked,
    string? AccountName,
    string? ClientIdMasked,
    bool WebhookConfirmed,
    bool WebhookConfigured,
    DateTime? LastCheckedAt,
    string? LastError,
    DateTime? ConnectedAt,
    DateTime? UpdatedAt,
    PendingPayoutChangeDto? PendingChange = null);

/// <summary>The three keys of a payOS channel ("Kênh thanh toán" in my.payos.vn).</summary>
public sealed record ConnectPayoutAccountRequest(string ClientId, string ApiKey, string ChecksumKey);

/// <summary>Whose receiving account a request is about.</summary>
public sealed record PayoutOwner(string OwnerType, long? VendorId, int? WardId, long UserId);

/// <summary>Connects, checks and disconnects the receiving account of a household or a ward.</summary>
public sealed class PayoutAccountService(
    IPayeeAccountRepository payees,
    IPayeeChannelGateway channel,
    ICredentialProtector protector,
    TimeProvider clock)
{
    public const string ProviderName = "payOS";

    public async Task<PayoutAccountDto> GetAsync(PayoutOwner owner, CancellationToken cancellationToken) =>
        ToDto(await FindAsync(owner, cancellationToken));

    /// <summary>
    /// Asks payOS whether the keys work and which bank account they pay into, without saving them:
    /// what an officer proposes for the ward's account before it is approved.
    /// </summary>
    public async Task<PayeeChannelInfo> VerifyAsync(
        PayoutOwner owner, ConnectPayoutAccountRequest request, CancellationToken cancellationToken)
    {
        if (!protector.IsConfigured)
        {
            throw new DomainRuleException(
                "Máy chủ chưa cấu hình khoá mã hoá cho tài khoản nhận tiền (Payments:PayOs:CredentialKey). " +
                "Liên hệ quản trị viên.");
        }

        var existing = await FindAsync(owner, cancellationToken);
        var token = existing?.WebhookToken ?? NewWebhookToken();
        var credentials = new PayeeCredentials(
            existing?.PayeeAccountId ?? 0, request.ClientId.Trim(), request.ApiKey.Trim(), request.ChecksumKey.Trim());
        return await channel.VerifyChannelAsync(credentials, channel.WebhookUrlFor(token), cancellationToken);
    }

    public async Task<PayoutAccountDto> ConnectAsync(
        PayoutOwner owner, ConnectPayoutAccountRequest request, CancellationToken cancellationToken)
    {
        if (!protector.IsConfigured)
        {
            throw new DomainRuleException(
                "Máy chủ chưa cấu hình khoá mã hoá cho tài khoản nhận tiền (Payments:PayOs:CredentialKey). " +
                "Liên hệ quản trị viên.");
        }

        var existing = await FindAsync(owner, cancellationToken);
        // The token is kept across reconnects, so the URL registered on payOS stays the same.
        var token = existing?.WebhookToken ?? NewWebhookToken();
        var credentials = new PayeeCredentials(
            existing?.PayeeAccountId ?? 0, request.ClientId.Trim(), request.ApiKey.Trim(), request.ChecksumKey.Trim());
        var info = await channel.VerifyChannelAsync(credentials, channel.WebhookUrlFor(token), cancellationToken);

        var saved = await payees.SaveAsync(
            new SavePayeeAccount(
                owner.OwnerType, owner.VendorId, owner.WardId,
                credentials.ClientId, credentials.ApiKey, credentials.ChecksumKey, token, info),
            owner.UserId,
            clock.GetUtcNow().UtcDateTime,
            cancellationToken);
        return ToDto(saved);
    }

    /// <summary>
    /// Asks payOS again with the stored keys. Refused keys put the account in ERROR (shown in the
    /// answer, not thrown); keys accepted again bring an ERROR account back to ACTIVE.
    /// </summary>
    public async Task<PayoutAccountDto> CheckAsync(PayoutOwner owner, CancellationToken cancellationToken)
    {
        var account = await FindAsync(owner, cancellationToken)
            ?? throw new NotFoundException("Chưa kết nối tài khoản nhận tiền.");
        if (account.Status == PayeeAccountStatuses.Disabled)
        {
            throw new DomainRuleException("Tài khoản nhận tiền đã ngắt kết nối. Hãy kết nối lại.");
        }

        var credentials = await payees.GetCredentialsAsync(account.PayeeAccountId, cancellationToken)
            ?? throw new NotFoundException("Chưa kết nối tài khoản nhận tiền.");
        var now = clock.GetUtcNow().UtcDateTime;
        try
        {
            var info = await channel.VerifyChannelAsync(
                credentials, channel.WebhookUrlFor(account.WebhookToken), cancellationToken);
            await payees.MarkCheckedAsync(account.PayeeAccountId, info, now, cancellationToken);
        }
        catch (PayeeChannelException exception) when (exception.Unauthorized)
        {
            await payees.MarkErrorAsync(account.PayeeAccountId, exception.Message, now, cancellationToken);
        }

        return ToDto(await FindAsync(owner, cancellationToken));
    }

    public async Task<PayoutAccountDto> DisconnectAsync(PayoutOwner owner, CancellationToken cancellationToken)
    {
        var account = await FindAsync(owner, cancellationToken)
            ?? throw new NotFoundException("Chưa kết nối tài khoản nhận tiền.");
        await payees.DisableAsync(account.PayeeAccountId, owner.UserId, clock.GetUtcNow().UtcDateTime, cancellationToken);
        return ToDto(await FindAsync(owner, cancellationToken));
    }

    private Task<PayeeAccountRow?> FindAsync(PayoutOwner owner, CancellationToken cancellationToken) =>
        owner.OwnerType == PayeeOwnerTypes.Vendor
            ? payees.GetForVendorAsync(owner.VendorId!.Value, cancellationToken)
            : payees.GetForWardAsync(owner.WardId!.Value, cancellationToken);

    private PayoutAccountDto ToDto(PayeeAccountRow? account)
    {
        var webhookConfigured = channel.WebhookUrlFor("check") is not null;
        return account is null || account.Status == PayeeAccountStatuses.Disabled
            ? new PayoutAccountDto(false, account?.Status, ProviderName, null, null, null, null, false, webhookConfigured,
                null, null, null, account?.UpdatedAt)
            : new PayoutAccountDto(
                true,
                account.Status,
                ProviderName,
                account.BankName,
                account.AccountNumber is null ? null : PayeeMasks.Tail(account.AccountNumber),
                account.AccountName,
                PayeeMasks.Tail(account.ClientId),
                account.WebhookConfirmedAt is not null,
                webhookConfigured,
                account.LastCheckedAt,
                account.LastError,
                account.CreatedAt,
                account.UpdatedAt);
    }

    /// <summary>32 random bytes, base64url: the unguessable part of the account's webhook URL.</summary>
    private static string NewWebhookToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}

public sealed class ConnectPayoutAccountRequestValidator : AbstractValidator<ConnectPayoutAccountRequest>
{
    public ConnectPayoutAccountRequestValidator()
    {
        RuleFor(x => x.ClientId).NotEmpty().WithMessage("Nhập Client ID của kênh payOS.").MaximumLength(100);
        RuleFor(x => x.ApiKey).NotEmpty().WithMessage("Nhập API Key của kênh payOS.").MaximumLength(200);
        RuleFor(x => x.ChecksumKey).NotEmpty().WithMessage("Nhập Checksum Key của kênh payOS.").MaximumLength(200);
    }
}

#region Household (vendor)

public sealed record GetVendorPayoutAccountQuery : IRequest<PayoutAccountDto>;

public sealed record ConnectVendorPayoutAccountCommand(ConnectPayoutAccountRequest Request) : IRequest<PayoutAccountDto>;

public sealed class ConnectVendorPayoutAccountCommandValidator : AbstractValidator<ConnectVendorPayoutAccountCommand>
{
    public ConnectVendorPayoutAccountCommandValidator() =>
        RuleFor(x => x.Request).NotNull().SetValidator(new ConnectPayoutAccountRequestValidator());
}

public sealed record CheckVendorPayoutAccountCommand : IRequest<PayoutAccountDto>;

public sealed record DisconnectVendorPayoutAccountCommand : IRequest<PayoutAccountDto>;

public sealed class VendorPayoutAccountHandlers(
    IVendorContext vendorContext,
    ICurrentUser currentUser,
    PayoutAccountService service,
    ITaxRepository? tax = null,
    TimeProvider? clock = null) :
    IRequestHandler<GetVendorPayoutAccountQuery, PayoutAccountDto>,
    IRequestHandler<ConnectVendorPayoutAccountCommand, PayoutAccountDto>,
    IRequestHandler<CheckVendorPayoutAccountCommand, PayoutAccountDto>,
    IRequestHandler<DisconnectVendorPayoutAccountCommand, PayoutAccountDto>
{
    public async Task<PayoutAccountDto> Handle(GetVendorPayoutAccountQuery request, CancellationToken cancellationToken) =>
        await service.GetAsync(await OwnerAsync(cancellationToken), cancellationToken);

    public async Task<PayoutAccountDto> Handle(ConnectVendorPayoutAccountCommand request, CancellationToken cancellationToken)
    {
        var owner = await OwnerAsync(cancellationToken);
        var connected = await service.ConnectAsync(owner, request.Request, cancellationToken);
        if (tax is not null && connected.Connected)
        {
            // TT 18/2026: a household tells the tax office the bank accounts it sells through (mẫu
            // 01/BK-STK). Reminded once per account it connects.
            var digits = new string((connected.AccountNumberMasked ?? "").Where(char.IsDigit).ToArray());
            var accountKey = digits.Length == 0 ? 0 : long.Parse(digits[^Math.Min(4, digits.Length)..]);
            await tax.NotifyOnceAsync(
                owner.UserId,
                "TAX",
                "Thông báo tài khoản nhận tiền cho cơ quan thuế",
                $"Bạn vừa kết nối tài khoản {connected.BankName} {connected.AccountNumberMasked} để nhận tiền bán hàng. " +
                "Hộ kinh doanh thông báo các tài khoản ngân hàng, ví điện tử dùng cho kinh doanh với cơ quan thuế (mẫu 01/BK-STK). " +
                "Gửi xong, đánh dấu ở mục Thuế → Hồ sơ thuế.",
                "TAX_BANK_ACCOUNT",
                owner.VendorId!.Value * 10_000 + accountKey,
                (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime,
                cancellationToken);
        }

        return connected;
    }

    public async Task<PayoutAccountDto> Handle(CheckVendorPayoutAccountCommand request, CancellationToken cancellationToken) =>
        await service.CheckAsync(await OwnerAsync(cancellationToken), cancellationToken);

    public async Task<PayoutAccountDto> Handle(DisconnectVendorPayoutAccountCommand request, CancellationToken cancellationToken) =>
        await service.DisconnectAsync(await OwnerAsync(cancellationToken), cancellationToken);

    private async Task<PayoutOwner> OwnerAsync(CancellationToken cancellationToken)
    {
        var vendorId = await vendorContext.RequireVendorIdAsync(cancellationToken);
        var userId = currentUser.UserId ?? throw new AuthenticationException("Phiên đăng nhập không hợp lệ.");
        return new PayoutOwner(PayeeOwnerTypes.Vendor, vendorId, null, userId);
    }
}

#endregion

#region Ward

public sealed record GetWardPayoutAccountQuery : IRequest<PayoutAccountDto>;

public sealed record ConnectWardPayoutAccountCommand(ConnectPayoutAccountRequest Request) : IRequest<PayoutAccountDto>;

public sealed class ConnectWardPayoutAccountCommandValidator : AbstractValidator<ConnectWardPayoutAccountCommand>
{
    public ConnectWardPayoutAccountCommandValidator() =>
        RuleFor(x => x.Request).NotNull().SetValidator(new ConnectPayoutAccountRequestValidator());
}

public sealed record CheckWardPayoutAccountCommand : IRequest<PayoutAccountDto>;

public sealed record DisconnectWardPayoutAccountCommand : IRequest<PayoutAccountDto>;

public sealed record DecideWardPayoutChangeCommand(long RequestId, bool Approve, string? Note) : IRequest<PayoutAccountDto>;

public sealed class DecideWardPayoutChangeCommandValidator : AbstractValidator<DecideWardPayoutChangeCommand>
{
    public DecideWardPayoutChangeCommandValidator()
    {
        RuleFor(x => x.RequestId).GreaterThan(0);
        RuleFor(x => x.Note)
            .NotEmpty().When(x => !x.Approve).WithMessage("Nhập lý do từ chối đề nghị đổi tài khoản.")
            .MaximumLength(500);
    }
}

/// <summary>
/// The ward's receiving account for rental fees. Households pay State money into it, so it changes
/// only with four eyes: an officer with sanction authority (Chairman/Vice-Chairman) connects keys
/// directly; any other officer's keys wait as a proposal until such an officer approves them. Every
/// change is told to all the ward's officers.
/// </summary>
public sealed class WardPayoutAccountHandlers(
    IWardActorContext actorContext,
    PayoutAccountService service,
    IPayoutChangeRequestRepository? changes = null,
    ICredentialProtector? protector = null,
    TimeProvider? clock = null) :
    IRequestHandler<GetWardPayoutAccountQuery, PayoutAccountDto>,
    IRequestHandler<ConnectWardPayoutAccountCommand, PayoutAccountDto>,
    IRequestHandler<CheckWardPayoutAccountCommand, PayoutAccountDto>,
    IRequestHandler<DisconnectWardPayoutAccountCommand, PayoutAccountDto>,
    IRequestHandler<DecideWardPayoutChangeCommand, PayoutAccountDto>
{
    private DateTime Now => (clock ?? TimeProvider.System).GetUtcNow().UtcDateTime;

    public async Task<PayoutAccountDto> Handle(GetWardPayoutAccountQuery request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await WithPendingAsync(actor, await service.GetAsync(Owner(actor), cancellationToken), cancellationToken);
    }

    public async Task<PayoutAccountDto> Handle(ConnectWardPayoutAccountCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        if (actor.SanctionAuthorityTitle is not null || changes is null || protector is null)
        {
            var connected = await service.ConnectAsync(Owner(actor), request.Request, cancellationToken);
            if (changes is not null)
            {
                await changes.CancelPendingAsync(actor.WardId, Now, cancellationToken);
                await changes.NotifyOfficersAsync(
                    actor.WardId,
                    actor.UserId,
                    "Tài khoản nhận phí của phường đã thay đổi",
                    $"{actor.Name} đã kết nối tài khoản nhận phí thuê ô: {Describe(connected.BankName, connected.AccountNumberMasked, connected.AccountName)}. " +
                    "Nếu bạn không biết về thay đổi này, báo ngay lãnh đạo phường.",
                    Now,
                    cancellationToken);
            }

            return await WithPendingAsync(actor, connected, cancellationToken);
        }

        // Without sanction authority the keys are checked with payOS, kept encrypted, and wait.
        var info = await service.VerifyAsync(Owner(actor), request.Request, cancellationToken);
        await changes.CreateAsync(
            new NewPayoutChange(
                actor.WardId,
                actor.UserId,
                request.Request.ClientId.Trim(),
                protector.Protect(request.Request.ApiKey.Trim()),
                protector.Protect(request.Request.ChecksumKey.Trim()),
                info),
            Now,
            cancellationToken);
        await changes.NotifyOfficersAsync(
            actor.WardId,
            actor.UserId,
            "Đề nghị đổi tài khoản nhận phí chờ duyệt",
            $"{actor.Name} đề nghị đổi tài khoản nhận phí thuê ô sang {Describe(info.BankName, info.AccountNumber is null ? null : PayeeMasks.Tail(info.AccountNumber), info.AccountName)}. " +
            "Lãnh đạo phường mở Thu phí → Tài khoản nhận tiền để duyệt.",
            Now,
            cancellationToken,
            authorityOnly: true);
        return await WithPendingAsync(actor, await service.GetAsync(Owner(actor), cancellationToken), cancellationToken);
    }

    public async Task<PayoutAccountDto> Handle(CheckWardPayoutAccountCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        return await WithPendingAsync(actor, await service.CheckAsync(Owner(actor), cancellationToken), cancellationToken);
    }

    public async Task<PayoutAccountDto> Handle(DisconnectWardPayoutAccountCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        var result = await service.DisconnectAsync(Owner(actor), cancellationToken);
        if (changes is not null)
        {
            await changes.NotifyOfficersAsync(
                actor.WardId, actor.UserId, "Tài khoản nhận phí của phường đã ngắt kết nối",
                $"{actor.Name} đã ngắt tài khoản nhận phí thuê ô. Hộ kinh doanh tạm thời không trả phí online được.",
                Now, cancellationToken);
        }

        return await WithPendingAsync(actor, result, cancellationToken);
    }

    public async Task<PayoutAccountDto> Handle(DecideWardPayoutChangeCommand request, CancellationToken cancellationToken)
    {
        var actor = await actorContext.RequireAsync(cancellationToken);
        if (actor.SanctionAuthorityTitle is null)
        {
            throw new ForbiddenException("Chỉ Chủ tịch, Phó Chủ tịch UBND phường (hoặc người được giao) mới duyệt đổi tài khoản nhận phí.");
        }

        if (changes is null || protector is null)
        {
            throw new NotFoundException(PayoutChangeMessages.NotFound);
        }

        var pending = await changes.GetPendingAsync(actor.WardId, cancellationToken);
        if (pending is null || pending.RequestId != request.RequestId)
        {
            throw new NotFoundException(PayoutChangeMessages.NotFound);
        }

        if (pending.RequestedBy == actor.UserId)
        {
            throw new ForbiddenException("Người đề nghị không tự duyệt đề nghị của mình.");
        }

        PayoutAccountDto result;
        if (request.Approve)
        {
            // Checked with payOS again: the keys may have been changed since they were proposed.
            result = await service.ConnectAsync(
                Owner(actor),
                new ConnectPayoutAccountRequest(
                    pending.ClientId, protector.Unprotect(pending.ApiKeyProtected), protector.Unprotect(pending.ChecksumKeyProtected)),
                cancellationToken);
        }
        else
        {
            result = await service.GetAsync(Owner(actor), cancellationToken);
        }

        await changes.DecideAsync(pending.RequestId, actor.UserId, request.Approve, request.Note?.Trim(), Now, cancellationToken);
        await changes.NotifyOfficersAsync(
            actor.WardId,
            actor.UserId,
            request.Approve ? "Đã duyệt đổi tài khoản nhận phí" : "Đề nghị đổi tài khoản nhận phí bị từ chối",
            request.Approve
                ? $"{actor.Name} đã duyệt tài khoản nhận phí mới: {Describe(result.BankName, result.AccountNumberMasked, result.AccountName)}."
                : $"{actor.Name} từ chối đề nghị đổi tài khoản nhận phí. Lý do: {request.Note?.Trim()}",
            Now,
            cancellationToken);
        return await WithPendingAsync(actor, result, cancellationToken);
    }

    private static PayoutOwner Owner(WardActor actor) => new(PayeeOwnerTypes.Ward, null, actor.WardId, actor.UserId);

    private async Task<PayoutAccountDto> WithPendingAsync(WardActor actor, PayoutAccountDto dto, CancellationToken cancellationToken)
    {
        if (changes is null)
        {
            return dto;
        }

        var pending = await changes.GetPendingAsync(actor.WardId, cancellationToken);
        return pending is null
            ? dto
            : dto with
            {
                PendingChange = new PendingPayoutChangeDto(
                    pending.RequestId,
                    pending.BankName,
                    pending.AccountNumber is null ? null : PayeeMasks.Tail(pending.AccountNumber),
                    pending.AccountName,
                    pending.RequestedByName,
                    pending.RequestedAt,
                    actor.SanctionAuthorityTitle is not null && pending.RequestedBy != actor.UserId),
            };
    }

    private static string Describe(string? bank, string? masked, string? name) =>
        string.Join(" · ", new[] { bank, masked, name }.Where(part => !string.IsNullOrWhiteSpace(part))) is { Length: > 0 } text
            ? text
            : "kênh payOS mới";
}

#endregion

#region Ward account approval

public static class PayoutChangeMessages
{
    public const string NotFound = "Không có đề nghị đổi tài khoản nào đang chờ duyệt.";
}

public sealed record PendingPayoutChangeDto(
    long RequestId,
    string? BankName,
    string? AccountNumberMasked,
    string? AccountName,
    string? RequestedByName,
    DateTime RequestedAt,
    bool CanDecide);

public sealed record NewPayoutChange(
    int WardId,
    long RequestedBy,
    string ClientId,
    string ApiKeyProtected,
    string ChecksumKeyProtected,
    PayeeChannelInfo Info);

public sealed record PendingPayoutChangeRow(
    long RequestId,
    string ClientId,
    string ApiKeyProtected,
    string ChecksumKeyProtected,
    string? BankName,
    string? AccountNumber,
    string? AccountName,
    long RequestedBy,
    string? RequestedByName,
    DateTime RequestedAt);

public interface IPayoutChangeRequestRepository
{
    Task<PendingPayoutChangeRow?> GetPendingAsync(int wardId, CancellationToken cancellationToken);

    /// <summary>Stores a proposal; an older one still waiting is cancelled.</summary>
    Task<long> CreateAsync(NewPayoutChange change, DateTime now, CancellationToken cancellationToken);

    Task DecideAsync(long requestId, long deciderUserId, bool approved, string? note, DateTime now, CancellationToken cancellationToken);

    Task CancelPendingAsync(int wardId, DateTime now, CancellationToken cancellationToken);

    /// <summary>Tells the ward's active officers (only those with sanction authority, when asked), never the actor.</summary>
    Task NotifyOfficersAsync(
        int wardId, long actorUserId, string title, string body, DateTime now, CancellationToken cancellationToken,
        bool authorityOnly = false);
}

#endregion
