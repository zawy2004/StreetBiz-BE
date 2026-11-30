using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Features.Account.Email;

namespace StreetBiz.API.Controllers;

/// <summary>
/// The signed-in user's email for transactional mail (registration results, receipts, permit
/// expiry). Sign-in stays phone-based; an address is kept only after its 6-digit code comes back.
/// </summary>
[ApiController]
[Authorize]
[Route("api/account/email")]
public sealed class AccountEmailController(ISender sender) : ControllerBase
{
    public sealed record RequestEmailCodeRequest(string Email);

    public sealed record VerifyEmailRequest(string Code);

    public sealed record EmailNotificationsRequest(bool Enabled);

    [HttpGet]
    public async Task<ActionResult<AccountEmailDto>> Get(CancellationToken cancellationToken) =>
        Ok(await sender.Send(new GetAccountEmailQuery(), cancellationToken));

    /// <summary>Mails a code to the address (60 s between codes, 5 an hour). 429 with retryAfterSeconds when too soon.</summary>
    [HttpPost("code")]
    public async Task<ActionResult<AccountEmailDto>> RequestCode(RequestEmailCodeRequest request, CancellationToken cancellationToken) =>
        Ok(await sender.Send(new RequestEmailCodeCommand(request.Email ?? string.Empty), cancellationToken));

    [HttpPost("verify")]
    public async Task<ActionResult<AccountEmailDto>> Verify(VerifyEmailRequest request, CancellationToken cancellationToken) =>
        Ok(await sender.Send(new VerifyEmailCommand(request.Code ?? string.Empty), cancellationToken));

    [HttpDelete]
    public async Task<ActionResult<AccountEmailDto>> Remove(CancellationToken cancellationToken) =>
        Ok(await sender.Send(new RemoveEmailCommand(), cancellationToken));

    [HttpPut("notifications")]
    public async Task<ActionResult<AccountEmailDto>> SetNotifications(EmailNotificationsRequest request, CancellationToken cancellationToken) =>
        Ok(await sender.Send(new SetEmailNotificationsCommand(request.Enabled), cancellationToken));
}
