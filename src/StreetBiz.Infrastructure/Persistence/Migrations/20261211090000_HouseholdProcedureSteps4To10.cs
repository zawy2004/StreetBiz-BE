using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StreetBiz.Infrastructure.Persistence.Migrations;

/// <summary>
/// Bước 4–10 of the household business procedure: the schema db/StreetBiz_SQL_Server.sql gained in
/// the "HKD roadmap steps 5-10" commit, for a database built before it.
///
/// It covers:
/// <list type="bullet">
/// <item>Fee and reception: the receipt, due date, working calendar and receipt counters.</item>
/// <item>The four-step review: officer functions, the append-only RegistrationReviews and supplement requests.</item>
/// <item>The simulated tax code and the documents issued.</item>
/// <item>Filing on someone's behalf and food safety.</item>
/// <item>Vendor levels, site inspections and public notices.</item>
/// <item>Procedures after the certificate (Mẫu số 2–6) and the registration history.</item>
/// <item>Data protection: audit before/after, personal data access logs and consents.</item>
/// </list>
///
/// Every statement is guarded, so this is a no-op on a database built from the current script and
/// can be re-run. Statements that name a column or table created here run through EXEC, so the
/// batch compiles before the column or table exists.
/// </summary>
public partial class HouseholdProcedureSteps4To10 : Migration
{
    private const string Reg = "dbo.BusinessRegistrations";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // ---- BusinessRegistrations: the new columns ----
        migrationBuilder.Sql(string.Join("\n", new[]
        {
            AddColumn(Reg, "household_business_name", "NVARCHAR(200) NULL"),
            AddColumn(Reg, "fee_paid_at", "DATETIME2 NULL"),
            AddColumn(Reg, "fee_payment_id", "BIGINT NULL"),
            AddColumn(Reg, "receipt_number", "NVARCHAR(30) NULL"),
            AddColumn(Reg, "received_at", "DATETIME2 NULL"),
            AddColumn(Reg, "due_date", "DATE NULL"),
            AddColumn(Reg, "assigned_to", "BIGINT NULL"),
            AddColumn(Reg, "assigned_at", "DATETIME2 NULL"),
            AddColumn(Reg, "certificate_source", "NVARCHAR(20) NULL"),
            AddColumn(Reg, "certificate_signed_by", "NVARCHAR(200) NULL"),
            AddColumn(Reg, "managing_tax_office", "NVARCHAR(200) NULL"),
            AddColumn(Reg, "food_safety_mode", "NVARCHAR(20) NULL"),
            AddColumn(Reg, "food_safety_certificate_number", "NVARCHAR(50) NULL"),
            AddColumn(Reg, "food_safety_certificate_issued_on", "DATE NULL"),
            AddColumn(Reg, "food_safety_certificate_expires_on", "DATE NULL"),
            AddColumn(Reg, "food_safety_reminded_at", "DATETIME2 NULL"),
            AddColumn(Reg, "suspended_from", "DATE NULL"),
            AddColumn(Reg, "suspended_to", "DATE NULL"),
            AddColumn(Reg, "terminated_at", "DATETIME2 NULL"),
            AddColumn(Reg, "certificate_change_count", "INT NOT NULL CONSTRAINT DF_BusinessRegistrations_ChangeCount DEFAULT 0"),
            AddColumn(Reg, "certificate_changed_at", "DATETIME2 NULL"),
            AddColumn(Reg, "certificate_reissue_count", "INT NOT NULL CONSTRAINT DF_BusinessRegistrations_ReissueCount DEFAULT 0"),
            AddColumn(Reg, "owner_name", "NVARCHAR(150) NULL"),
            AddColumn(Reg, "post_audit_status", "NVARCHAR(20) NULL"),
            AddColumn(Reg, "post_audit_selected_at", "DATETIME2 NULL"),
            AddColumn(Reg, "post_audit_by", "BIGINT NULL"),
            AddColumn(Reg, "post_audit_at", "DATETIME2 NULL"),
            AddColumn(Reg, "post_audit_note", "NVARCHAR(500) NULL"),
            AddColumn(Reg, "filer_account_id", "BIGINT NULL"),
            AddColumn(Reg, "owner_account_id", "BIGINT NULL"),
            AddColumn(Reg, "filer_relationship", "NVARCHAR(100) NULL"),
            AddColumn(Reg, "filer_authorization_evidence_id", "BIGINT NULL"),
            AddColumn(Reg, "owner_confirmed_at", "DATETIME2 NULL"),
            AddColumn("dbo.WardRegistrationPolicies", "registration_fee_amount", "DECIMAL(18,0) NOT NULL CONSTRAINT DF_WardRegistrationPolicies_Fee DEFAULT 0"),
            AddColumn("dbo.WardRegistrationPolicies", "processing_days", "INT NOT NULL CONSTRAINT DF_WardRegistrationPolicies_Days DEFAULT 3"),
            AddColumn("dbo.WardRegistrationPolicies", "street_food_max_labor", "INT NOT NULL CONSTRAINT DF_WardRegistrationPolicies_StreetFood DEFAULT 3"),
            AddColumn("dbo.SidewalkSlots", "is_prime", "BIT NOT NULL CONSTRAINT DF_SidewalkSlots_IsPrime DEFAULT 0"),
            AddColumn("dbo.PaymentTransactions", "registration_id", "BIGINT NULL"),
            AddColumn("dbo.AuditLogs", "before_json", "NVARCHAR(MAX) NULL"),
            AddColumn("dbo.AuditLogs", "after_json", "NVARCHAR(MAX) NULL"),
            AddColumn("dbo.AuditLogs", "ip_address", "NVARCHAR(45) NULL"),
        }));

        // ---- CHECK constraints: the new ones, and the status lists widened ----
        migrationBuilder.Sql(string.Join("\n", new[]
        {
            AddCheck(Reg, "CK_BusinessRegistrations_FoodSafetyMode",
                "food_safety_mode IS NULL OR food_safety_mode IN ('COMMITMENT','CERTIFICATE','NOT_APPLICABLE')"),
            AddCheck(Reg, "CK_BusinessRegistrations_FoodSafetyCertificate",
                "food_safety_certificate_expires_on IS NULL OR food_safety_certificate_issued_on IS NULL OR food_safety_certificate_expires_on > food_safety_certificate_issued_on"),
            AddCheck(Reg, "CK_BusinessRegistrations_PostAudit",
                "post_audit_status IS NULL OR post_audit_status IN ('PENDING','PASSED','NEEDS_ADJUSTMENT','VIOLATION')"),
            AddCheck(Reg, "CK_BusinessRegistrations_Suspension",
                "suspended_to IS NULL OR (suspended_from IS NOT NULL AND suspended_to >= suspended_from)"),
            AddCheck(Reg, "CK_BusinessRegistrations_Filer",
                "(owner_account_id IS NULL AND filer_account_id IS NULL AND owner_confirmed_at IS NULL) OR (owner_account_id IS NOT NULL AND filer_account_id IS NOT NULL AND owner_account_id <> filer_account_id)"),
            AddCheck(Reg, "CK_BusinessRegistrations_CertificateSource",
                "certificate_source IS NULL OR certificate_source IN ('SIMULATED','EXTERNAL')"),
            AddCheck(Reg, "CK_BusinessRegistrations_Receipt",
                "(receipt_number IS NULL AND received_at IS NULL AND due_date IS NULL) OR (receipt_number IS NOT NULL AND received_at IS NOT NULL AND due_date IS NOT NULL)"),
            ReplaceCheck(Reg, "CK_BusinessRegistrations_Status", "AWAITING_TAX_CODE",
                "registration_status IN ('DRAFT','SUBMITTED','RECEIVED','UNDER_REVIEW','PENDING_APPROVAL','AWAITING_TAX_CODE','MORE_INFORMATION_REQUIRED','APPROVED','SUSPENDED','REJECTED','WITHDRAWN','TERMINATED')"),
            ReplaceCheck(Reg, "CK_BusinessRegistrations_Certificate", "SUSPENDED",
                "(certificate_number IS NULL AND certificate_issued_at IS NULL) OR (certificate_number IS NOT NULL AND certificate_issued_at IS NOT NULL AND registration_status IN ('APPROVED','SUSPENDED','WITHDRAWN','TERMINATED'))"),
            ReplaceCheck("dbo.RegistrationEvidence", "CK_RegistrationEvidence_Type", "FOOD_SAFETY_CERTIFICATE",
                "evidence_type IN ('IDENTITY_DOCUMENT','IDENTITY_DOCUMENT_BACK','PORTRAIT_SELFIE','BUSINESS_LICENSE','ADDRESS_PROOF','OTHER','HOUSEHOLD_MEMBER_ID','HOUSEHOLD_MEETING_MINUTES','HOUSEHOLD_AUTHORIZATION','BUSINESS_CERTIFICATE','FILER_AUTHORIZATION','FOOD_SAFETY_CERTIFICATE')"),
            AddCheck("dbo.WardRegistrationPolicies", "CK_WardRegistrationPolicies_StreetFood", "street_food_max_labor BETWEEN 0 AND 100"),
            AddCheck("dbo.WardRegistrationPolicies", "CK_WardRegistrationPolicies_Fee", "registration_fee_amount >= 0"),
            AddCheck("dbo.WardRegistrationPolicies", "CK_WardRegistrationPolicies_Days", "processing_days BETWEEN 1 AND 30"),
            ReplaceCheck("dbo.PaymentTransactions", "CK_PaymentTransactions_Purpose", "REGISTRATION_FEE",
                "payment_purpose IN ('RENTAL_FEE','PENALTY','ORDER','REGISTRATION_FEE')"),
            ReplaceCheck("dbo.PaymentTransactions", "CK_PaymentTransactions_PurposeMatchesTarget", "REGISTRATION_FEE",
                "(payment_purpose = 'RENTAL_FEE' AND fee_item_id IS NOT NULL AND penalty_id IS NULL AND order_id IS NULL AND registration_id IS NULL) "
                + "OR (payment_purpose = 'PENALTY' AND penalty_id IS NOT NULL AND fee_item_id IS NULL AND order_id IS NULL AND registration_id IS NULL) "
                + "OR (payment_purpose = 'ORDER' AND order_id IS NOT NULL AND fee_item_id IS NULL AND penalty_id IS NULL AND registration_id IS NULL) "
                + "OR (payment_purpose = 'REGISTRATION_FEE' AND registration_id IS NOT NULL AND fee_item_id IS NULL AND penalty_id IS NULL AND order_id IS NULL)"),
        }));

        // ---- New tables (in dependency order) ----
        migrationBuilder.Sql(string.Join("\n", new[]
        {
            CreateTable("WorkingCalendarHolidays", """
                CREATE TABLE dbo.WorkingCalendarHolidays (
                    calendar_date DATE NOT NULL CONSTRAINT PK_WorkingCalendarHolidays PRIMARY KEY,
                    is_working_day BIT NOT NULL CONSTRAINT DF_WorkingCalendarHolidays_Working DEFAULT 0,
                    label NVARCHAR(150) NOT NULL,
                    created_by BIGINT NULL CONSTRAINT FK_WorkingCalendarHolidays_CreatedBy REFERENCES dbo.UserAccounts(user_id),
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_WorkingCalendarHolidays_CreatedAt DEFAULT (SYSUTCDATETIME()));
                """),
            CreateTable("RegistrationReceiptCounters", """
                CREATE TABLE dbo.RegistrationReceiptCounters (
                    ward_unit_id INT NOT NULL,
                    receipt_day DATE NOT NULL,
                    last_sequence INT NOT NULL,
                    CONSTRAINT PK_RegistrationReceiptCounters PRIMARY KEY (ward_unit_id, receipt_day));
                """),
            CreateTable("WardStaffFunctions", """
                CREATE TABLE dbo.WardStaffFunctions (
                    account_id BIGINT NOT NULL CONSTRAINT FK_WardStaffFunctions_Account REFERENCES dbo.UserAccounts(user_id),
                    function_code NVARCHAR(20) NOT NULL,
                    assigned_by BIGINT NULL CONSTRAINT FK_WardStaffFunctions_AssignedBy REFERENCES dbo.UserAccounts(user_id),
                    assigned_at DATETIME2 NOT NULL CONSTRAINT DF_WardStaffFunctions_AssignedAt DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT PK_WardStaffFunctions PRIMARY KEY (account_id, function_code),
                    CONSTRAINT CK_WardStaffFunctions_Function CHECK (function_code IN ('RECEPTION','SPECIALIST','APPROVER')));
                """),
            CreateTable("RegistrationReviews", """
                CREATE TABLE dbo.RegistrationReviews (
                    review_id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    registration_id BIGINT NOT NULL CONSTRAINT FK_RegistrationReviews_Registration REFERENCES dbo.BusinessRegistrations(registration_id),
                    step NVARCHAR(20) NOT NULL,
                    officer_id BIGINT NOT NULL CONSTRAINT FK_RegistrationReviews_Officer REFERENCES dbo.UserAccounts(user_id),
                    outcome NVARCHAR(30) NOT NULL,
                    opinion NVARCHAR(1000) NULL,
                    items NVARCHAR(MAX) NULL,
                    single_officer_decision BIT NOT NULL CONSTRAINT DF_RegistrationReviews_SingleOfficer DEFAULT 0,
                    change_request_id BIGINT NULL,
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_RegistrationReviews_CreatedAt DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT CK_RegistrationReviews_Step CHECK (step IN ('RECEPTION','ASSIGN','REVIEW','DECISION','IDENTITY','TAX','AUTHORIZATION')));
                CREATE INDEX IX_RegistrationReviews_Registration ON dbo.RegistrationReviews(registration_id, review_id);
                """),
            CreateTable("SupplementRequests", """
                CREATE TABLE dbo.SupplementRequests (
                    supplement_request_id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    registration_id BIGINT NOT NULL CONSTRAINT FK_SupplementRequests_Registration REFERENCES dbo.BusinessRegistrations(registration_id),
                    item_code NVARCHAR(30) NOT NULL,
                    item_label NVARCHAR(200) NOT NULL,
                    reason NVARCHAR(500) NULL,
                    created_by BIGINT NOT NULL CONSTRAINT FK_SupplementRequests_CreatedBy REFERENCES dbo.UserAccounts(user_id),
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_SupplementRequests_CreatedAt DEFAULT (SYSUTCDATETIME()),
                    resolved_at DATETIME2 NULL);
                CREATE INDEX IX_SupplementRequests_Open ON dbo.SupplementRequests(registration_id) WHERE resolved_at IS NULL;
                """),
            CreateTable("WardTaxOffices", """
                CREATE TABLE dbo.WardTaxOffices (
                    ward_unit_id INT NOT NULL CONSTRAINT PK_WardTaxOffices PRIMARY KEY,
                    ward_unit_type AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
                    tax_office_name NVARCHAR(200) NOT NULL,
                    tax_office_address NVARCHAR(300) NULL,
                    CONSTRAINT FK_WardTaxOffices_Ward FOREIGN KEY (ward_unit_id, ward_unit_type) REFERENCES dbo.AdministrativeUnits(unit_id, unit_type));
                """),
            CreateTable("RegistrationDocuments", """
                CREATE TABLE dbo.RegistrationDocuments (
                    document_id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    registration_id BIGINT NOT NULL CONSTRAINT FK_RegistrationDocuments_Registration REFERENCES dbo.BusinessRegistrations(registration_id),
                    kind NVARCHAR(30) NOT NULL,
                    file_format NVARCHAR(4) NOT NULL,
                    document_number NVARCHAR(50) NOT NULL,
                    storage_path NVARCHAR(400) NOT NULL,
                    file_name NVARCHAR(200) NOT NULL,
                    size_bytes INT NOT NULL,
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_RegistrationDocuments_CreatedAt DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT CK_RegistrationDocuments_Kind CHECK (kind IN ('RECEIPT','SUPPLEMENT_NOTICE','CERTIFICATE','TAX_NOTICE')),
                    CONSTRAINT CK_RegistrationDocuments_Format CHECK (file_format IN ('PDF','DOCX')));
                CREATE INDEX IX_RegistrationDocuments_Registration ON dbo.RegistrationDocuments(registration_id, kind);
                """),
            CreateTable("RegistrationChangeRequests", """
                CREATE TABLE dbo.RegistrationChangeRequests (
                    id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    registration_id BIGINT NOT NULL,
                    kind NVARCHAR(30) NOT NULL,
                    payload NVARCHAR(MAX) NOT NULL,
                    status NVARCHAR(20) NOT NULL CONSTRAINT DF_RegistrationChangeRequests_Status DEFAULT 'SUBMITTED',
                    ward_unit_id INT NOT NULL,
                    receipt_number NVARCHAR(30) NULL,
                    due_date DATE NULL,
                    requested_by BIGINT NOT NULL,
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_RegistrationChangeRequests_CreatedAt DEFAULT SYSUTCDATETIME(),
                    received_at DATETIME2 NULL,
                    decided_at DATETIME2 NULL,
                    decided_by BIGINT NULL,
                    decision_reason NVARCHAR(500) NULL,
                    CONSTRAINT CK_RegistrationChangeRequests_Kind CHECK (kind IN ('CHANGE','SUSPEND','RESUME','TERMINATE','WITHDRAW_PROCEDURE','REISSUE')),
                    CONSTRAINT CK_RegistrationChangeRequests_Status CHECK (status IN ('SUBMITTED','RECEIVED','PENDING_APPROVAL','APPROVED','RECORDED','REJECTED','WITHDRAWN')),
                    CONSTRAINT CK_RegistrationChangeRequests_Payload CHECK (ISJSON(payload) = 1),
                    CONSTRAINT FK_RegistrationChangeRequests_Registration FOREIGN KEY (registration_id) REFERENCES dbo.BusinessRegistrations(registration_id),
                    CONSTRAINT FK_RegistrationChangeRequests_Ward FOREIGN KEY (ward_unit_id) REFERENCES dbo.AdministrativeUnits(unit_id),
                    CONSTRAINT FK_RegistrationChangeRequests_RequestedBy FOREIGN KEY (requested_by) REFERENCES dbo.UserAccounts(user_id),
                    CONSTRAINT FK_RegistrationChangeRequests_DecidedBy FOREIGN KEY (decided_by) REFERENCES dbo.UserAccounts(user_id));
                CREATE INDEX IX_RegistrationChangeRequests_Registration ON dbo.RegistrationChangeRequests(registration_id, created_at DESC);
                CREATE INDEX IX_RegistrationChangeRequests_Ward_Status ON dbo.RegistrationChangeRequests(ward_unit_id, status);
                CREATE UNIQUE INDEX UX_RegistrationChangeRequests_ReceiptNumber ON dbo.RegistrationChangeRequests(ward_unit_id, receipt_number) WHERE receipt_number IS NOT NULL;
                """),
            CreateTable("RegistrationHistory", """
                CREATE TABLE dbo.RegistrationHistory (
                    id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    registration_id BIGINT NOT NULL,
                    change_request_id BIGINT NULL,
                    version INT NOT NULL,
                    snapshot NVARCHAR(MAX) NOT NULL,
                    created_by BIGINT NULL,
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_RegistrationHistory_CreatedAt DEFAULT SYSUTCDATETIME(),
                    CONSTRAINT CK_RegistrationHistory_Snapshot CHECK (ISJSON(snapshot) = 1),
                    CONSTRAINT UQ_RegistrationHistory_Version UNIQUE (registration_id, version),
                    CONSTRAINT FK_RegistrationHistory_Registration FOREIGN KEY (registration_id) REFERENCES dbo.BusinessRegistrations(registration_id),
                    CONSTRAINT FK_RegistrationHistory_ChangeRequest FOREIGN KEY (change_request_id) REFERENCES dbo.RegistrationChangeRequests(id),
                    CONSTRAINT FK_RegistrationHistory_CreatedBy FOREIGN KEY (created_by) REFERENCES dbo.UserAccounts(user_id));
                """),
            CreateTable("VendorLevelDefinitions", """
                CREATE TABLE dbo.VendorLevelDefinitions (
                    level TINYINT NOT NULL PRIMARY KEY,
                    name NVARCHAR(100) NOT NULL,
                    description NVARCHAR(500) NOT NULL,
                    required_checks NVARCHAR(1000) NOT NULL,
                    CONSTRAINT CK_VendorLevelDefinitions_Level CHECK (level BETWEEN 0 AND 5),
                    CONSTRAINT CK_VendorLevelDefinitions_Checks CHECK (ISJSON(required_checks) = 1));
                """),
            CreateTable("VendorLevels", """
                CREATE TABLE dbo.VendorLevels (
                    vendor_id BIGINT NOT NULL PRIMARY KEY,
                    current_level TINYINT NOT NULL CONSTRAINT DF_VendorLevels_Level DEFAULT 0,
                    updated_at DATETIME2 NOT NULL CONSTRAINT DF_VendorLevels_UpdatedAt DEFAULT SYSUTCDATETIME(),
                    CONSTRAINT FK_VendorLevels_Vendor FOREIGN KEY (vendor_id) REFERENCES dbo.Vendors(vendor_id),
                    CONSTRAINT FK_VendorLevels_Level FOREIGN KEY (current_level) REFERENCES dbo.VendorLevelDefinitions(level));
                """),
            CreateTable("LevelEvents", """
                CREATE TABLE dbo.LevelEvents (
                    id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    vendor_id BIGINT NOT NULL,
                    from_level TINYINT NOT NULL,
                    to_level TINYINT NOT NULL,
                    reason_code NVARCHAR(60) NOT NULL,
                    actor_id BIGINT NULL,
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_LevelEvents_CreatedAt DEFAULT SYSUTCDATETIME(),
                    CONSTRAINT CK_LevelEvents_Moved CHECK (from_level <> to_level),
                    CONSTRAINT FK_LevelEvents_Vendor FOREIGN KEY (vendor_id) REFERENCES dbo.Vendors(vendor_id),
                    CONSTRAINT FK_LevelEvents_Actor FOREIGN KEY (actor_id) REFERENCES dbo.UserAccounts(user_id));
                CREATE INDEX IX_LevelEvents_Vendor ON dbo.LevelEvents(vendor_id, created_at DESC);
                """),
            CreateTable("SiteInspections", """
                CREATE TABLE dbo.SiteInspections (
                    id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    vendor_id BIGINT NOT NULL,
                    ward_unit_id INT NOT NULL,
                    location_id BIGINT NULL,
                    inspector_id BIGINT NULL,
                    scheduled_at DATETIME2 NOT NULL,
                    done_at DATETIME2 NULL,
                    result NVARCHAR(10) NULL,
                    checklist NVARCHAR(1000) NULL,
                    photos NVARCHAR(2000) NULL,
                    note NVARCHAR(500) NULL,
                    created_by BIGINT NOT NULL,
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_SiteInspections_CreatedAt DEFAULT SYSUTCDATETIME(),
                    CONSTRAINT CK_SiteInspections_Result CHECK (result IS NULL OR result IN ('PASS','FAIL')),
                    CONSTRAINT CK_SiteInspections_Done CHECK ((done_at IS NULL AND result IS NULL) OR (done_at IS NOT NULL AND result IS NOT NULL AND checklist IS NOT NULL AND inspector_id IS NOT NULL)),
                    CONSTRAINT CK_SiteInspections_Json CHECK ((checklist IS NULL OR ISJSON(checklist) = 1) AND (photos IS NULL OR ISJSON(photos) = 1)),
                    CONSTRAINT FK_SiteInspections_Vendor FOREIGN KEY (vendor_id) REFERENCES dbo.Vendors(vendor_id),
                    CONSTRAINT FK_SiteInspections_Ward FOREIGN KEY (ward_unit_id) REFERENCES dbo.AdministrativeUnits(unit_id),
                    CONSTRAINT FK_SiteInspections_Location FOREIGN KEY (location_id) REFERENCES dbo.BusinessLocations(location_id),
                    CONSTRAINT FK_SiteInspections_Inspector FOREIGN KEY (inspector_id) REFERENCES dbo.UserAccounts(user_id),
                    CONSTRAINT FK_SiteInspections_CreatedBy FOREIGN KEY (created_by) REFERENCES dbo.UserAccounts(user_id));
                CREATE INDEX IX_SiteInspections_Ward_Open ON dbo.SiteInspections(ward_unit_id, scheduled_at) WHERE done_at IS NULL;
                CREATE INDEX IX_SiteInspections_Vendor ON dbo.SiteInspections(vendor_id, done_at);
                """),
            CreateTable("PublicNotices", """
                CREATE TABLE dbo.PublicNotices (
                    id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    vendor_id BIGINT NOT NULL,
                    ward_unit_id INT NOT NULL,
                    inspection_id BIGINT NULL,
                    content NVARCHAR(1000) NOT NULL,
                    starts_at DATETIME2 NOT NULL,
                    ends_at DATETIME2 NOT NULL,
                    objections_count INT NOT NULL CONSTRAINT DF_PublicNotices_Objections DEFAULT 0,
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_PublicNotices_CreatedAt DEFAULT SYSUTCDATETIME(),
                    CONSTRAINT CK_PublicNotices_Window CHECK (ends_at > starts_at),
                    CONSTRAINT CK_PublicNotices_Objections CHECK (objections_count >= 0),
                    CONSTRAINT FK_PublicNotices_Vendor FOREIGN KEY (vendor_id) REFERENCES dbo.Vendors(vendor_id),
                    CONSTRAINT FK_PublicNotices_Ward FOREIGN KEY (ward_unit_id) REFERENCES dbo.AdministrativeUnits(unit_id),
                    CONSTRAINT FK_PublicNotices_Inspection FOREIGN KEY (inspection_id) REFERENCES dbo.SiteInspections(id));
                CREATE INDEX IX_PublicNotices_Ward_Ends ON dbo.PublicNotices(ward_unit_id, ends_at);
                CREATE INDEX IX_PublicNotices_Vendor ON dbo.PublicNotices(vendor_id, ends_at DESC);
                """),
            CreateTable("PersonalDataAccessLogs", """
                CREATE TABLE dbo.PersonalDataAccessLogs (
                    id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    actor_id BIGINT NULL,
                    registration_id BIGINT NULL,
                    field_or_file NVARCHAR(200) NOT NULL,
                    purpose NVARCHAR(500) NOT NULL,
                    ip_address NVARCHAR(45) NULL,
                    created_at DATETIME2 NOT NULL CONSTRAINT DF_PersonalDataAccessLogs_CreatedAt DEFAULT SYSUTCDATETIME(),
                    CONSTRAINT FK_PersonalDataAccessLogs_Actor FOREIGN KEY (actor_id) REFERENCES dbo.UserAccounts(user_id),
                    CONSTRAINT FK_PersonalDataAccessLogs_Registration FOREIGN KEY (registration_id) REFERENCES dbo.BusinessRegistrations(registration_id));
                CREATE INDEX IX_PersonalDataAccessLogs_Registration ON dbo.PersonalDataAccessLogs(registration_id, created_at DESC);
                """),
            CreateTable("ConsentRecords", """
                CREATE TABLE dbo.ConsentRecords (
                    id BIGINT IDENTITY(1,1) PRIMARY KEY,
                    account_id BIGINT NOT NULL,
                    purpose NVARCHAR(40) NOT NULL,
                    consent_text_version NVARCHAR(20) NOT NULL,
                    granted_at DATETIME2 NOT NULL CONSTRAINT DF_ConsentRecords_GrantedAt DEFAULT SYSUTCDATETIME(),
                    withdrawn_at DATETIME2 NULL,
                    CONSTRAINT CK_ConsentRecords_Purpose CHECK (purpose IN ('REGISTRATION_PROCESSING','ID_IMAGE_STORAGE','ETHNICITY','SELFIE')),
                    CONSTRAINT FK_ConsentRecords_Account FOREIGN KEY (account_id) REFERENCES dbo.UserAccounts(user_id));
                CREATE UNIQUE INDEX UX_ConsentRecords_Active ON dbo.ConsentRecords(account_id, purpose) WHERE withdrawn_at IS NULL;
                """),
        }));

        // ---- Foreign keys and indexes on existing tables ----
        migrationBuilder.Sql(string.Join("\n", new[]
        {
            AddForeignKey(Reg, "FK_BusinessRegistrations_AssignedTo", "FOREIGN KEY (assigned_to) REFERENCES dbo.UserAccounts(user_id)"),
            AddForeignKey(Reg, "FK_BusinessRegistrations_Filer", "FOREIGN KEY (filer_account_id) REFERENCES dbo.UserAccounts(user_id)"),
            AddForeignKey(Reg, "FK_BusinessRegistrations_OwnerAccount", "FOREIGN KEY (owner_account_id) REFERENCES dbo.UserAccounts(user_id)"),
            AddForeignKey(Reg, "FK_BusinessRegistrations_FeePayment", "FOREIGN KEY (fee_payment_id) REFERENCES dbo.PaymentTransactions(transaction_id)"),
            AddForeignKey("dbo.PaymentTransactions", "FK_PaymentTransactions_Registration", "FOREIGN KEY (registration_id) REFERENCES dbo.BusinessRegistrations(registration_id)"),
            AddForeignKey("dbo.RegistrationReviews", "FK_RegistrationReviews_ChangeRequest", "FOREIGN KEY (change_request_id) REFERENCES dbo.RegistrationChangeRequests(id)"),
            AddIndex(Reg, "UX_BusinessRegistrations_SimulatedCode",
                "CREATE UNIQUE INDEX UX_BusinessRegistrations_SimulatedCode ON dbo.BusinessRegistrations(household_business_code) WHERE certificate_source = 'SIMULATED';"),
            AddIndex(Reg, "UX_BusinessRegistrations_Receipt",
                "CREATE UNIQUE INDEX UX_BusinessRegistrations_Receipt ON dbo.BusinessRegistrations(ward_unit_id, receipt_number) WHERE receipt_number IS NOT NULL;"),
            AddIndex(Reg, "IX_BusinessRegistrations_Due",
                "CREATE INDEX IX_BusinessRegistrations_Due ON dbo.BusinessRegistrations(ward_unit_id, due_date) WHERE due_date IS NOT NULL;"),
            AddIndex(Reg, "IX_BusinessRegistrations_OwnerAccount",
                "CREATE INDEX IX_BusinessRegistrations_OwnerAccount ON dbo.BusinessRegistrations(owner_account_id) WHERE owner_account_id IS NOT NULL;"),
            AddIndex("dbo.PaymentTransactions", "IX_PaymentTransactions_Registration",
                "CREATE INDEX IX_PaymentTransactions_Registration ON dbo.PaymentTransactions(registration_id) WHERE registration_id IS NOT NULL;"),
            AddIndex("dbo.RegistrationReviews", "IX_RegistrationReviews_ChangeRequest",
                "CREATE INDEX IX_RegistrationReviews_ChangeRequest ON dbo.RegistrationReviews(change_request_id) WHERE change_request_id IS NOT NULL;"),
        }));

        // ---- Append-only triggers ----
        migrationBuilder.Sql(string.Join("\n", new[]
        {
            AppendOnly("RegistrationReviews", 51020, "RegistrationReviews is append-only: a recorded step is never rewritten or removed."),
            AppendOnly("RegistrationHistory", 51021, "RegistrationHistory is append-only."),
            AppendOnly("AuditLogs", 51022, "AuditLogs is append-only."),
        }));

        // ---- Reference data the application needs: the level ladder and each ward's tax office ----
        migrationBuilder.Sql($"""
            {Exec("""
                INSERT INTO dbo.VendorLevelDefinitions (level, name, description, required_checks)
                SELECT d.level, d.name, d.description, d.required_checks
                FROM (VALUES
                    (CAST(0 AS TINYINT), N'Tài khoản', N'Có tài khoản người bán đang hoạt động.', N'["ACCOUNT_ACTIVE"]'),
                    (CAST(1 AS TINYINT), N'Xác minh danh tính', N'CCCD đã được cán bộ đối chiếu và còn hạn.', N'["IDENTITY_VERIFIED","ID_NOT_EXPIRED"]'),
                    (CAST(2 AS TINYINT), N'Hồ sơ hộ kinh doanh đã duyệt', N'Được cấp Giấy chứng nhận đăng ký hộ kinh doanh; đủ điều kiện an toàn thực phẩm nếu bán đồ ăn.', N'["REGISTRATION_APPROVED","FOOD_SAFETY_OK"]'),
                    (CAST(3 AS TINYINT), N'Đủ điều kiện thuê ô', N'Không nợ phạt quá hạn, vi phạm dưới ngưỡng.', N'["NO_OVERDUE_PENALTY","VIOLATIONS_BELOW_THRESHOLD"]'),
                    (CAST(4 AS TINYINT), N'Đã kiểm tra thực địa', N'Phường kiểm tra thực địa đạt và đã niêm yết công khai không có phản đối.', N'["SITE_INSPECTION_PASSED","PUBLIC_NOTICE_CLEARED"]'),
                    (CAST(5 AS TINYINT), N'Uy tín', N'Vận hành ổn định theo ngưỡng cấu hình, không vi phạm gần đây.', N'["OPERATING_DAYS","NO_RECENT_VIOLATIONS"]')
                ) AS d(level, name, description, required_checks)
                WHERE NOT EXISTS (SELECT 1 FROM dbo.VendorLevelDefinitions AS x WHERE x.level = d.level);
                """)}
            {Exec("""
                INSERT INTO dbo.WardTaxOffices (ward_unit_id, tax_office_name, tax_office_address)
                SELECT u.unit_id, N'Thuế thành phố Đà Nẵng (cơ quan thuế quản lý ' + u.unit_name + N')', NULL
                FROM dbo.AdministrativeUnits AS u
                WHERE u.unit_type = 'WARD'
                  AND NOT EXISTS (SELECT 1 FROM dbo.WardTaxOffices AS t WHERE t.ward_unit_id = u.unit_id);
                """)}
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Rows using the new statuses, purposes and evidence types are put back on the old lists
        // before the narrower checks return.
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'dbo.TR_AuditLogs_AppendOnly', N'TR') IS NOT NULL DROP TRIGGER dbo.TR_AuditLogs_AppendOnly;
            IF OBJECT_ID(N'dbo.TR_RegistrationHistory_AppendOnly', N'TR') IS NOT NULL DROP TRIGGER dbo.TR_RegistrationHistory_AppendOnly;
            IF OBJECT_ID(N'dbo.TR_RegistrationReviews_AppendOnly', N'TR') IS NOT NULL DROP TRIGGER dbo.TR_RegistrationReviews_AppendOnly;

            IF OBJECT_ID(N'dbo.FK_BusinessRegistrations_FeePayment', N'F') IS NOT NULL ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT FK_BusinessRegistrations_FeePayment;
            IF OBJECT_ID(N'dbo.FK_PaymentTransactions_Registration', N'F') IS NOT NULL ALTER TABLE dbo.PaymentTransactions DROP CONSTRAINT FK_PaymentTransactions_Registration;

            IF OBJECT_ID(N'dbo.ConsentRecords', N'U') IS NOT NULL DROP TABLE dbo.ConsentRecords;
            IF OBJECT_ID(N'dbo.PersonalDataAccessLogs', N'U') IS NOT NULL DROP TABLE dbo.PersonalDataAccessLogs;
            IF OBJECT_ID(N'dbo.PublicNotices', N'U') IS NOT NULL DROP TABLE dbo.PublicNotices;
            IF OBJECT_ID(N'dbo.SiteInspections', N'U') IS NOT NULL DROP TABLE dbo.SiteInspections;
            IF OBJECT_ID(N'dbo.LevelEvents', N'U') IS NOT NULL DROP TABLE dbo.LevelEvents;
            IF OBJECT_ID(N'dbo.VendorLevels', N'U') IS NOT NULL DROP TABLE dbo.VendorLevels;
            IF OBJECT_ID(N'dbo.VendorLevelDefinitions', N'U') IS NOT NULL DROP TABLE dbo.VendorLevelDefinitions;
            IF OBJECT_ID(N'dbo.RegistrationHistory', N'U') IS NOT NULL DROP TABLE dbo.RegistrationHistory;
            IF OBJECT_ID(N'dbo.RegistrationReviews', N'U') IS NOT NULL DROP TABLE dbo.RegistrationReviews;
            IF OBJECT_ID(N'dbo.RegistrationChangeRequests', N'U') IS NOT NULL DROP TABLE dbo.RegistrationChangeRequests;
            IF OBJECT_ID(N'dbo.RegistrationDocuments', N'U') IS NOT NULL DROP TABLE dbo.RegistrationDocuments;
            IF OBJECT_ID(N'dbo.WardTaxOffices', N'U') IS NOT NULL DROP TABLE dbo.WardTaxOffices;
            IF OBJECT_ID(N'dbo.SupplementRequests', N'U') IS NOT NULL DROP TABLE dbo.SupplementRequests;
            IF OBJECT_ID(N'dbo.WardStaffFunctions', N'U') IS NOT NULL DROP TABLE dbo.WardStaffFunctions;
            IF OBJECT_ID(N'dbo.RegistrationReceiptCounters', N'U') IS NOT NULL DROP TABLE dbo.RegistrationReceiptCounters;
            IF OBJECT_ID(N'dbo.WorkingCalendarHolidays', N'U') IS NOT NULL DROP TABLE dbo.WorkingCalendarHolidays;
            """);

        migrationBuilder.Sql("""
            IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_PaymentTransactions_Purpose' AND definition LIKE N'%REGISTRATION_FEE%')
            BEGIN
                ALTER TABLE dbo.PaymentTransactions DROP CONSTRAINT CK_PaymentTransactions_PurposeMatchesTarget;
                ALTER TABLE dbo.PaymentTransactions DROP CONSTRAINT CK_PaymentTransactions_Purpose;
                DELETE FROM dbo.PaymentTransactions WHERE payment_purpose = 'REGISTRATION_FEE';
                ALTER TABLE dbo.PaymentTransactions ADD CONSTRAINT CK_PaymentTransactions_Purpose CHECK (payment_purpose IN ('RENTAL_FEE','PENALTY','ORDER'));
                ALTER TABLE dbo.PaymentTransactions ADD CONSTRAINT CK_PaymentTransactions_PurposeMatchesTarget CHECK (
                    (payment_purpose = 'RENTAL_FEE' AND fee_item_id IS NOT NULL AND penalty_id IS NULL AND order_id IS NULL)
                 OR (payment_purpose = 'PENALTY' AND penalty_id IS NOT NULL AND fee_item_id IS NULL AND order_id IS NULL)
                 OR (payment_purpose = 'ORDER' AND order_id IS NOT NULL AND fee_item_id IS NULL AND penalty_id IS NULL));
            END;
            IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RegistrationEvidence_Type' AND definition LIKE N'%FOOD_SAFETY_CERTIFICATE%')
            BEGIN
                ALTER TABLE dbo.RegistrationEvidence DROP CONSTRAINT CK_RegistrationEvidence_Type;
                UPDATE dbo.RegistrationEvidence SET evidence_type = 'OTHER' WHERE evidence_type IN ('FILER_AUTHORIZATION','FOOD_SAFETY_CERTIFICATE');
                ALTER TABLE dbo.RegistrationEvidence ADD CONSTRAINT CK_RegistrationEvidence_Type CHECK (evidence_type IN ('IDENTITY_DOCUMENT','IDENTITY_DOCUMENT_BACK','PORTRAIT_SELFIE','BUSINESS_LICENSE','ADDRESS_PROOF','OTHER','HOUSEHOLD_MEMBER_ID','HOUSEHOLD_MEETING_MINUTES','HOUSEHOLD_AUTHORIZATION','BUSINESS_CERTIFICATE'));
            END;
            IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_BusinessRegistrations_Status' AND definition LIKE N'%AWAITING_TAX_CODE%')
            BEGIN
                ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT CK_BusinessRegistrations_Status;
                ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT CK_BusinessRegistrations_Certificate;
                UPDATE dbo.BusinessRegistrations SET registration_status = 'UNDER_REVIEW' WHERE registration_status IN ('RECEIVED','PENDING_APPROVAL','AWAITING_TAX_CODE');
                UPDATE dbo.BusinessRegistrations SET registration_status = 'APPROVED' WHERE registration_status = 'SUSPENDED';
                ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_Status CHECK (registration_status IN ('DRAFT','SUBMITTED','UNDER_REVIEW','MORE_INFORMATION_REQUIRED','APPROVED','REJECTED','WITHDRAWN','TERMINATED'));
                ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_Certificate CHECK ((certificate_number IS NULL AND certificate_issued_at IS NULL) OR (certificate_number IS NOT NULL AND certificate_issued_at IS NOT NULL AND registration_status IN ('APPROVED','WITHDRAWN','TERMINATED')));
            END;
            """);

        var drops = new List<string>
        {
            DropIndex(Reg, "UX_BusinessRegistrations_SimulatedCode"),
            DropIndex(Reg, "UX_BusinessRegistrations_Receipt"),
            DropIndex(Reg, "IX_BusinessRegistrations_Due"),
            DropIndex(Reg, "IX_BusinessRegistrations_OwnerAccount"),
            DropIndex("dbo.PaymentTransactions", "IX_PaymentTransactions_Registration"),
        };
        foreach (var fk in new[] { "FK_BusinessRegistrations_AssignedTo", "FK_BusinessRegistrations_Filer", "FK_BusinessRegistrations_OwnerAccount" })
            drops.Add($"IF OBJECT_ID(N'dbo.{fk}', N'F') IS NOT NULL ALTER TABLE {Reg} DROP CONSTRAINT {fk};");
        foreach (var ck in new[]
                 {
                     "CK_BusinessRegistrations_FoodSafetyMode", "CK_BusinessRegistrations_FoodSafetyCertificate",
                     "CK_BusinessRegistrations_PostAudit", "CK_BusinessRegistrations_Suspension", "CK_BusinessRegistrations_Filer",
                     "CK_BusinessRegistrations_CertificateSource", "CK_BusinessRegistrations_Receipt",
                 })
            drops.Add($"IF OBJECT_ID(N'dbo.{ck}', N'C') IS NOT NULL ALTER TABLE {Reg} DROP CONSTRAINT {ck};");
        foreach (var ck in new[] { "CK_WardRegistrationPolicies_StreetFood", "CK_WardRegistrationPolicies_Fee", "CK_WardRegistrationPolicies_Days" })
            drops.Add($"IF OBJECT_ID(N'dbo.{ck}', N'C') IS NOT NULL ALTER TABLE dbo.WardRegistrationPolicies DROP CONSTRAINT {ck};");

        foreach (var (table, column) in new[]
                 {
                     (Reg, "household_business_name"), (Reg, "fee_paid_at"), (Reg, "fee_payment_id"), (Reg, "receipt_number"),
                     (Reg, "received_at"), (Reg, "due_date"), (Reg, "assigned_to"), (Reg, "assigned_at"), (Reg, "certificate_source"),
                     (Reg, "certificate_signed_by"), (Reg, "managing_tax_office"), (Reg, "food_safety_mode"),
                     (Reg, "food_safety_certificate_number"), (Reg, "food_safety_certificate_issued_on"),
                     (Reg, "food_safety_certificate_expires_on"), (Reg, "food_safety_reminded_at"), (Reg, "suspended_from"),
                     (Reg, "suspended_to"), (Reg, "terminated_at"), (Reg, "certificate_change_count"), (Reg, "certificate_changed_at"),
                     (Reg, "certificate_reissue_count"), (Reg, "owner_name"), (Reg, "post_audit_status"), (Reg, "post_audit_selected_at"),
                     (Reg, "post_audit_by"), (Reg, "post_audit_at"), (Reg, "post_audit_note"), (Reg, "filer_account_id"),
                     (Reg, "owner_account_id"), (Reg, "filer_relationship"), (Reg, "filer_authorization_evidence_id"),
                     (Reg, "owner_confirmed_at"),
                     ("dbo.WardRegistrationPolicies", "registration_fee_amount"), ("dbo.WardRegistrationPolicies", "processing_days"),
                     ("dbo.WardRegistrationPolicies", "street_food_max_labor"), ("dbo.SidewalkSlots", "is_prime"),
                     ("dbo.PaymentTransactions", "registration_id"), ("dbo.AuditLogs", "before_json"), ("dbo.AuditLogs", "after_json"),
                     ("dbo.AuditLogs", "ip_address"),
                 })
        {
            drops.Add(DropColumn(table, column));
        }
        migrationBuilder.Sql(string.Join("\n", drops));
    }

    private static string AddColumn(string table, string column, string definition) =>
        $"IF COL_LENGTH(N'{table}', N'{column}') IS NULL ALTER TABLE {table} ADD {column} {definition};";

    /// <summary>Drops the column and any default constraint on it (named or not).</summary>
    private static string DropColumn(string table, string column) => $"""
        IF COL_LENGTH(N'{table}', N'{column}') IS NOT NULL
        BEGIN
            DECLARE @df_{column} NVARCHAR(256) = (SELECT d.name FROM sys.default_constraints AS d
                JOIN sys.columns AS c ON c.object_id = d.parent_object_id AND c.column_id = d.parent_column_id
                WHERE d.parent_object_id = OBJECT_ID(N'{table}') AND c.name = N'{column}');
            IF @df_{column} IS NOT NULL EXEC(N'ALTER TABLE {table} DROP CONSTRAINT [' + @df_{column} + N']');
            EXEC(N'ALTER TABLE {table} DROP COLUMN {column}');
        END;
        """;

    private static string AddCheck(string table, string name, string expression) =>
        $"IF OBJECT_ID(N'dbo.{name}', N'C') IS NULL {Exec($"ALTER TABLE {table} ADD CONSTRAINT {name} CHECK ({expression});")}";

    /// <summary>Replaces a CHECK whose current definition does not yet contain <paramref name="marker"/>.</summary>
    private static string ReplaceCheck(string table, string name, string marker, string expression) => $"""
        IF NOT EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'{name}' AND definition LIKE N'%{marker}%')
        BEGIN
            IF OBJECT_ID(N'dbo.{name}', N'C') IS NOT NULL ALTER TABLE {table} DROP CONSTRAINT {name};
            {Exec($"ALTER TABLE {table} ADD CONSTRAINT {name} CHECK ({expression});")}
        END;
        """;

    private static string AddForeignKey(string table, string name, string definition) =>
        $"IF OBJECT_ID(N'dbo.{name}', N'F') IS NULL {Exec($"ALTER TABLE {table} ADD CONSTRAINT {name} {definition};")}";

    private static string AddIndex(string table, string name, string create) =>
        $"IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'{name}' AND object_id = OBJECT_ID(N'{table}')) {Exec(create)}";

    private static string DropIndex(string table, string name) =>
        $"IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'{name}' AND object_id = OBJECT_ID(N'{table}')) DROP INDEX {name} ON {table};";

    private static string CreateTable(string name, string create) =>
        $"IF OBJECT_ID(N'dbo.{name}', N'U') IS NULL BEGIN {Exec(create)} END;";

    private static string AppendOnly(string table, int error, string message) =>
        $"IF OBJECT_ID(N'dbo.TR_{table}_AppendOnly', N'TR') IS NULL {Exec($"CREATE TRIGGER dbo.TR_{table}_AppendOnly ON dbo.{table} INSTEAD OF UPDATE, DELETE AS BEGIN SET NOCOUNT ON; THROW {error}, N'{message}', 1; END;")}";

    /// <summary>Wraps one statement in EXEC(N'...'), doubling its quotes.</summary>
    private static string Exec(string sql) => $"EXEC(N'{sql.Replace("'", "''")}');";
}
