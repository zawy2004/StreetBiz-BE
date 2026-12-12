using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Security;
using StreetBiz.Application.Features.AiMarketplace;
using StreetBiz.Application.Features.FoodSafety;
using StreetBiz.Application.Features.OrderRefunds;
using StreetBiz.Application.Features.PenaltyReceipts;
using StreetBiz.Application.Features.WardSlots;

namespace StreetBiz.API.Controllers;

/// <summary>
/// REG-02 evidence files. Identity documents are personal data, so files are never
/// served statically: every download goes through an ownership / role check.
/// </summary>
[ApiController]
[Authorize]
[Route("api/uploads/evidence")]
public sealed class UploadsController(
    IFileStorage storage,
    ICurrentUser currentUser,
    IImageProcessor images,
    IWardActorResolver wardActors,
    IBusinessRegistrationRepository registrations,
    IFoodSafetyService foodSafety,
    IAiMarketplaceRepository vendorReports,
    IPenaltyReceiptRepository penaltyReceipts,
    IOrderRefundRepository orderRefunds,
    StreetBiz.Application.Features.DataProtection.IPersonalDataService? personalData = null) : ControllerBase
{
    /// <summary>
    /// Longest edge a stored evidence photo keeps. Larger than a public photo's because an officer
    /// may need to read a permit number or an ID card off it, still a fraction of a phone original.
    /// </summary>
    public const int MaxEdgePixels = 2560;

    /// <summary>
    /// Uploads one evidence file (JPG/PNG/WEBP/PDF, max 5 MB) and returns its URL. A photo is
    /// re-encoded at most <see cref="MaxEdgePixels"/> on its longest edge, without metadata (the GPS
    /// position in a photo of an ID card taken at home); a PDF is stored as uploaded.
    /// </summary>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(EvidenceFiles.MaxBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = EvidenceFiles.MaxBytes + 64 * 1024)]
    public async Task<ActionResult<UploadedFileResponse>> Upload(IFormFile? file, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);

        // REG-02 (vendor registration evidence), WARD-11/12 (on-site inspection
        // photos, violation evidence) and BUY-05 (the photo a customer attaches
        // to a report about a vendor) are the callers; scoping to these roles
        // stops others from filling the disk with files that can never be
        // attached to anything. A customer's file is read back only by its owner
        // and by the ward officer of the report it is attached to.
        if (currentUser.RoleCode != RoleCodes.Vendor
            && currentUser.RoleCode != RoleCodes.WardAuthority
            && currentUser.RoleCode != RoleCodes.Customer)
        {
            throw new ForbiddenException(RegMessages.NotAVendor);
        }

        if (file is null || file.Length == 0)
        {
            throw FileError(RegMessages.UploadValidDocument);
        }

        if (file.Length > EvidenceFiles.MaxBytes)
        {
            throw FileError(EvidenceFiles.TooLarge);
        }

        var header = new byte[12];
        int read;
        await using (var probe = file.OpenReadStream())
        {
            read = await probe.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken);
        }

        var extension = EvidenceFiles.DetectExtension(header.AsSpan(0, read))
            ?? throw FileError(EvidenceFiles.InvalidType);

        Stream content;
        if (extension == ".pdf")
        {
            content = file.OpenReadStream();
        }
        else
        {
            try
            {
                await using var upload = file.OpenReadStream();
                content = await images.SanitizePhotoAsync(upload, extension, MaxEdgePixels, cancellationToken);
            }
            catch (InvalidImageException ex)
            {
                throw FileError(ex.Message);
            }
        }

        var fileName = EvidenceFiles.NewFileName(extension);
        long size;
        await using (content)
        {
            size = content.Length;
            await storage.SaveAsync(EvidenceFiles.StoragePath(userId, fileName), content, cancellationToken);
        }

        return Ok(new UploadedFileResponse(
            EvidenceFiles.BuildUrl(userId, fileName), EvidenceFiles.ContentTypes[extension], size));
    }

    /// <summary>
    /// Downloads an evidence file. PRI-02/PRI-07: only the owning vendor and the ward
    /// officer whose ward the registration (or the citizen report carrying the photo) belongs to. Platform Administrator is
    /// deliberately excluded — BR-44 keeps that role out of registration identity
    /// evidence entirely.
    /// </summary>
    [HttpGet("{ownerUserId:long}/{fileName}")]
    public async Task<IActionResult> Download(long ownerUserId, string fileName, CancellationToken cancellationToken)
    {
        if (!EvidenceFiles.IsValidFileName(fileName))
        {
            return NotFound();
        }

        if (currentUser.UserId != ownerUserId
            && !await IsReviewingWardOfficerAsync(ownerUserId, fileName, cancellationToken)
            && !await IsRefundedCustomerAsync(ownerUserId, fileName, cancellationToken))
        {
            throw new ForbiddenException(AppMessages.Forbidden);
        }

        var stream = await storage.OpenReadAsync(EvidenceFiles.StoragePath(ownerUserId, fileName), cancellationToken);
        if (stream is null)
        {
            return NotFound();
        }

        if (currentUser.UserId != ownerUserId && personalData is not null)
        {
            // Bước 10: an officer opening a CCCD photo or portrait is logged (PersonalDataAccessLogs).
            await personalData.LogFileOpenedAsync(ownerUserId, fileName, cancellationToken);
        }

        Response.Headers.CacheControl = "private, no-store";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers.ContentDisposition = "attachment";
        return File(stream, EvidenceFiles.ContentTypes[Path.GetExtension(fileName)]);
    }

    private async Task<bool> IsReviewingWardOfficerAsync(
        long ownerUserId,
        string fileName,
        CancellationToken cancellationToken)
    {
        if (currentUser.UserId is not { } userId || currentUser.RoleCode != RoleCodes.WardAuthority)
        {
            return false;
        }

        var actor = await wardActors.ResolveAsync(userId, cancellationToken);
        if (actor is null)
        {
            return false;
        }

        var url = EvidenceFiles.BuildUrl(ownerUserId, fileName);
        return await registrations.EvidenceBelongsToWardAsync(ownerUserId, url, actor.WardId, cancellationToken)
            || await foodSafety.EvidenceBelongsToWardAsync(url, actor.WardId, cancellationToken)
            || await vendorReports.ReportEvidenceBelongsToWardAsync(url, actor.WardId, cancellationToken)
            || await penaltyReceipts.ReceiptBelongsToWardAsync(url, actor.WardId, cancellationToken);
    }

    /// <summary>A customer may open the proof a household attached to the refund of the customer's own order.</summary>
    private async Task<bool> IsRefundedCustomerAsync(long ownerUserId, string fileName, CancellationToken cancellationToken) =>
        currentUser.UserId is { } userId
        && currentUser.RoleCode == RoleCodes.Customer
        && await orderRefunds.ProofBelongsToCustomerAsync(
            EvidenceFiles.BuildUrl(ownerUserId, fileName), userId, cancellationToken);

    private static ValidationAppException FileError(string message) =>
        new(new Dictionary<string, string[]> { ["File"] = [message] });
}

public sealed record UploadedFileResponse(string FileUrl, string ContentType, long SizeBytes);
