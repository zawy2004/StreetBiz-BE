using FluentValidation;
using StreetBiz.Application.Common.Models;
using StreetBiz.Application.Common.Security;

namespace StreetBiz.Application.Features.VendorRegistration;

/// <summary>The form fields shared by REG-01 (submit) and REG-04 (update).</summary>
public interface IRegistrationFields
{
    string VendorType { get; }
    string DisplayName { get; }
    string? DeclaredAddress { get; }
    decimal? AddressLatitude { get; }
    decimal? AddressLongitude { get; }
    int WardUnitId { get; }
    DateOnly? OwnerDateOfBirth { get; }
    string? OwnerGender { get; }
    string? OwnerEthnicity { get; }
    string? OwnerNationality { get; }
    string? IdType { get; }
    DateOnly? IdIssuedDate { get; }
    string? IdIssuedPlace { get; }
    string? PermanentAddress { get; }
    string? ContactAddress { get; }
    string? BusinessLine { get; }
    string? BusinessLineCode { get; }
    decimal? CapitalAmount { get; }
    int? LaborCount { get; }
    DateOnly? PlannedStartDate { get; }
    bool FoodSafetyCommitment { get; }
    IReadOnlyList<NewHouseholdMember>? HouseholdMembers { get; }

    // ---- Mẫu số 1 Phụ lục II, Thông tư 68/2025/TT-BTC (all optional: older clients omit them) ----
    string? RegistrationForm { get; }
    string? BusinessNameForeign { get; }
    string? BusinessNameShort { get; }
    string? HqPhone { get; }
    bool? NoFixedLocation { get; }
    string? CurrentAddress { get; }
    DateOnly? IdExpiryDate { get; }
    string? TaxNoticeAddress { get; }
    string? VatMethod { get; }
    bool? CommitDataSharing { get; }
    bool? CommitEligibility { get; }
    bool? CommitPremises { get; }
    bool? CommitTruthful { get; }
    bool? EthnicityConsent { get; }
    bool? IdImageConsent { get; }
    bool? OcrConfirmed { get; }
    IReadOnlyList<RegistrationBusinessLine>? BusinessLines { get; }

    // ---- Entry route (Bước 2), optional likewise ----
    string? EntryRoute { get; }
    string? HouseholdBusinessCode { get; }
    DateOnly? ExistingCertificateIssuedOn { get; }
    string? ExistingCertificateIssuer { get; }
    bool? LowIncomeDeclared { get; }
}

/// <summary>
/// Checks run on every save, draft included. The Mẫu số 1 completeness rules (HKD-xx) are not
/// here: they run when the file is submitted (<see cref="RegistrationFilingRules"/>); a draft only
/// has the format of the new fields checked. The required-field rules below predate Mẫu số 1 and
/// are kept on save so the current web and app wizards behave as before.
///
/// One rule set for submit and update, so an edit can never slip in data a first submission would
/// have refused (the update validator used to omit the food-safety commitment and every length
/// limit, turning over-long text into a database error instead of a 400).
/// Limits mirror the column sizes in db/StreetBiz_SQL_Server.sql.
/// </summary>
public class RegistrationFieldsValidator<T> : AbstractValidator<T> where T : IRegistrationFields
{
    private const int AdultYears = 18;

    public RegistrationFieldsValidator()
    {
        RuleFor(x => x.VendorType)
            .Must(t => VendorTypes.All.Contains(t))
            .WithMessage(RegMessages.SelectVendorType);

        RuleFor(x => x.DisplayName)
            .NotEmpty().WithMessage(RegMessages.DisplayNameRequired)
            // Measured as stored: the server adds "HỘ KINH DOANH " in front.
            .Must(n => HouseholdBusinessName.Normalize(n).Length <= RegistrationFieldLimits.DisplayName)
            .WithMessage(RegMessages.DisplayNameTooLong);

        // BR-07: a fixed storefront must declare an address.
        RuleFor(x => x.DeclaredAddress)
            .NotEmpty()
            .When(x => x.VendorType == VendorTypes.FixedStorefront)
            .WithMessage(RegMessages.FixedNeedsAddress);
        RuleFor(x => x.DeclaredAddress).MaximumLength(RegistrationFieldLimits.DeclaredAddress).WithMessage(RegMessages.FieldTooLong);

        RuleFor(x => x.WardUnitId).GreaterThan(0).WithMessage(AppMessages.InvalidWard);

        RuleFor(x => x.AddressLatitude)
            .InclusiveBetween(-90m, 90m).When(x => x.AddressLatitude is not null)
            .WithMessage(RegMessages.CoordinatesInvalid);
        RuleFor(x => x.AddressLongitude)
            .InclusiveBetween(-180m, 180m).When(x => x.AddressLongitude is not null)
            .WithMessage(RegMessages.CoordinatesInvalid);

        // ---- Chủ hộ kinh doanh: required on the real Mẫu số 01 form (RegMessages.OwnerXxx). ----
        RuleFor(x => x.OwnerDateOfBirth).NotNull().WithMessage(RegMessages.OwnerDateOfBirthRequired);
        RuleFor(x => x.OwnerDateOfBirth)
            .Must(d => d!.Value <= Today.AddYears(-AdultYears)).When(x => x.OwnerDateOfBirth is not null)
            .WithMessage(RegMessages.OwnerTooYoung);
        RuleFor(x => x.OwnerGender)
            .Must(g => g != null && OwnerGenders.All.Contains(g))
            .WithMessage(RegMessages.OwnerGenderRequired);
        RuleFor(x => x.OwnerEthnicity).MaximumLength(RegistrationFieldLimits.Ethnicity).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.OwnerNationality)
            .NotEmpty().WithMessage(RegMessages.OwnerNationalityRequired)
            .MaximumLength(RegistrationFieldLimits.Nationality).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.IdType)
            .Must(t => t != null && OwnerIdTypes.All.Contains(t))
            .WithMessage(RegMessages.IdTypeRequired);
        // Ngày cấp / nơi cấp: no longer required (Mẫu số 1 asks for the card's expiry date instead).
        RuleFor(x => x.IdIssuedDate)
            .Must(d => d!.Value <= Today).When(x => x.IdIssuedDate is not null)
            .WithMessage(RegMessages.DateMustBePast);
        RuleFor(x => x.IdIssuedPlace)
            .MaximumLength(RegistrationFieldLimits.IdIssuedPlace).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.PermanentAddress)
            .NotEmpty().WithMessage(RegMessages.PermanentAddressRequired)
            .MaximumLength(RegistrationFieldLimits.PermanentAddress).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.ContactAddress).MaximumLength(RegistrationFieldLimits.ContactAddress).WithMessage(RegMessages.FieldTooLong);

        // ---- Ngành nghề, quy mô hộ kinh doanh ----
        // A client that sends the business-line table does not need the single legacy field too.
        RuleFor(x => x.BusinessLine)
            .NotEmpty().When(x => x.BusinessLines is null).WithMessage(RegMessages.BusinessLineRequired);
        RuleFor(x => x.BusinessLine)
            .MaximumLength(RegistrationFieldLimits.BusinessLine).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.BusinessLineCode).MaximumLength(RegistrationFieldLimits.BusinessLineCode).WithMessage(RegMessages.FieldTooLong);
        // WithMessage covers only the rule just before it, so each rule carries its own.
        // Capital, labour and start date belong to a new household filing; a household that already
        // holds its certificate, or an exempt street vendor, is not asked for them (Bước 2).
        RuleFor(x => x.CapitalAmount).NotNull().When(x => EntryRoutes.IssuesCertificate(x.EntryRoute))
            .WithMessage(RegMessages.CapitalAmountRequired);
        RuleFor(x => x.CapitalAmount).GreaterThanOrEqualTo(0).WithMessage(RegistrationMessages.ScaleOrVatInvalid);
        RuleFor(x => x.LaborCount).NotNull().When(x => EntryRoutes.IssuesCertificate(x.EntryRoute))
            .WithMessage(RegMessages.LaborCountRequired);
        RuleFor(x => x.LaborCount).GreaterThanOrEqualTo(0).WithMessage(RegistrationMessages.ScaleOrVatInvalid);
        RuleFor(x => x.PlannedStartDate).NotNull().When(x => EntryRoutes.IssuesCertificate(x.EntryRoute))
            .WithMessage(RegMessages.PlannedStartDateRequired);

        // ---- Cam kết ATTP: bắt buộc riêng biệt, không gộp vào điều khoản chung. ----
        RuleFor(x => x.FoodSafetyCommitment).Equal(true).WithMessage(RegMessages.FoodSafetyCommitmentRequired);

        RuleForEach(x => x.HouseholdMembers).ChildRules(member =>
        {
            member.RuleFor(m => m.FullName)
                .NotEmpty().WithMessage(RegMessages.HouseholdMemberNameRequired)
                .MaximumLength(RegistrationFieldLimits.HouseholdMemberName).WithMessage(RegMessages.FieldTooLong);
            member.RuleFor(m => m.IdNumber).MaximumLength(RegistrationFieldLimits.HouseholdMemberIdNumber).WithMessage(RegMessages.FieldTooLong);
            member.RuleFor(m => m.IdNumber)
                .Matches(@"^\d{12}$").When(m => !string.IsNullOrWhiteSpace(m.IdNumber)
                                                && m.IdNumber!.Trim().Length == RegistrationFieldLimits.HouseholdMemberIdNumber)
                .WithMessage(RegistrationMessages.IdNumberInvalid);
            member.RuleFor(m => m.Gender)
                .Must(g => OwnerGenders.OnCard.Contains(g)).When(m => m.Gender is not null)
                .WithMessage(RegistrationMessages.GenderNotOnCard);
            member.RuleFor(m => m.Nationality).MaximumLength(RegistrationFieldLimits.Nationality).WithMessage(RegMessages.FieldTooLong);
            member.RuleFor(m => m.Ethnicity).MaximumLength(RegistrationFieldLimits.Ethnicity).WithMessage(RegMessages.FieldTooLong);
            member.RuleFor(m => m.PermanentAddress).MaximumLength(RegistrationFieldLimits.PermanentAddress).WithMessage(RegMessages.FieldTooLong);
            member.RuleFor(m => m.CurrentAddress).MaximumLength(RegistrationFieldLimits.CurrentAddress).WithMessage(RegMessages.FieldTooLong);
            member.RuleFor(m => m.RelationshipToOwner).MaximumLength(RegistrationFieldLimits.HouseholdMemberRelationship).WithMessage(RegMessages.FieldTooLong);
            member.RuleFor(m => m.DateOfBirth)
                .Must(d => d!.Value <= Today).When(m => m.DateOfBirth is not null)
                .WithMessage(RegMessages.DateMustBePast);
        });

        // ---- Mẫu số 1: format only; completeness is checked when the file is submitted. ----
        RuleFor(x => x.RegistrationForm)
            .Must(f => RegistrationForms.All.Contains(f)).When(x => x.RegistrationForm is not null)
            .WithMessage(RegistrationMessages.RegistrationFormInvalid);
        RuleFor(x => x.VatMethod)
            .Must(v => VatMethods.All.Contains(v)).When(x => x.VatMethod is not null)
            .WithMessage(RegistrationMessages.ScaleOrVatInvalid);
        RuleFor(x => x.BusinessNameForeign).MaximumLength(RegistrationFieldLimits.BusinessNameForeign).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.BusinessNameShort).MaximumLength(RegistrationFieldLimits.BusinessNameShort).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.HqPhone)
            .Matches(@"^[0-9+ ().\-]{8,20}$").When(x => !string.IsNullOrEmpty(x.HqPhone))
            .WithMessage(RegMessages.HqPhoneInvalid);
        RuleFor(x => x.CurrentAddress).MaximumLength(RegistrationFieldLimits.CurrentAddress).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.TaxNoticeAddress).MaximumLength(RegistrationFieldLimits.TaxNoticeAddress).WithMessage(RegMessages.FieldTooLong);

        // ---- Entry route (Bước 2): format only; what each route needs is checked when filed. ----
        RuleFor(x => x.EntryRoute)
            .Must(r => EntryRoutes.All.Contains(r)).When(x => x.EntryRoute is not null)
            .WithMessage(RegistrationMessages.EntryRouteInvalid);
        RuleFor(x => x.EntryRoute)
            .Must((x, _) => x.VendorType == VendorTypes.Itinerant).When(x => x.EntryRoute == EntryRoutes.ExemptItinerant)
            .WithMessage(RegistrationMessages.ExemptOnlyItinerant);
        RuleFor(x => x.HouseholdBusinessCode)
            .Matches(@"^[A-Za-z0-9][A-Za-z0-9\-]{0,29}$").When(x => !string.IsNullOrWhiteSpace(x.HouseholdBusinessCode))
            .WithMessage(RegistrationMessages.HouseholdCodeInvalid);
        RuleFor(x => x.ExistingCertificateIssuer)
            .MaximumLength(RegistrationFieldLimits.ExistingCertificateIssuer).WithMessage(RegMessages.FieldTooLong);
        RuleFor(x => x.ExistingCertificateIssuedOn)
            .Must(d => d!.Value <= Today).When(x => x.ExistingCertificateIssuedOn is not null)
            .WithMessage(RegistrationMessages.CertificateIssuedInFuture);

        // The database refuses a second main line or a main line without a code, so these two are
        // checked on every save; "at least one line, exactly one main" waits for the filing (HKD-06).
        RuleFor(x => x.BusinessLines)
            .Must(lines => lines!.Count(l => l.IsMain) <= 1
                           && lines!.Where(l => l.IsMain).All(l => !string.IsNullOrWhiteSpace(l.LineCode)))
            .When(x => x.BusinessLines is not null)
            .WithMessage(RegistrationMessages.MainLineRequired);
        RuleForEach(x => x.BusinessLines).ChildRules(line =>
        {
            line.RuleFor(l => l.LineName)
                .NotEmpty().WithMessage(RegistrationMessages.LineNameRequired)
                .MaximumLength(RegistrationFieldLimits.BusinessLine).WithMessage(RegMessages.FieldTooLong);
            line.RuleFor(l => l.LineCode)
                .Matches(@"^\d{4}$").When(l => l.LineCode is not null)
                .WithMessage(l => string.Format(RegistrationMessages.LineCodeInvalid, l.LineCode));
        });
    }

    // Vietnam time (UTC+7), so a birthday "today" is not rejected for the first 7 hours of the day.
    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(7));
}
