using System;
using System.Collections.Generic;

namespace StreetBiz.Infrastructure.Persistence.ScaffoldedModels;

public partial class BusinessRegistration
{
    public long registration_id { get; set; }

    public long vendor_id { get; set; }

    public string vendor_type { get; set; } = null!;

    public string display_name { get; set; } = null!;

    public string? declared_address { get; set; }

    public decimal? address_latitude { get; set; }

    public decimal? address_longitude { get; set; }

    public int ward_unit_id { get; set; }

    public string? ward_unit_type { get; set; }

    public string registration_status { get; set; } = null!;

    public string? id_number { get; set; }

    public DateTime? biometric_consent_at { get; set; }

    // ---- Chủ hộ kinh doanh (Mẫu số 01 Phụ lục II, Thông tư 68/2025/TT-BTC) ----
    // Schema: see db/StreetBiz_SQL_Server.sql.
    public DateOnly? owner_date_of_birth { get; set; }

    public string? owner_gender { get; set; }

    public string? owner_ethnicity { get; set; }

    public string? owner_nationality { get; set; }

    public string? id_type { get; set; }

    public DateOnly? id_issued_date { get; set; }

    public string? id_issued_place { get; set; }

    public string? permanent_address { get; set; }

    public string? contact_address { get; set; }

    // ---- Ngành nghề, quy mô hộ kinh doanh ----
    public string? business_line { get; set; }

    public string? business_line_code { get; set; }

    public decimal? capital_amount { get; set; }

    public int? labor_count { get; set; }

    public DateOnly? planned_start_date { get; set; }

    // ---- Cam kết an toàn thực phẩm (tự khai, không phải giấy chứng nhận) ----
    public DateTime? food_safety_commitment_at { get; set; }

    // ---- Xác minh danh tính thủ công bởi cán bộ phường (KYC gate, BR-41) ----
    public long? identity_verified_by { get; set; }

    public DateTime? identity_verified_at { get; set; }

    public string? identity_verification_note { get; set; }

    // ---- Kết quả AI đối soát CCCD gần nhất (cache, không phải quyết định) ----
    public string? ai_check_result { get; set; }

    public DateTime? ai_checked_at { get; set; }

    public bool fast_track_flag { get; set; }

    public long? reviewed_by { get; set; }

    public string? reviewer_role { get; set; }

    public string? review_decision_reason { get; set; }

    public DateTime? reviewed_at { get; set; }

    /// <summary>When the current filing was received (HkdProcedure); null while a draft.</summary>
    public DateTime? submitted_at { get; set; }

    /// <summary>How many times the file has been filed; numbers its receipts.</summary>
    public int filing_count { get; set; }

    /// <summary>The day the result is due: 03 working days after the filing was received.</summary>
    public DateOnly? result_due_on { get; set; }

    /// <summary>PAID or EXEMPT once the officer recorded the registration fee.</summary>
    public string? fee_status { get; set; }

    public decimal? fee_amount { get; set; }

    public string? fee_receipt_number { get; set; }

    public long? fee_recorded_by { get; set; }

    public DateTime? fee_recorded_at { get; set; }

    /// <summary>The household business registration certificate issued on approval.</summary>
    public string? certificate_number { get; set; }

    public DateTime? certificate_issued_at { get; set; }

    // ---- Mẫu số 1 Phụ lục II, Thông tư 68/2025/TT-BTC (see db/StreetBiz_SQL_Server.sql) ----

    public string registration_form { get; set; } = "INDIVIDUAL";

    public string? business_name_foreign { get; set; }

    public string? business_name_short { get; set; }

    public string? hq_phone { get; set; }

    public bool no_fixed_location { get; set; }

    public string? current_address { get; set; }

    public DateOnly? id_expiry_date { get; set; }

    public string? tax_notice_address { get; set; }

    public string vat_method { get; set; } = "DECLARATION";

    public DateTime? commit_data_sharing_at { get; set; }

    public DateTime? commit_eligibility_at { get; set; }

    public DateTime? commit_premises_at { get; set; }

    public DateTime? commit_truthful_at { get; set; }

    public DateTime? ethnicity_consent_at { get; set; }

    public DateTime? id_image_consent_at { get; set; }

    public DateTime? ocr_confirmed_at { get; set; }

    /// <summary>EntryRoutes: EXISTING_CERTIFICATE | NEW_REGISTRATION | EXEMPT_ITINERANT.</summary>
    public string entry_route { get; set; } = "NEW_REGISTRATION";

    /// <summary>EXISTING_CERTIFICATE: the mã số hộ kinh doanh printed on the certificate the household holds.</summary>
    public string? household_business_code { get; set; }

    /// <summary>EXISTING_CERTIFICATE: the date on that certificate (not certificate_issued_at, which is ours).</summary>
    public DateOnly? existing_certificate_issued_on { get; set; }

    public string? existing_certificate_issuer { get; set; }

    /// <summary>EXEMPT_ITINERANT: when the vendor declared the khoản 3 Điều 82 low-income exemption.</summary>
    public DateTime? low_income_declared_at { get; set; }

    /// <summary>"HỘ KINH DOANH " + the proper name, in capitals (Mẫu số 1); null for a seller's file. Derived from display_name on save.</summary>
    public string? household_business_name { get; set; }

    // ---- Bước 4: the fee paid online, and the receipt given at reception ----

    public DateTime? fee_paid_at { get; set; }

    public long? fee_payment_id { get; set; }

    /// <summary>"{ward}-{yyMMdd}-{0001}", unique in the ward; set with the move to RECEIVED.</summary>
    public string? receipt_number { get; set; }

    public DateTime? received_at { get; set; }

    /// <summary>The day the result is due: the ward's processing_days working days after receipt.</summary>
    public DateOnly? due_date { get; set; }

    // ---- Bước 5: the specialist reviewing the file ----

    public long? assigned_to { get; set; }

    public DateTime? assigned_at { get; set; }

    // ---- Bước 6: the household business code and certificate ----

    /// <summary>SIMULATED (issued by the simulated tax registration) or EXTERNAL (a real code the officer confirmed).</summary>
    public string? certificate_source { get; set; }

    public string? certificate_signed_by { get; set; }

    public string? managing_tax_office { get; set; }

    // ---- Bước 7: an toàn thực phẩm (cam kết hoặc giấy chứng nhận) ----
    /// <summary>COMMITMENT (street food), CERTIFICATE (other food business) or NOT_APPLICABLE; set on every save.</summary>
    public string? food_safety_mode { get; set; }

    public string? food_safety_certificate_number { get; set; }

    public DateOnly? food_safety_certificate_issued_on { get; set; }

    public DateOnly? food_safety_certificate_expires_on { get; set; }

    public DateTime? food_safety_reminded_at { get; set; }

    // Bước 9: suspension, termination, change and re-issue counts, a new household head's name.
    public DateOnly? suspended_from { get; set; }

    public DateOnly? suspended_to { get; set; }

    public DateTime? terminated_at { get; set; }

    public int certificate_change_count { get; set; }

    public DateTime? certificate_changed_at { get; set; }

    public int certificate_reissue_count { get; set; }

    public string? owner_name { get; set; }

    // ---- Bước 10: hậu kiểm ngẫu nhiên ----
    public string? post_audit_status { get; set; }

    public DateTime? post_audit_selected_at { get; set; }

    public long? post_audit_by { get; set; }

    public DateTime? post_audit_at { get; set; }

    public string? post_audit_note { get; set; }

    // ---- Bước 7: người nộp thay (HKD-11) ----
    public long? filer_account_id { get; set; }

    public long? owner_account_id { get; set; }

    public string? filer_relationship { get; set; }

    public long? filer_authorization_evidence_id { get; set; }

    public DateTime? owner_confirmed_at { get; set; }

    public DateTime created_at { get; set; }

    public DateTime? updated_at { get; set; }

    public virtual AdministrativeUnit? AdministrativeUnit { get; set; }

    // Schema: see db/StreetBiz_SQL_Server.sql.
    public virtual ICollection<BusinessRegistrationHouseholdMember> HouseholdMembers { get; set; } = new List<BusinessRegistrationHouseholdMember>();

    public virtual ICollection<RegistrationBusinessLine> BusinessLines { get; set; } = new List<RegistrationBusinessLine>();

    public virtual ICollection<RegistrationEvidence> RegistrationEvidences { get; set; } = new List<RegistrationEvidence>();

    public virtual ICollection<RentalApplication> RentalApplications { get; set; } = new List<RentalApplication>();

    public virtual ICollection<SidewalkSlot> SidewalkSlots { get; set; } = new List<SidewalkSlot>();

    public virtual ICollection<SlotHold> SlotHolds { get; set; } = new List<SlotHold>();

    /// <summary>A household may trade at several locations, each with its own contract and storefront (BR-06).</summary>
    public virtual ICollection<Storefront> Storefronts { get; set; } = new List<Storefront>();

    public virtual ICollection<BusinessLocation> Locations { get; set; } = new List<BusinessLocation>();

    public virtual ICollection<RegistrationIdentityClaim> IdentityClaims { get; set; } = new List<RegistrationIdentityClaim>();

    public virtual UserAccount? UserAccount { get; set; }

    public virtual Vendor vendor { get; set; } = null!;
}
