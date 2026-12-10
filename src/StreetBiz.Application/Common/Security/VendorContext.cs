using StreetBiz.Application.Common.Exceptions;
using StreetBiz.Application.Common.Interfaces;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.DTOs.VendorRegistration;

namespace StreetBiz.Application.Common.Security;

/// <summary>Resolves the current caller's vendor_id and guards registration ownership.</summary>
public interface IVendorContext
{
    Task<long> RequireVendorIdAsync(CancellationToken cancellationToken);
    Task<BizRegistration> RequireOwnedRegistrationAsync(long registrationId, CancellationToken cancellationToken);
}

public sealed class VendorContext(
    ICurrentUser currentUser,
    IUserAccountRepository users,
    IVendorRepository vendorRepository,
    IBusinessRegistrationRepository registrationRepository) : IVendorContext
{
    public async Task<long> RequireVendorIdAsync(CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId ?? throw new AuthenticationException(AppMessages.SessionExpired);

        if (currentUser.RoleCode != RoleCodes.Vendor)
        {
            throw new ForbiddenException(RegMessages.NotAVendor);
        }

        var user = await users.GetByIdAsync(userId, cancellationToken);
        if (user is null
            || user.RoleCode != RoleCodes.Vendor
            || user.AccountStatus != AccountStatuses.Active)
        {
            throw new ForbiddenException(RegMessages.NotAVendor);
        }

        return await vendorRepository.GetVendorIdByUserAsync(userId, cancellationToken)
            ?? throw new ForbiddenException(RegMessages.NotAVendor);
    }

    public async Task<BizRegistration> RequireOwnedRegistrationAsync(
        long registrationId, CancellationToken cancellationToken)
    {
        var vendorId = await RequireVendorIdAsync(cancellationToken);

        var registration = await registrationRepository.GetByIdAsync(registrationId, cancellationToken)
            ?? throw new NotFoundException(RegMessages.NotFound);

        if (registration.VendorId != vendorId)
        {
            throw new ForbiddenException(AppMessages.Forbidden);
        }

        return registration;
    }
}

/// <summary>Maps domain records to DTOs for the Vendor Registration API.</summary>
public static class RegistrationMapper
{
    public static BusinessRegistrationDto ToDto(
        this BizRegistration r, IReadOnlyList<Features.VendorRegistration.RegistrationIssue>? notices = null)
    {
        var form = r.FormOrDefault;
        return new(
        r.RegistrationId, r.VendorType, r.DisplayName, r.DeclaredAddress,
        r.AddressLatitude, r.AddressLongitude, r.WardUnitId,
        r.RegistrationStatus, r.FastTrackFlag, r.ReviewDecisionReason, r.ReviewedAt,
        r.CreatedAt, r.UpdatedAt,
        r.OwnerDateOfBirth, r.OwnerGender, r.OwnerEthnicity, r.OwnerNationality,
        r.IdType, r.IdIssuedDate, r.IdIssuedPlace, r.PermanentAddress, r.ContactAddress,
        r.BusinessLine, r.BusinessLineCode, r.CapitalAmount, r.LaborCount, r.PlannedStartDate,
        r.FoodSafetyCommitmentAt, r.IdentityVerifiedAt, r.IdentityVerificationNote,
        r.HouseholdMembersOrEmpty.Select(m => new HouseholdMemberDto(
            m.MemberId, m.FullName, m.DateOfBirth, m.IdNumber, m.RelationshipToOwner, m.CapitalContribution,
            m.Gender, m.Nationality, m.Ethnicity, m.PermanentAddress, m.CurrentAddress, m.IsOwner))
            .ToList(),
        r.Procedure is { SubmittedAt: { } submittedAt } p
            ? ProcedureDto(r, p, submittedAt)
            : null,
        form.RegistrationForm, form.BusinessNameForeign, form.BusinessNameShort, form.HqPhone,
        form.NoFixedLocation, form.CurrentAddress, form.IdExpiryDate, form.TaxNoticeAddress, form.VatMethod,
        form.CommitDataSharingAt, form.CommitEligibilityAt, form.CommitPremisesAt, form.CommitTruthfulAt,
        form.EthnicityConsentAt, form.IdImageConsentAt, form.OcrConfirmedAt,
        r.CapitalAmount is { } capital and >= 0 ? VietnameseMoneyWords.Of(capital) : null,
        form.BusinessLines.Select(l => new RegistrationBusinessLineDto(l.LineCode, l.LineName, l.IsMain)).ToList(),
        notices?.Where(n => !n.Blocking).Select(n => new RegistrationNoticeDto(n.Code, n.Field, n.Message)).ToList(),
        form.EntryRoute, form.HouseholdBusinessCode, form.ExistingCertificateIssuedOn, form.ExistingCertificateIssuer,
        form.LowIncomeDeclaredAt,
        EntryRoutes.IsHousehold(form.EntryRoute) ? "Hộ kinh doanh" : "Hồ sơ người bán",
        form.HouseholdBusinessName);
    }

    private static RegistrationProcedureDto ProcedureDto(BizRegistration r, RegistrationProcedure p, DateTime submittedAt)
    {
        // Bước 4: a received file carries its reception receipt and due date; an older one the
        // filing receipt ("12.2/TNHS") and the due day set when it was filed.
        var today = BusinessCalendar.Today(DateTime.UtcNow);
        var due = p.DueDate ?? p.ResultDueOn;
        return new RegistrationProcedureDto(
            p.ReceiptNumber ?? HkdProcedure.ReceiptNumber(r.RegistrationId, Math.Max(p.FilingCount, 1)),
            submittedAt,
            due,
            HkdProcedure.IsOverdue(r.RegistrationStatus, due, today),
            p.FeeStatus,
            p.FeeAmount,
            p.FeeReceiptNumber,
            p.CertificateNumber,
            p.CertificateIssuedAt)
        {
            ReceivedAt = p.ReceivedAt,
            WorkingDaysLeft = due is { } d && RegistrationStatuses.IsWithWard(r.RegistrationStatus)
                ? HkdProcedure.WorkingDaysLeft(today, d)
                : null,
            FeePaidAt = p.FeePaidAt,
        };
    }

    public static RegistrationEvidenceDto ToDto(this BizRegistrationEvidence e) => new(
        e.EvidenceId, e.RegistrationId, e.EvidenceType, e.FileUrl, e.UploadedAt);
}
