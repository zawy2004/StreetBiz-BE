/* ============================================================
   StreetBiz — SQL Server Database Schema (T-SQL)
   Rebuilt to match the Sidewalk-first pivot finalized in Report 3
   (9 actors, 115 use cases, Core = registration/rental/permit/fee/
   penalty compliance workflow; Phase 2 = gated prepaid pickup-only
   marketplace). Generated fresh — does not extend any prior schema.

   Conventions:
   - Engine: SQL Server (T-SQL). Confirmed per project ways-of-working.
   - Surrogate keys: INT IDENTITY for small reference/config tables,
     BIGINT IDENTITY for transactional tables.
   - Enums: no native ENUM type in SQL Server — modelled as
     NVARCHAR + CHECK constraint for readability and easy ALTER.
   - Money: VND has no circulating subunit, so monetary columns use
     DECIMAL(18,0) rather than DECIMAL(18,2).
   - Timestamps: DATETIME2, stored in UTC (SYSUTCDATETIME()); the
     Asia/Ho_Chi_Minh display conversion (UI-09) happens in the app layer.
   - Forward references (PaymentTransactions -> Orders) are added via
     ALTER TABLE at the end of the script to keep CREATE TABLE order
     dependency-clean top to bottom.
   - This script creates structural/simple constraints only, plus nine
     triggers and two views for rules that no CHECK constraint can express
     because they span rows, tables or time:
       TR_RentalContracts_NoOverlap          — one slot, one tenant at a time
       TR_RentalContracts_NoCancelWithDebt   — SIDE-07 is not an exit from money owed
       TR_Penalties_RequireIdentifiedOffender — cannot bill an unknown person
       TR_Storefronts_Phase2Gate             — BR-48 marketplace entry gate
       TR_RefundTransactions_NotMoreThanPaid — never refund more than came in
       TR_MenuItemPriceHistory_AppendOnly    — a posted price, once recorded, is
                                               never rewritten or removed
       TR_RegistrationReviews_AppendOnly     — a recorded ward step is never rewritten
       TR_RegistrationHistory_AppendOnly     — the certified versions stay as they were
       TR_AuditLogs_AppendOnly               — audit rows are never changed (Bước 10)
       vw_PermitValidity                     — the only correct answer to
                                               "is this QR good right now",
                                               derived from permit AND contract
       vw_VendorRatings                      — single answer to "what is this
                                               vendor's rating", since Phase 1
                                               comments and Phase 2 reviews are
                                               two different populations
     The two write-skew triggers (NoOverlap, NotMoreThanPaid) and the debt
     check take UPDLOCK/HOLDLOCK: under READ_COMMITTED_SNAPSHOT (if it is ever
     turned on for the database), an unhinted read sees a stale snapshot
     and two concurrent transactions each conclude they are the only one.
     Other cross-table business rules that need multi-row or workflow-state
     checks (e.g. BR-11 geofence radius, BR-12 one active adjacent
     contract per registration, BR-24 no-automatic-priority conflict
     resolution, BR-41 AI outputs never auto-decide) are enforced in
     the application/service layer, not the database, and are noted
     inline where relevant.
   - Two kinds of "this column may only point at a certain kind of row" are
     enforced the same way, because SQL Server cannot express either in a
     CHECK: the referencing table declares a persisted computed column holding
     a constant, and references the target on a composite key.
       ward_unit_id  -> must be a WARD, never a province or a district
                        (UQ_AdministrativeUnits_IdType makes it legal)
       reviewed_by / recorded_by / created_by / waived_by / resolved_by
                     -> must be an account holding the role that use case
                        assigns: WARD_AUTHORITY for the sidewalk and penalty
                        workflow, PLATFORM_ADMIN for the marketplace catalogue
                        and moderation (UQ_UserAccounts_IdRole makes it legal).
                        PermitScanLogs.scanner_role is conditional: a
                        WARD_INSPECTION demands a ward officer, a PUBLIC_CHECK
                        (BUY-02) is open to anyone or to nobody.
     Columns legitimately open to more than one role - ReportExports
     (WARD-14/15 and ADM-06/07), AIAssistanceLogs, OrderStatusHistory - carry
     no such constraint, and RentalContracts.cancelled_by belongs to the
     contract's own vendor rather than to a role, so it is left to the service
     layer.
   ============================================================ */

/* ============================================================
   HOW THE DATABASE IS BUILT

   The database is built from exactly TWO scripts, run in this order on an
   empty database:
     db/StreetBiz_SQL_Server.sql   this file: schema + reference data
                                   (roles, wards, violation catalogue) + EF history stamp
     db/StreetBiz_Demo_Seed.sql    demo accounts and a full demo scenario (dev only)
   scripts/setup-local-db.ps1 runs both; add -Recreate to drop and rebuild.

   This file is the single source of truth for the schema, and the API never
   runs schema changes (docs/database.md). To change the schema, edit the
   CREATE TABLE / constraint / index here -- not an ALTER or patch script in a
   side file -- keep db/StreetBiz_Demo_Seed.sql in step, and rebuild an empty
   database to verify. New reference data (a role, a ward, a violation type)
   goes in section 10 of this file.
   ============================================================ */

-- CREATE DATABASE StreetBizDB;
-- GO
-- USE StreetBizDB;
-- GO

-- Required by the filtered unique index on ShoppingCarts. SSMS sets this ON by
-- default, sqlcmd does not, so state it explicitly or the script fails there.
SET QUOTED_IDENTIFIER ON;
GO


/* ============================================================
   1. IDENTITY & ADMINISTRATIVE REFERENCE
   ============================================================ */

CREATE TABLE AdministrativeUnits (
    unit_id         INT IDENTITY(1,1)  PRIMARY KEY,
    unit_type       NVARCHAR(20)       NOT NULL,
    unit_name       NVARCHAR(200)      NOT NULL,
    parent_unit_id  INT                NULL,
    created_at      DATETIME2          NOT NULL DEFAULT SYSUTCDATETIME(),
    contact_name    NVARCHAR(150)      NULL,  -- ward contact shown on the slot detail panel
    contact_phone   NVARCHAR(20)       NULL,
    -- WARD only: the State Treasury account fines of this ward are paid into (Điều 78 Luật XLVPHC).
    -- Copied onto each sanction decision so the household sees where to pay.
    treasury_account_number NVARCHAR(50)   NULL,
    treasury_account_name   NVARCHAR(150)  NULL,  -- e.g. "Kho bạc Nhà nước khu vực ..."
    treasury_bank_name      NVARCHAR(150)  NULL,  -- the bank holding it, if paid by bank transfer
    CONSTRAINT CK_AdministrativeUnits_Type
        CHECK (unit_type IN ('PROVINCE','DISTRICT','WARD')),
    -- redundant as a key, but required as the target of the composite
    -- (unit_id, unit_type) foreign keys that pin ward_unit_id to a WARD
    CONSTRAINT UQ_AdministrativeUnits_IdType
        UNIQUE (unit_id, unit_type),
    CONSTRAINT FK_AdministrativeUnits_Parent
        FOREIGN KEY (parent_unit_id) REFERENCES AdministrativeUnits(unit_id)
);

-- GUEST is deliberately absent: an unauthenticated visitor is an actor in the
-- use-case model but never a row here, and a role code no account can hold is
-- dead data. Guest capability is decided by the absence of a token, not by a
-- role lookup.
--
-- role_code is the primary key rather than a surrogate id. Every table that
-- records "a ward officer decided this" or "an administrator did this" carries
-- a composite foreign key ending in a constant role code, and a constant can
-- only be written against a value that is stable and known at DDL time.
CREATE TABLE Roles (
    role_code   NVARCHAR(30)   PRIMARY KEY,
    role_name   NVARCHAR(100)  NOT NULL,
    CONSTRAINT CK_Roles_Code
        CHECK (role_code IN ('CUSTOMER','VENDOR','WARD_AUTHORITY','PLATFORM_ADMIN'))
);

-- AUTH subsystem: unified identity for all roles (AUTH-01..09)
CREATE TABLE UserAccounts (
    user_id             BIGINT IDENTITY(1,1)  PRIMARY KEY,
    phone_number        NVARCHAR(15)          NOT NULL UNIQUE,
    password_hash       NVARCHAR(255)         NOT NULL,
    full_name           NVARCHAR(150)         NULL,
    role_code           NVARCHAR(30)          NOT NULL,
    ward_unit_id        INT                   NULL,  -- ward the user operates/lives in, or (Ward Authority) administers
    -- constant, persisted, and only here so the composite FK below can force
    -- ward_unit_id to reference a WARD row rather than a province or district
    ward_unit_type      AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    account_status      NVARCHAR(20)          NOT NULL DEFAULT 'ACTIVE',
    phone_verified_at   DATETIME2             NULL,
    -- AUTH: sign-in lockout -- consecutive bad-password attempts and, once the
    -- threshold is hit, the UTC instant the account unlocks.
    failed_login_count  INT                   NOT NULL DEFAULT 0,
    lockout_until       DATETIME2             NULL,
    created_at          DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at          DATETIME2             NULL,
    -- WARD-13: fixed title printed under a sanction decision (e.g. N'Chủ tịch UBND Phường ...').
    -- Set out of band by a platform admin, never typed by the officer; NULL = this account
    -- cannot sign sanction decisions.
    sanction_authority_title NVARCHAR(100)   NULL,
    -- Profile photo: a URL issued by POST /api/account/avatar (public, re-encoded 256x256 JPEG).
    avatar_url               NVARCHAR(500)   NULL,
    -- Transactional email (registration results, receipts, permit expiry). Optional: sign-in stays
    -- phone-based. Set only once the owner typed back the code mailed to it (EmailVerifications),
    -- so nothing personal is ever mailed to an address nobody proved they read.
    email                    NVARCHAR(254)   NULL,
    email_verified_at        DATETIME2       NULL,
    -- The owner may keep the address but stop the mails (the in-app notifications stay).
    email_notifications_enabled BIT          NOT NULL DEFAULT 1,
    CONSTRAINT CK_UserAccounts_Status
        CHECK (account_status IN ('ACTIVE','SUSPENDED','DEACTIVATED')),
    -- redundant as a key (user_id is already unique), but required as the
    -- target of every (actor_id, role) composite foreign key in this schema
    CONSTRAINT UQ_UserAccounts_IdRole
        UNIQUE (user_id, role_code),
    CONSTRAINT FK_UserAccounts_Role
        FOREIGN KEY (role_code) REFERENCES Roles(role_code),
    -- NULL ward_unit_id skips the check entirely (SQL Server MATCH SIMPLE),
    -- which is what a platform admin with no ward needs
    CONSTRAINT FK_UserAccounts_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type)
);
-- NOTE: one role per account. A vendor therefore browses and orders with the
-- same account they sell from; nothing in this schema forbids it, because
-- Orders.customer_user_id has no role restriction. If the two must be kept
-- apart, that is an application-layer rule, not a schema one.

-- AUTH-08 / AUTH-09
CREATE TABLE UserSessions (
    session_id          BIGINT IDENTITY(1,1)  PRIMARY KEY,
    user_id             BIGINT                NOT NULL,
    -- SHA-256 of the refresh token. The raw token is returned to the client
    -- once and never stored, so a leaked table cannot be replayed. This column
    -- is what makes AUTH-09 (revoke a specific device) actually enforceable:
    -- without it, revoked_at has nothing to match an incoming request against.
    refresh_token_hash  VARBINARY(32)         NOT NULL,
    device_info         NVARCHAR(255)         NULL,
    ip_address          NVARCHAR(45)          NULL,
    expires_at          DATETIME2             NOT NULL,
    created_at          DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    last_active_at      DATETIME2             NULL,
    revoked_at          DATETIME2             NULL,
    CONSTRAINT UQ_UserSessions_TokenHash
        UNIQUE (refresh_token_hash),
    CONSTRAINT FK_UserSessions_User
        FOREIGN KEY (user_id) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_UserSessions_User ON UserSessions(user_id);

-- AUTH-01/02: phone verification. Keyed by phone_number rather than user_id
-- because a registration OTP is issued before any UserAccounts row exists.
-- The code itself is hashed for the same reason password_hash is: a dump of
-- this table must not let anyone complete someone else's verification.
CREATE TABLE OtpChallenges (
    challenge_id    BIGINT IDENTITY(1,1)  PRIMARY KEY,
    phone_number    NVARCHAR(15)          NOT NULL,
    purpose         NVARCHAR(20)          NOT NULL,
    code_hash       VARBINARY(32)         NOT NULL,  -- HMAC-SHA256 of the OTP, keyed by Otp:HashKey (never the plain code)
    attempt_count   TINYINT               NOT NULL DEFAULT 0,
    max_attempts    TINYINT               NOT NULL DEFAULT 5,
    expires_at      DATETIME2             NOT NULL,
    consumed_at     DATETIME2             NULL,
    created_at      DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_OtpChallenges_Purpose
        CHECK (purpose IN ('REGISTRATION','LOGIN','PASSWORD_RESET','PHONE_CHANGE')),
    CONSTRAINT CK_OtpChallenges_Attempts
        CHECK (attempt_count <= max_attempts)
);
CREATE INDEX IX_OtpChallenges_Lookup ON OtpChallenges(phone_number, purpose, expires_at);

-- Proving an email address before UserAccounts.email is set: a 6-digit code mailed to it,
-- hashed like OtpChallenges (HMAC-SHA256 keyed by Otp:HashKey, never the plain code).
CREATE TABLE EmailVerifications (
    verification_id BIGINT IDENTITY(1,1)  PRIMARY KEY,
    user_id         BIGINT                NOT NULL,
    email           NVARCHAR(254)         NOT NULL,
    code_hash       VARBINARY(32)         NOT NULL,
    attempt_count   TINYINT               NOT NULL DEFAULT 0,
    max_attempts    TINYINT               NOT NULL DEFAULT 5,
    expires_at      DATETIME2             NOT NULL,
    consumed_at     DATETIME2             NULL,
    created_at      DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_EmailVerifications_Attempts
        CHECK (attempt_count <= max_attempts),
    CONSTRAINT FK_EmailVerifications_User
        FOREIGN KEY (user_id) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_EmailVerifications_User ON EmailVerifications(user_id, created_at);

-- Push notification targets. Notifications holds the in-app record; this holds
-- the device to actually deliver it to. Without it a mobile client can be
-- notified only while it is open.
CREATE TABLE UserDevices (
    user_device_id      BIGINT IDENTITY(1,1)  PRIMARY KEY,
    user_id             BIGINT                NOT NULL,
    device_identifier   NVARCHAR(180)         NOT NULL,  -- stable per install
    platform            NVARCHAR(20)          NOT NULL,
    push_token          NVARCHAR(500)         NULL,      -- FCM registration token
    is_active           BIT                   NOT NULL DEFAULT 1,
    last_seen_at        DATETIME2             NULL,
    created_at          DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_UserDevices_Platform
        CHECK (platform IN ('ANDROID','IOS','WEB')),
    CONSTRAINT UQ_UserDevices_Device
        UNIQUE (user_id, device_identifier),
    CONSTRAINT FK_UserDevices_User
        FOREIGN KEY (user_id) REFERENCES UserAccounts(user_id)
);
-- FCM reassigns a token to whichever install currently owns it, so the same
-- token must never sit on two rows or one push is delivered twice.
CREATE UNIQUE INDEX UQ_UserDevices_PushToken
    ON UserDevices(push_token)
    WHERE push_token IS NOT NULL;
CREATE INDEX IX_UserDevices_ActiveByUser
    ON UserDevices(user_id)
    WHERE is_active = 1;


/* ============================================================
   2. VENDOR BUSINESS REGISTRATION (REG)
   ============================================================ */

CREATE TABLE Vendors (
    vendor_id   BIGINT IDENTITY(1,1)  PRIMARY KEY,
    user_id     BIGINT                NOT NULL UNIQUE,
    created_at  DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_Vendors_User
        FOREIGN KEY (user_id) REFERENCES UserAccounts(user_id)
);

-- REG-01..05, WARD-04..06. vendor_type declared per registration (BR-05).
-- BR-06 (Nghị định 168/2025, migration 20261210090000_HouseholdEntryRoutesAndLocations): one live
-- registration per vendor account (UX_BusinessRegistrations_OneLivePerVendor) and one identification
-- number in one live registration nationwide (RegistrationIdentityClaims). A household trading at
-- several points adds BusinessLocations to its one registration.
CREATE TABLE BusinessRegistrations (
    registration_id           BIGINT IDENTITY(1,1)  PRIMARY KEY,
    vendor_id                 BIGINT                NOT NULL,
    vendor_type               NVARCHAR(20)          NOT NULL,
    display_name              NVARCHAR(180)         NOT NULL,
    declared_address          NVARCHAR(500)         NULL,
    address_latitude          DECIMAL(9,6)          NULL,
    address_longitude         DECIMAL(9,6)          NULL,
    ward_unit_id              INT                   NOT NULL,
    ward_unit_type            AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    registration_status       NVARCHAR(30)          NOT NULL DEFAULT 'SUBMITTED',
    fast_track_flag           BIT                   NOT NULL DEFAULT 0,  -- REG-06
    reviewed_by               BIGINT                NULL,
    reviewer_role         AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    review_decision_reason    NVARCHAR(500)         NULL,
    reviewed_at               DATETIME2             NULL,
    created_at                DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at                DATETIME2             NULL,
    -- Owner identity (Mau so 01, Phu luc II, Thong tu 68/2025/TT-BTC). id_number is the
    -- real CCCD number read by AI-OCR (AIC-01) -- never the phone number.
    id_number                 NVARCHAR(12)          NULL,
    id_type                   NVARCHAR(20)          NULL,
    id_issued_date            DATE                  NULL,
    id_issued_place           NVARCHAR(150)         NULL,
    owner_date_of_birth       DATE                  NULL,
    owner_gender              NVARCHAR(10)          NULL,
    owner_ethnicity           NVARCHAR(50)          NULL,
    owner_nationality         NVARCHAR(50)          NULL
        CONSTRAINT DF_BusinessRegistrations_owner_nationality DEFAULT (N'Việt Nam'),
    permanent_address         NVARCHAR(300)         NULL,
    contact_address           NVARCHAR(300)         NULL,
    -- Business line and scale.
    business_line             NVARCHAR(300)         NULL,
    business_line_code        NVARCHAR(20)          NULL,
    capital_amount            DECIMAL(18,0)         NULL,
    labor_count               INT                   NULL,
    planned_start_date        DATE                  NULL,
    -- Separate, explicit consents / declarations (Nghi dinh 356/2025/ND-CP: biometric
    -- consent must be its own unbundled action; food-safety is a self-declared commitment,
    -- not a certificate upload).
    biometric_consent_at      DATETIME2             NULL,
    food_safety_commitment_at DATETIME2             NULL,
    -- KYC gate: a ward officer's manual confirmation against the physical/chip CCCD.
    -- AI-OCR is decision support only (BR-41) and never substitutes for this; an APPROVE
    -- decision requires identity_verified_at (enforced in the application layer).
    identity_verified_by      BIGINT                NULL,
    identity_verified_at      DATETIME2             NULL,
    identity_verification_note NVARCHAR(500)        NULL,
    -- Last AI document-check result, cached so a detail page does not call the provider again.
    ai_check_result           NVARCHAR(MAX)         NULL,
    ai_checked_at             DATETIME2             NULL,
    -- The registration procedure at the commune office (HkdProcedure): each filing gets a receipt
    -- naming the day the result is due (03 working days); the fee is recorded before approval;
    -- approval issues the household business registration certificate.
    submitted_at              DATETIME2             NULL,
    filing_count              INT                   NOT NULL
        CONSTRAINT DF_BusinessRegistrations_FilingCount DEFAULT 0,
    result_due_on             DATE                  NULL,
    fee_status                NVARCHAR(10)          NULL,
    fee_amount                DECIMAL(18,0)         NULL,
    fee_receipt_number        NVARCHAR(50)          NULL,
    fee_recorded_by           BIGINT                NULL,
    fee_recorded_at           DATETIME2             NULL,
    certificate_number        NVARCHAR(30)          NULL,
    certificate_issued_at     DATETIME2             NULL,
    -- Mẫu số 1 Phụ lục II, Thông tư 68/2025/TT-BTC (migration 20261209090000_Form68HouseholdRegistrationData).
    -- Mục 6: an individual registers alone, or household members register together.
    registration_form         NVARCHAR(20)          NOT NULL
        CONSTRAINT DF_BusinessRegistrations_RegistrationForm DEFAULT 'INDIVIDUAL',
    business_name_foreign     NVARCHAR(180)         NULL,
    business_name_short       NVARCHAR(60)          NULL,
    hq_phone                  VARCHAR(20)           NULL,
    -- Ô "Không kinh doanh tại trụ sở"; always 1 for an ITINERANT household (CK below).
    no_fixed_location         BIT                   NOT NULL
        CONSTRAINT DF_BusinessRegistrations_NoFixedLocation DEFAULT 0,
    current_address           NVARCHAR(300)         NULL,  -- nơi ở hiện tại
    -- Takes over from id_issued_date/id_issued_place (kept for older files, no longer required).
    id_expiry_date            DATE                  NULL,
    tax_notice_address        NVARCHAR(300)         NULL,  -- mục 5.1
    -- Mục 5.4. PRESUMPTIVE is offered only where WardRegistrationPolicies.allow_presumptive_vat = 1.
    vat_method                NVARCHAR(20)          NOT NULL
        CONSTRAINT DF_BusinessRegistrations_VatMethod DEFAULT 'DECLARATION',
    -- The form's four commitments, each stamped when the applicant ticked it.
    commit_data_sharing_at    DATETIME2             NULL,
    commit_eligibility_at     DATETIME2             NULL,
    commit_premises_at        DATETIME2             NULL,  -- only when no_fixed_location = 0
    commit_truthful_at        DATETIME2             NULL,
    -- Luật 91/2025/QH15, Nghị định 356/2025/NĐ-CP: consent to process sensitive data, kept as proof.
    ethnicity_consent_at      DATETIME2             NULL,
    id_image_consent_at       DATETIME2             NULL,
    -- The applicant reviewed the fields pre-filled from the CCCD photo (OCR never decides alone).
    ocr_confirmed_at          DATETIME2             NULL,
    -- Bước 2: how the vendor came in. EXISTING_CERTIFICATE = already holds a household business
    -- certificate (the officer only compares it); NEW_REGISTRATION = the full Mẫu số 1 procedure;
    -- EXEMPT_ITINERANT = a low-income street seller exempt under khoản 3 Điều 82 Nghị định 168/2025
    -- ("Hồ sơ người bán": no household business, no code, no certificate).
    entry_route               NVARCHAR(30)          NOT NULL
        CONSTRAINT DF_BusinessRegistrations_EntryRoute DEFAULT 'NEW_REGISTRATION',
    household_business_code   NVARCHAR(30)          NULL,  -- EXISTING_CERTIFICATE: mã số hộ kinh doanh
    existing_certificate_issued_on DATE             NULL,
    existing_certificate_issuer NVARCHAR(150)       NULL,
    low_income_declared_at    DATETIME2             NULL,  -- EXEMPT_ITINERANT self-declaration
    -- The name as Mẫu số 1 writes it ("HỘ KINH DOANH " + the proper name, in capitals), derived by the
    -- API from display_name on every save; display_name stays the shop's name. NULL for a seller's file.
    household_business_name   NVARCHAR(200)         NULL,
    -- Bước 4: the registration fee paid online (payOS, REGISTRATION_FEE) before the filing goes to
    -- the ward; fee_amount/fee_status/fee_receipt_number above record it like a fee paid at the desk.
    fee_paid_at               DATETIME2             NULL,
    fee_payment_id            BIGINT                NULL,  -- FK added in section 8
    -- Bước 4/5: accepted at reception (status RECEIVED): the receipt "{ward}-{yyMMdd}-{0001}", unique
    -- in the ward, when, and the day the result is due (WardRegistrationPolicies.processing_days
    -- working days later, WorkingCalendarHolidays respected).
    receipt_number            NVARCHAR(30)          NULL,
    received_at               DATETIME2             NULL,
    due_date                  DATE                  NULL,
    -- Bước 5: reception -> assignment -> review -> decision. The specialist the file is assigned to
    -- (RECEIVED -> UNDER_REVIEW, by an approver or to the least-loaded specialist) and when.
    assigned_to               BIGINT                NULL,
    assigned_at               DATETIME2             NULL,
    -- Bước 6: after the approver's APPROVE (AWAITING_TAX_CODE) the tax registration issues the code
    -- (household_business_code above) -- SIMULATED here, never a real tax service -- or, for a household
    -- that already holds a certificate, the officer confirms its real code (EXTERNAL).
    certificate_source        NVARCHAR(20)          NULL,
    certificate_signed_by     NVARCHAR(200)         NULL,  -- "Chức danh - Họ tên" printed under the certificate
    managing_tax_office       NVARCHAR(200)         NULL,  -- from WardTaxOffices
    -- Bước 7: food safety. The mode is worked out by the API on every save from the main line
    -- (BusinessLineCatalog.is_food_related) and the vendor type / scale: street food signs the
    -- commitment (food_safety_commitment_at above), any other food business holds a certificate.
    -- A condition for vendor level 2 and above, never for the household business certificate.
    food_safety_mode          NVARCHAR(20)          NULL,
    food_safety_certificate_number NVARCHAR(50)     NULL,
    food_safety_certificate_issued_on DATE          NULL,
    food_safety_certificate_expires_on DATE         NULL,
    food_safety_reminded_at   DATETIME2             NULL,  -- the "expires in 30 days" reminder sent
    -- Bước 9: suspension as notified (Mẫu số 3) -- SUSPENDED from suspended_from, back to APPROVED
    -- the day after suspended_to (the daily job); termination (Mẫu số 4); how many times the
    -- certificate was changed (Mẫu số 2, "đăng ký thay đổi lần thứ n") and re-issued (Mẫu số 5);
    -- owner_name once a change names a new household head (else the account's name is printed).
    suspended_from            DATE                  NULL,
    suspended_to              DATE                  NULL,
    terminated_at             DATETIME2             NULL,
    certificate_change_count  INT                   NOT NULL DEFAULT 0,
    certificate_changed_at    DATETIME2             NULL,
    certificate_reissue_count INT                   NOT NULL DEFAULT 0,
    owner_name                NVARCHAR(150)         NULL,
    -- Bước 10: the weekly random post-audit (hậu kiểm) of approved files. PENDING when sampled;
    -- the officer records PASSED / NEEDS_ADJUSTMENT / VIOLATION (a violation demotes the vendor
    -- and asks for a correction).
    post_audit_status         NVARCHAR(20)          NULL,
    post_audit_selected_at    DATETIME2             NULL,
    post_audit_by             BIGINT                NULL,
    post_audit_at             DATETIME2             NULL,
    post_audit_note           NVARCHAR(500)         NULL,
    -- Bước 7: filed on someone else's behalf. The account that files (filer) is the registration's
    -- vendor; the household head confirms in their own account (owner_confirmed_at) before the
    -- filing goes to the ward (HKD-11). No SMS is ever sent for it.
    filer_account_id          BIGINT                NULL,
    owner_account_id          BIGINT                NULL,
    filer_relationship        NVARCHAR(100)         NULL,
    filer_authorization_evidence_id BIGINT          NULL,  -- RegistrationEvidence FILER_AUTHORIZATION
    owner_confirmed_at        DATETIME2             NULL,
    CONSTRAINT CK_BusinessRegistrations_FoodSafetyMode
        CHECK (food_safety_mode IS NULL OR food_safety_mode IN ('COMMITMENT','CERTIFICATE','NOT_APPLICABLE')),
    CONSTRAINT CK_BusinessRegistrations_FoodSafetyCertificate
        CHECK (food_safety_certificate_expires_on IS NULL OR food_safety_certificate_issued_on IS NULL
            OR food_safety_certificate_expires_on > food_safety_certificate_issued_on),
    CONSTRAINT CK_BusinessRegistrations_PostAudit
        CHECK (post_audit_status IS NULL OR post_audit_status IN ('PENDING','PASSED','NEEDS_ADJUSTMENT','VIOLATION')),
    CONSTRAINT CK_BusinessRegistrations_Suspension
        CHECK (suspended_to IS NULL OR (suspended_from IS NOT NULL AND suspended_to >= suspended_from)),
    CONSTRAINT CK_BusinessRegistrations_Filer
        CHECK ((owner_account_id IS NULL AND filer_account_id IS NULL AND owner_confirmed_at IS NULL)
            OR (owner_account_id IS NOT NULL AND filer_account_id IS NOT NULL AND owner_account_id <> filer_account_id)),
    CONSTRAINT CK_BusinessRegistrations_CertificateSource
        CHECK (certificate_source IS NULL OR certificate_source IN ('SIMULATED','EXTERNAL')),
    CONSTRAINT CK_BusinessRegistrations_Receipt
        CHECK ((receipt_number IS NULL AND received_at IS NULL AND due_date IS NULL)
            OR (receipt_number IS NOT NULL AND received_at IS NOT NULL AND due_date IS NOT NULL)),
    CONSTRAINT CK_BusinessRegistrations_EntryRoute
        CHECK (entry_route IN ('EXISTING_CERTIFICATE','NEW_REGISTRATION','EXEMPT_ITINERANT')),
    CONSTRAINT CK_BusinessRegistrations_ExemptIsItinerant
        CHECK (entry_route <> 'EXEMPT_ITINERANT' OR vendor_type = 'ITINERANT'),
    CONSTRAINT CK_BusinessRegistrations_RegistrationForm
        CHECK (registration_form IN ('INDIVIDUAL','HOUSEHOLD')),
    CONSTRAINT CK_BusinessRegistrations_VatMethod
        CHECK (vat_method IN ('DECLARATION','PRESUMPTIVE')),
    CONSTRAINT CK_BusinessRegistrations_ItinerantNoFixedLocation
        CHECK (vendor_type <> 'ITINERANT' OR no_fixed_location = 1),
    CONSTRAINT CK_BusinessRegistrations_Fee
        CHECK ((fee_status IS NULL AND fee_amount IS NULL AND fee_receipt_number IS NULL AND fee_recorded_at IS NULL)
            OR (fee_status = 'EXEMPT' AND fee_amount IS NULL AND fee_recorded_at IS NOT NULL)
            OR (fee_status = 'PAID' AND fee_amount > 0 AND fee_receipt_number IS NOT NULL AND fee_recorded_at IS NOT NULL)),
    CONSTRAINT CK_BusinessRegistrations_Certificate
        CHECK ((certificate_number IS NULL AND certificate_issued_at IS NULL)
            OR (certificate_number IS NOT NULL AND certificate_issued_at IS NOT NULL
                AND registration_status IN ('APPROVED','SUSPENDED','WITHDRAWN','TERMINATED'))),
    CONSTRAINT CK_BusinessRegistrations_VendorType
        CHECK (vendor_type IN ('FIXED_STOREFRONT','ITINERANT')),
    CONSTRAINT CK_BusinessRegistrations_Status
        CHECK (registration_status IN
            ('DRAFT','SUBMITTED','RECEIVED','UNDER_REVIEW','PENDING_APPROVAL','AWAITING_TAX_CODE',
             'MORE_INFORMATION_REQUIRED','APPROVED','SUSPENDED','REJECTED','WITHDRAWN','TERMINATED')),
    -- BR-07: Fixed Storefront requires a declared address; Itinerant does not.
    CONSTRAINT CK_BusinessRegistrations_FixedNeedsAddress
        CHECK (vendor_type = 'ITINERANT' OR declared_address IS NOT NULL),
    CONSTRAINT FK_BusinessRegistrations_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_BusinessRegistrations_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_BusinessRegistrations_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code),
    CONSTRAINT FK_BusinessRegistrations_IdentityVerifiedBy
        FOREIGN KEY (identity_verified_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_BusinessRegistrations_FeeRecordedBy
        FOREIGN KEY (fee_recorded_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_BusinessRegistrations_AssignedTo
        FOREIGN KEY (assigned_to) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_BusinessRegistrations_Filer
        FOREIGN KEY (filer_account_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_BusinessRegistrations_OwnerAccount
        FOREIGN KEY (owner_account_id) REFERENCES UserAccounts(user_id)
);
CREATE UNIQUE INDEX UX_BusinessRegistrations_Certificate
    ON BusinessRegistrations(certificate_number) WHERE certificate_number IS NOT NULL;
-- Bước 6: a simulated household business code ("SIM" + 10 digits) is issued once.
CREATE UNIQUE INDEX UX_BusinessRegistrations_SimulatedCode
    ON BusinessRegistrations(household_business_code) WHERE certificate_source = 'SIMULATED';
-- Bước 4: one receipt number per ward (the counter below issues them; this is the backstop).
CREATE UNIQUE INDEX UX_BusinessRegistrations_Receipt
    ON BusinessRegistrations(ward_unit_id, receipt_number) WHERE receipt_number IS NOT NULL;
CREATE INDEX IX_BusinessRegistrations_Due
    ON BusinessRegistrations(ward_unit_id, due_date) WHERE due_date IS NOT NULL;
CREATE INDEX IX_BusinessRegistrations_Vendor ON BusinessRegistrations(vendor_id);
CREATE INDEX IX_BusinessRegistrations_Status ON BusinessRegistrations(registration_status);
-- Ward queues (REG-06, WARD-xx) always filter by the ward, then the status.
CREATE INDEX IX_BusinessRegistrations_Ward_Status ON BusinessRegistrations(ward_unit_id, registration_status);
-- Bước 7: the household heads asked to confirm a filing made on their behalf.
CREATE INDEX IX_BusinessRegistrations_OwnerAccount ON BusinessRegistrations(owner_account_id) WHERE owner_account_id IS NOT NULL;
-- BR-06: one live registration per vendor, drafts included. Ended = REJECTED, WITHDRAWN, TERMINATED
-- (a filtered index takes <> but not NOT IN).
CREATE UNIQUE INDEX UX_BusinessRegistrations_OneLivePerVendor
    ON BusinessRegistrations(vendor_id)
    WHERE registration_status <> 'REJECTED' AND registration_status <> 'WITHDRAWN' AND registration_status <> 'TERMINATED';
-- BR-09: at most one active (SUBMITTED/UNDER_REVIEW) registration per vendor,
-- enforced in the application layer (status transitions span multiple rows/time).

-- REG-02
CREATE TABLE RegistrationEvidence (
    evidence_id             BIGINT IDENTITY(1,1)  PRIMARY KEY,
    registration_id         BIGINT                NOT NULL,
    evidence_type           NVARCHAR(30)          NOT NULL,
    file_url                NVARCHAR(500)         NOT NULL,
    ocr_extracted_data      NVARCHAR(MAX)         NULL,  -- AIC-01 output (JSON)
    uploaded_at              DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    retention_expires_at    DATETIME2             NULL,  -- PRI-06 retention policy
    CONSTRAINT CK_RegistrationEvidence_Type
        -- IDENTITY_DOCUMENT is the CCCD front (kept so older rows stay valid); the back
        -- and a portrait selfie are captured for two-sided OCR and the liveness check.
        -- HOUSEHOLD_*: required when household members register the business together
        -- (each member's ID, the members' meeting minutes, the household head's authorisation).
        CHECK (evidence_type IN ('IDENTITY_DOCUMENT','IDENTITY_DOCUMENT_BACK','PORTRAIT_SELFIE',
                                 'BUSINESS_LICENSE','ADDRESS_PROOF','OTHER',
                                 'HOUSEHOLD_MEMBER_ID','HOUSEHOLD_MEETING_MINUTES','HOUSEHOLD_AUTHORIZATION',
                                 -- Bước 2, entry_route EXISTING_CERTIFICATE: photo of the certificate held.
                                 'BUSINESS_CERTIFICATE',
                                 -- Bước 7: the owner's authorisation of the person filing for them, and
                                 -- the food safety certificate of a food business that is not street food.
                                 'FILER_AUTHORIZATION','FOOD_SAFETY_CERTIFICATE')),
    CONSTRAINT FK_RegistrationEvidence_Registration
        FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id)
);
CREATE INDEX IX_RegistrationEvidence_Registration ON RegistrationEvidence(registration_id);

-- Mau so 01, "Thanh vien ho gia dinh cung gop von": 0..N members per registration.
CREATE TABLE BusinessRegistrationHouseholdMembers (
    member_id              BIGINT IDENTITY(1,1) PRIMARY KEY,
    registration_id        BIGINT        NOT NULL
        CONSTRAINT FK_HouseholdMembers_Registration
        REFERENCES BusinessRegistrations(registration_id) ON DELETE CASCADE,
    full_name              NVARCHAR(150) NOT NULL,
    date_of_birth          DATE          NULL,
    id_number              NVARCHAR(12)  NULL,
    relationship_to_owner  NVARCHAR(50)  NULL,
    capital_contribution   DECIMAL(18,0) NULL,
    created_at             DATETIME2     NOT NULL
        CONSTRAINT DF_HouseholdMembers_CreatedAt DEFAULT (SYSUTCDATETIME()),
    -- Mẫu số 1, ghi chú 5: the members table lists the household head too (is_owner = 1).
    gender                 NVARCHAR(10)  NULL,
    nationality            NVARCHAR(50)  NULL,
    ethnicity              NVARCHAR(50)  NULL,
    permanent_address      NVARCHAR(300) NULL,
    current_address        NVARCHAR(300) NULL,
    is_owner               BIT           NOT NULL
        CONSTRAINT DF_HouseholdMembers_IsOwner DEFAULT 0
);
-- At most one household head per registration ("exactly one" for a HOUSEHOLD filing is HKD-09,
-- checked when the file is submitted).
CREATE UNIQUE INDEX UX_HouseholdMembers_OneOwner
    ON BusinessRegistrationHouseholdMembers(registration_id) WHERE is_owner = 1;

-- Hệ thống ngành kinh tế Việt Nam (Quyết định 27/2018/QĐ-TTg), level-4 codes the registration
-- form's business lines are picked from. Reference data: see section 10.
CREATE TABLE BusinessLineCatalog (
    code             CHAR(4)        NOT NULL PRIMARY KEY,
    name             NVARCHAR(300)  NOT NULL,
    is_conditional   BIT            NOT NULL CONSTRAINT DF_BusinessLineCatalog_Conditional DEFAULT 0,
    is_food_related  BIT            NOT NULL CONSTRAINT DF_BusinessLineCatalog_Food DEFAULT 0,
    -- Everyday words for the line ("trà đá, cà phê"), comma-separated: the picker searches them and
    -- shows them as examples, because a vendor knows the dish, not the official VSIC name.
    -- Search help only; the ward still checks the code. Added 2026-12-11 (migration BusinessLineKeywords).
    keywords         NVARCHAR(400)  NULL,
    CONSTRAINT CK_BusinessLineCatalog_Code CHECK (code LIKE '[0-9][0-9][0-9][0-9]')
);

-- Mẫu số 1 mục 4: the business lines of a registration, one of them the main line. "Exactly one
-- main line" spans rows, so the database keeps "at most one" (filtered unique index) and "a main
-- line carries a code" (CHECK); "at least one" is HKD-06, checked when the file is submitted.
-- BusinessRegistrations.business_line/business_line_code mirror the main line for older readers.
CREATE TABLE RegistrationBusinessLines (
    line_id          BIGINT IDENTITY(1,1) PRIMARY KEY,
    registration_id  BIGINT         NOT NULL
        CONSTRAINT FK_RegistrationBusinessLines_Registration
        REFERENCES BusinessRegistrations(registration_id) ON DELETE CASCADE,
    line_code        CHAR(4)        NULL
        CONSTRAINT FK_RegistrationBusinessLines_Catalog REFERENCES BusinessLineCatalog(code),
    line_name        NVARCHAR(300)  NOT NULL,
    is_main          BIT            NOT NULL CONSTRAINT DF_RegistrationBusinessLines_IsMain DEFAULT 0,
    created_at       DATETIME2      NOT NULL CONSTRAINT DF_RegistrationBusinessLines_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT CK_RegistrationBusinessLines_MainHasCode CHECK (is_main = 0 OR line_code IS NOT NULL)
);
CREATE UNIQUE INDEX UX_RegistrationBusinessLines_OneMain
    ON RegistrationBusinessLines(registration_id) WHERE is_main = 1;
CREATE INDEX IX_RegistrationBusinessLines_Registration ON RegistrationBusinessLines(registration_id);

-- Pilot parameters of the household-registration procedure, per ward. No row = the defaults
-- (nothing enforced beyond the core rules, PRESUMPTIVE off, only the built-in forbidden words).
CREATE TABLE WardRegistrationPolicies (
    ward_unit_id           INT             NOT NULL PRIMARY KEY,
    ward_unit_type         AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    -- 1 = the Mẫu số 1 rules (HKD-xx) block a filing; 0 = they are returned as warnings only,
    -- until the web and app wizards collect the new fields.
    enforce_form68         BIT             NOT NULL CONSTRAINT DF_WardRegistrationPolicies_Enforce DEFAULT 0,
    allow_presumptive_vat  BIT             NOT NULL CONSTRAINT DF_WardRegistrationPolicies_Presumptive DEFAULT 0,
    -- Extra words a household business name may not contain, one per line, on top of the
    -- built-in "CÔNG TY" and "DOANH NGHIỆP".
    forbidden_name_words   NVARCHAR(1000)  NULL,
    -- Bước 4: the registration fee the ward charges for a NEW_REGISTRATION (0 = none, the filing
    -- goes straight to the ward), and the working days it has to decide once a file is received.
    registration_fee_amount DECIMAL(18,0)  NOT NULL CONSTRAINT DF_WardRegistrationPolicies_Fee DEFAULT 0,
    processing_days        INT             NOT NULL CONSTRAINT DF_WardRegistrationPolicies_Days DEFAULT 3,
    -- Bước 7: a food storefront with at most this many workers is street food (signs the ATTP
    -- commitment); a bigger one needs the food safety certificate.
    street_food_max_labor  INT             NOT NULL CONSTRAINT DF_WardRegistrationPolicies_StreetFood DEFAULT 3,
    CONSTRAINT CK_WardRegistrationPolicies_StreetFood CHECK (street_food_max_labor BETWEEN 0 AND 100),
    CONSTRAINT CK_WardRegistrationPolicies_Fee CHECK (registration_fee_amount >= 0),
    CONSTRAINT CK_WardRegistrationPolicies_Days CHECK (processing_days BETWEEN 1 AND 30),
    updated_by             BIGINT          NULL
        CONSTRAINT FK_WardRegistrationPolicies_UpdatedBy REFERENCES UserAccounts(user_id),
    updated_at             DATETIME2       NOT NULL CONSTRAINT DF_WardRegistrationPolicies_UpdatedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT FK_WardRegistrationPolicies_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type)
);

-- Bước 4: the days the state sector does not work (or works in exchange) beyond the public holidays
-- built into BusinessCalendar: Tết dates announced each year, swapped Saturdays. Read at start-up
-- and each night, so a change made here moves the due dates computed from then on.
CREATE TABLE WorkingCalendarHolidays (
    calendar_date    DATE            NOT NULL CONSTRAINT PK_WorkingCalendarHolidays PRIMARY KEY,
    -- 0 = a day off; 1 = a Saturday or Sunday worked in exchange (làm bù).
    is_working_day   BIT             NOT NULL CONSTRAINT DF_WorkingCalendarHolidays_Working DEFAULT 0,
    label            NVARCHAR(150)   NOT NULL,
    created_by       BIGINT          NULL
        CONSTRAINT FK_WorkingCalendarHolidays_CreatedBy REFERENCES UserAccounts(user_id),
    created_at       DATETIME2       NOT NULL CONSTRAINT DF_WorkingCalendarHolidays_CreatedAt DEFAULT (SYSUTCDATETIME())
);

-- Bước 4: the last receipt sequence a ward gave on a day. Bumped by one UPDATE (or an
-- INSERT for the day's first) inside the reception transaction, so two desks never get the same number.
CREATE TABLE RegistrationReceiptCounters (
    ward_unit_id     INT             NOT NULL,
    receipt_day      DATE            NOT NULL,
    last_sequence    INT             NOT NULL,
    CONSTRAINT PK_RegistrationReceiptCounters PRIMARY KEY (ward_unit_id, receipt_day)
);

-- Bước 5: what each ward officer (role WARD_AUTHORITY) does in the registration procedure. One
-- officer may hold several functions; a platform admin sets them. An officer with no row at all
-- (accounts from before this table) is treated by the application as holding all three.
CREATE TABLE WardStaffFunctions (
    account_id       BIGINT          NOT NULL
        CONSTRAINT FK_WardStaffFunctions_Account REFERENCES UserAccounts(user_id),
    function_code    NVARCHAR(20)    NOT NULL,
    assigned_by      BIGINT          NULL
        CONSTRAINT FK_WardStaffFunctions_AssignedBy REFERENCES UserAccounts(user_id),
    assigned_at      DATETIME2       NOT NULL CONSTRAINT DF_WardStaffFunctions_AssignedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT PK_WardStaffFunctions PRIMARY KEY (account_id, function_code),
    CONSTRAINT CK_WardStaffFunctions_Function CHECK (function_code IN ('RECEPTION','SPECIALIST','APPROVER'))
);

-- Bước 5: every step an officer takes on a registration (reception, assignment, the specialist's
-- opinion, the approver's decision, identity confirmation, the tax-code result). Append-only: the
-- detail page's timeline is read from here. single_officer_decision = 1 marks a decision made by
-- the same officer who wrote the review opinion, allowed only in a ward with one officer.
CREATE TABLE RegistrationReviews (
    review_id        BIGINT IDENTITY(1,1)  PRIMARY KEY,
    registration_id  BIGINT          NOT NULL
        CONSTRAINT FK_RegistrationReviews_Registration REFERENCES BusinessRegistrations(registration_id),
    step             NVARCHAR(20)    NOT NULL,
    officer_id       BIGINT          NOT NULL
        CONSTRAINT FK_RegistrationReviews_Officer REFERENCES UserAccounts(user_id),
    outcome          NVARCHAR(30)    NOT NULL,
    opinion          NVARCHAR(1000)  NULL,
    items            NVARCHAR(MAX)   NULL,  -- JSON: the checklist or the supplement items of this step
    single_officer_decision BIT      NOT NULL CONSTRAINT DF_RegistrationReviews_SingleOfficer DEFAULT 0,
    -- Bước 9: the step of a post-registration request (RegistrationChangeRequests); NULL = the registration itself.
    change_request_id BIGINT         NULL,
    created_at       DATETIME2       NOT NULL CONSTRAINT DF_RegistrationReviews_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT CK_RegistrationReviews_Step
        CHECK (step IN ('RECEPTION','ASSIGN','REVIEW','DECISION','IDENTITY','TAX','AUTHORIZATION'))
);
CREATE INDEX IX_RegistrationReviews_Registration ON RegistrationReviews(registration_id, review_id);
GO
CREATE TRIGGER TR_RegistrationReviews_AppendOnly
ON RegistrationReviews
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51020, N'RegistrationReviews is append-only: a recorded step is never rewritten or removed.', 1;
END;
GO

-- Bước 5: one item a ward asked the vendor to add or correct (MORE_INFORMATION_REQUIRED). While a
-- request is open, the vendor may edit only the fields and documents it names; filing again
-- resolves it (resolved_at).
CREATE TABLE SupplementRequests (
    supplement_request_id BIGINT IDENTITY(1,1) PRIMARY KEY,
    registration_id  BIGINT          NOT NULL
        CONSTRAINT FK_SupplementRequests_Registration REFERENCES BusinessRegistrations(registration_id),
    item_code        NVARCHAR(30)    NOT NULL,
    item_label       NVARCHAR(200)   NOT NULL,
    reason           NVARCHAR(500)   NULL,
    created_by       BIGINT          NOT NULL
        CONSTRAINT FK_SupplementRequests_CreatedBy REFERENCES UserAccounts(user_id),
    created_at       DATETIME2       NOT NULL CONSTRAINT DF_SupplementRequests_CreatedAt DEFAULT (SYSUTCDATETIME()),
    resolved_at      DATETIME2       NULL
);
CREATE INDEX IX_SupplementRequests_Open ON SupplementRequests(registration_id) WHERE resolved_at IS NULL;

-- Bước 6: the tax office that manages the household businesses of a ward (printed on the
-- "Thông báo cơ quan thuế quản lý"). Reference data, set by the platform.
CREATE TABLE WardTaxOffices (
    ward_unit_id     INT             NOT NULL
        CONSTRAINT PK_WardTaxOffices PRIMARY KEY,
    ward_unit_type   AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    tax_office_name  NVARCHAR(200)   NOT NULL,
    tax_office_address NVARCHAR(300) NULL,
    CONSTRAINT FK_WardTaxOffices_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type) REFERENCES AdministrativeUnits(unit_id, unit_type)
);

-- Bước 6: the documents the procedure issued for a registration, as stored files (PDF and DOCX):
-- the receipt (RECEIPT), the request to amend or supplement (SUPPLEMENT_NOTICE), the certificate
-- (CERTIFICATE, with its public lookup QR) and the notice of the managing tax office (TAX_NOTICE).
CREATE TABLE RegistrationDocuments (
    document_id      BIGINT IDENTITY(1,1)  PRIMARY KEY,
    registration_id  BIGINT          NOT NULL
        CONSTRAINT FK_RegistrationDocuments_Registration REFERENCES BusinessRegistrations(registration_id),
    kind             NVARCHAR(30)    NOT NULL,
    file_format      NVARCHAR(4)     NOT NULL,
    document_number  NVARCHAR(50)    NOT NULL,
    storage_path     NVARCHAR(400)   NOT NULL,
    file_name        NVARCHAR(200)   NOT NULL,
    size_bytes       INT             NOT NULL,
    created_at       DATETIME2       NOT NULL CONSTRAINT DF_RegistrationDocuments_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT CK_RegistrationDocuments_Kind
        CHECK (kind IN ('RECEIPT','SUPPLEMENT_NOTICE','CERTIFICATE','TAX_NOTICE')),
    CONSTRAINT CK_RegistrationDocuments_Format CHECK (file_format IN ('PDF','DOCX'))
);
CREATE INDEX IX_RegistrationDocuments_Registration ON RegistrationDocuments(registration_id, kind);

-- Bước 9: the procedures after the certificate (Phụ lục II Thông tư 68/2025): Mẫu số 2 change of
-- registered content, Mẫu số 3 suspension (and resuming early), Mẫu số 4 termination, Mẫu số 5
-- re-issue of the certificate, Mẫu số 6 stopping a procedure still in progress. They go through
-- the same ward steps as a registration (RegistrationReviews.change_request_id). payload holds only
-- what the request is about (for a CHANGE: each field changed, old and new value). ward_unit_id is
-- the ward handling it -- the new ward when the head office moves to another ward.
CREATE TABLE RegistrationChangeRequests (
    id               BIGINT IDENTITY(1,1) PRIMARY KEY,
    registration_id  BIGINT          NOT NULL,
    kind             NVARCHAR(30)    NOT NULL,
    payload          NVARCHAR(MAX)   NOT NULL,
    status           NVARCHAR(20)    NOT NULL DEFAULT 'SUBMITTED',
    ward_unit_id     INT             NOT NULL,
    receipt_number   NVARCHAR(30)    NULL,
    due_date         DATE            NULL,
    requested_by     BIGINT          NOT NULL,
    created_at       DATETIME2       NOT NULL DEFAULT SYSUTCDATETIME(),
    received_at      DATETIME2       NULL,
    decided_at       DATETIME2       NULL,
    decided_by       BIGINT          NULL,
    decision_reason  NVARCHAR(500)   NULL,
    CONSTRAINT CK_RegistrationChangeRequests_Kind
        CHECK (kind IN ('CHANGE','SUSPEND','RESUME','TERMINATE','WITHDRAW_PROCEDURE','REISSUE')),
    CONSTRAINT CK_RegistrationChangeRequests_Status
        CHECK (status IN ('SUBMITTED','RECEIVED','PENDING_APPROVAL','APPROVED','RECORDED','REJECTED','WITHDRAWN')),
    CONSTRAINT CK_RegistrationChangeRequests_Payload CHECK (ISJSON(payload) = 1),
    CONSTRAINT FK_RegistrationChangeRequests_Registration FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id),
    CONSTRAINT FK_RegistrationChangeRequests_Ward FOREIGN KEY (ward_unit_id) REFERENCES AdministrativeUnits(unit_id),
    CONSTRAINT FK_RegistrationChangeRequests_RequestedBy FOREIGN KEY (requested_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_RegistrationChangeRequests_DecidedBy FOREIGN KEY (decided_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_RegistrationChangeRequests_Registration ON RegistrationChangeRequests(registration_id, created_at DESC);
CREATE INDEX IX_RegistrationChangeRequests_Ward_Status ON RegistrationChangeRequests(ward_unit_id, status);
CREATE UNIQUE INDEX UX_RegistrationChangeRequests_ReceiptNumber
    ON RegistrationChangeRequests(ward_unit_id, receipt_number) WHERE receipt_number IS NOT NULL;

ALTER TABLE RegistrationReviews ADD CONSTRAINT FK_RegistrationReviews_ChangeRequest
    FOREIGN KEY (change_request_id) REFERENCES RegistrationChangeRequests(id);
CREATE INDEX IX_RegistrationReviews_ChangeRequest ON RegistrationReviews(change_request_id) WHERE change_request_id IS NOT NULL;

-- Bước 9: the registration as it stood before each approved change (snapshot JSON), so the ward
-- can read its history. version 1 = the content first certified. Append-only.
CREATE TABLE RegistrationHistory (
    id                 BIGINT IDENTITY(1,1) PRIMARY KEY,
    registration_id    BIGINT          NOT NULL,
    change_request_id  BIGINT          NULL,
    version            INT             NOT NULL,
    snapshot           NVARCHAR(MAX)   NOT NULL,
    created_by         BIGINT          NULL,
    created_at         DATETIME2       NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_RegistrationHistory_Snapshot CHECK (ISJSON(snapshot) = 1),
    CONSTRAINT UQ_RegistrationHistory_Version UNIQUE (registration_id, version),
    CONSTRAINT FK_RegistrationHistory_Registration FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id),
    CONSTRAINT FK_RegistrationHistory_ChangeRequest FOREIGN KEY (change_request_id) REFERENCES RegistrationChangeRequests(id),
    CONSTRAINT FK_RegistrationHistory_CreatedBy FOREIGN KEY (created_by) REFERENCES UserAccounts(user_id)
);
GO
CREATE TRIGGER TR_RegistrationHistory_AppendOnly
ON RegistrationHistory
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51021, N'RegistrationHistory is append-only.', 1;
END;
GO

-- BR-06 lock: the identification numbers (owner and members) a live registration holds. The
-- number is the key, so two requests putting one person into two live households cannot both
-- commit. Kept in step by the application whenever a registration is created, edited, filed,
-- decided or ends; an ended registration holds none.
CREATE TABLE RegistrationIdentityClaims (
    id_number        NVARCHAR(12)   NOT NULL
        CONSTRAINT PK_RegistrationIdentityClaims PRIMARY KEY,
    registration_id  BIGINT         NOT NULL
        CONSTRAINT FK_RegistrationIdentityClaims_Registration
        REFERENCES BusinessRegistrations(registration_id) ON DELETE CASCADE,
    claimed_at       DATETIME2      NOT NULL CONSTRAINT DF_RegistrationIdentityClaims_ClaimedAt DEFAULT (SYSUTCDATETIME())
);
CREATE INDEX IX_RegistrationIdentityClaims_Registration ON RegistrationIdentityClaims(registration_id);

-- Bước 2: the places one household business trades at. An approved FIXED_STOREFRONT household gets
-- its head office (is_head_office = 1, ACTIVE) when the ward approves it; every further place is
-- added by the vendor as PENDING and decided by the ward the place lies in, which may differ from
-- the registration's ward. Adjacent-slot applications and address changes name a location.
CREATE TABLE BusinessLocations (
    location_id             BIGINT IDENTITY(1,1)  PRIMARY KEY,
    registration_id         BIGINT                NOT NULL,
    address                 NVARCHAR(500)         NOT NULL,
    ward_unit_id            INT                   NOT NULL,
    ward_unit_type          AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    latitude                DECIMAL(9,6)          NULL,
    longitude               DECIMAL(9,6)          NULL,
    location_status         NVARCHAR(20)          NOT NULL
        CONSTRAINT DF_BusinessLocations_Status DEFAULT 'PENDING',
    is_head_office          BIT                   NOT NULL
        CONSTRAINT DF_BusinessLocations_HeadOffice DEFAULT 0,
    reviewed_by             BIGINT                NULL,
    reviewer_role           AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    review_decision_reason  NVARCHAR(500)         NULL,
    reviewed_at             DATETIME2             NULL,
    created_at              DATETIME2             NOT NULL
        CONSTRAINT DF_BusinessLocations_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT CK_BusinessLocations_Status
        CHECK (location_status IN ('PENDING','ACTIVE','CLOSED','REJECTED')),
    CONSTRAINT FK_BusinessLocations_Registration
        FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id),
    CONSTRAINT FK_BusinessLocations_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_BusinessLocations_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_BusinessLocations_Registration ON BusinessLocations(registration_id);
-- A ward's queue of places to decide.
CREATE INDEX IX_BusinessLocations_WardStatus ON BusinessLocations(ward_unit_id, location_status);
CREATE UNIQUE INDEX UX_BusinessLocations_OneHeadOffice
    ON BusinessLocations(registration_id) WHERE is_head_office = 1;

-- REG-02 eKYC: server-recorded outcome of each AI check (CCCD OCR, liveness). The score
-- is written where it is computed and read back by the ward officer's screen -- never
-- round-tripped through the client. Decision support only (BR-41): these rows never
-- approve, reject or change any state. registration_id is NULL until the wizard creates
-- the registration (the checks run earlier), then backfilled.
CREATE TABLE KycVerificationResults (
    kyc_result_id        BIGINT IDENTITY(1,1) PRIMARY KEY,
    user_id              BIGINT         NOT NULL
        CONSTRAINT FK_KycVerificationResults_User REFERENCES UserAccounts(user_id),
    registration_id      BIGINT         NULL
        CONSTRAINT FK_KycVerificationResults_Registration REFERENCES BusinessRegistrations(registration_id),
    check_type           NVARCHAR(30)   NOT NULL,   -- 'ID_CARD_OCR' | 'LIVENESS' | 'FACE_MATCH' (legacy rows only)
    provider             NVARCHAR(30)   NOT NULL,   -- who answered: 'VNPT eKYC' | 'Gemini Vision'
    is_match             BIT            NULL,       -- LIVENESS: a live person; FACE_MATCH (legacy): faces match
    similarity_percent   DECIMAL(5,2)   NULL,       -- LIVENESS: VNPT's raw liveness_prob x100, for the record only (high on failures too; never shown as a score); FACE_MATCH (legacy): similarity
    confidence_percent   INT            NULL,       -- ID_CARD_OCR only
    extracted_id_number  NVARCHAR(12)   NULL,
    warnings             NVARCHAR(1000) NULL,
    created_at           DATETIME2      NOT NULL
        CONSTRAINT DF_KycVerificationResults_CreatedAt DEFAULT (SYSUTCDATETIME()),
    CONSTRAINT CK_KycVerificationResults_CheckType
        CHECK (check_type IN ('ID_CARD_OCR', 'LIVENESS', 'FACE_MATCH'))
);
CREATE INDEX IX_KycVerificationResults_User_Created
    ON KycVerificationResults (user_id, created_at DESC);
CREATE INDEX IX_KycVerificationResults_Registration
    ON KycVerificationResults (registration_id) WHERE registration_id IS NOT NULL;

-- Bước 8: the vendor ladder, levels 0-5. Each level's checks are codes the LevelEvaluator knows
-- (an unknown code is never met). A vendor holds the highest level whose checks -- and every
-- lower level's -- are all met; selling (>= 2), applying for a slot (>= 3) and prime slots (>= 4)
-- are gated on it (thresholds in configuration, VendorLevels:FeatureLevels).
CREATE TABLE VendorLevelDefinitions (
    level            TINYINT        NOT NULL PRIMARY KEY,
    name             NVARCHAR(100)  NOT NULL,
    description      NVARCHAR(500)  NOT NULL,
    required_checks  NVARCHAR(1000) NOT NULL,  -- JSON array of check codes
    CONSTRAINT CK_VendorLevelDefinitions_Level CHECK (level BETWEEN 0 AND 5),
    CONSTRAINT CK_VendorLevelDefinitions_Checks CHECK (ISJSON(required_checks) = 1)
);

-- The level last recorded (the evaluator is authoritative; this is what the history moves from).
CREATE TABLE VendorLevels (
    vendor_id      BIGINT     NOT NULL PRIMARY KEY,
    current_level  TINYINT    NOT NULL DEFAULT 0,
    updated_at     DATETIME2  NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_VendorLevels_Vendor FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_VendorLevels_Level FOREIGN KEY (current_level) REFERENCES VendorLevelDefinitions(level)
);

-- Append-only: every promotion and demotion, with why (e.g. ID_EXPIRED, FOOD_SAFETY_LAPSED,
-- REGISTRATION_NOT_ACTIVE, VIOLATIONS_OVER_THRESHOLD) and who caused it (NULL = the daily job).
CREATE TABLE LevelEvents (
    id           BIGINT IDENTITY(1,1) PRIMARY KEY,
    vendor_id    BIGINT        NOT NULL,
    from_level   TINYINT       NOT NULL,
    to_level     TINYINT       NOT NULL,
    reason_code  NVARCHAR(60)  NOT NULL,
    actor_id     BIGINT        NULL,
    created_at   DATETIME2     NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_LevelEvents_Moved CHECK (from_level <> to_level),
    CONSTRAINT FK_LevelEvents_Vendor FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_LevelEvents_Actor FOREIGN KEY (actor_id) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_LevelEvents_Vendor ON LevelEvents(vendor_id, created_at DESC);

-- Level 4: the ward inspects on site -- right place, right business line, hygiene, walkway clear.
CREATE TABLE SiteInspections (
    id             BIGINT IDENTITY(1,1) PRIMARY KEY,
    vendor_id      BIGINT          NOT NULL,
    ward_unit_id   INT             NOT NULL,
    location_id    BIGINT          NULL,
    inspector_id   BIGINT          NULL,
    scheduled_at   DATETIME2       NOT NULL,
    done_at        DATETIME2       NULL,
    result         NVARCHAR(10)    NULL,
    checklist      NVARCHAR(1000)  NULL,  -- JSON {correctLocation, correctBusinessLine, hygiene, walkwayClear}
    photos         NVARCHAR(2000)  NULL,  -- JSON array of URLs
    note           NVARCHAR(500)   NULL,
    created_by     BIGINT          NOT NULL,
    created_at     DATETIME2       NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_SiteInspections_Result CHECK (result IS NULL OR result IN ('PASS','FAIL')),
    CONSTRAINT CK_SiteInspections_Done
        CHECK ((done_at IS NULL AND result IS NULL)
            OR (done_at IS NOT NULL AND result IS NOT NULL AND checklist IS NOT NULL AND inspector_id IS NOT NULL)),
    CONSTRAINT CK_SiteInspections_Json
        CHECK ((checklist IS NULL OR ISJSON(checklist) = 1) AND (photos IS NULL OR ISJSON(photos) = 1)),
    CONSTRAINT FK_SiteInspections_Vendor FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_SiteInspections_Ward FOREIGN KEY (ward_unit_id) REFERENCES AdministrativeUnits(unit_id),
    CONSTRAINT FK_SiteInspections_Location FOREIGN KEY (location_id) REFERENCES BusinessLocations(location_id),
    CONSTRAINT FK_SiteInspections_Inspector FOREIGN KEY (inspector_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_SiteInspections_CreatedBy FOREIGN KEY (created_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_SiteInspections_Ward_Open ON SiteInspections(ward_unit_id, scheduled_at) WHERE done_at IS NULL;
CREATE INDEX IX_SiteInspections_Vendor ON SiteInspections(vendor_id, done_at);

-- Level 4: after a passed inspection the vendor is posted publicly for 7 days (configurable,
-- VendorLevels:PublicNoticeDays), as land procedures post a notice before deciding. Objections
-- the ward receives are counted; a notice with any keeps the vendor below level 4.
CREATE TABLE PublicNotices (
    id                BIGINT IDENTITY(1,1) PRIMARY KEY,
    vendor_id         BIGINT          NOT NULL,
    ward_unit_id      INT             NOT NULL,
    inspection_id     BIGINT          NULL,
    content           NVARCHAR(1000)  NOT NULL,
    starts_at         DATETIME2       NOT NULL,
    ends_at           DATETIME2       NOT NULL,
    objections_count  INT             NOT NULL DEFAULT 0,
    created_at        DATETIME2       NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_PublicNotices_Window CHECK (ends_at > starts_at),
    CONSTRAINT CK_PublicNotices_Objections CHECK (objections_count >= 0),
    CONSTRAINT FK_PublicNotices_Vendor FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_PublicNotices_Ward FOREIGN KEY (ward_unit_id) REFERENCES AdministrativeUnits(unit_id),
    CONSTRAINT FK_PublicNotices_Inspection FOREIGN KEY (inspection_id) REFERENCES SiteInspections(id)
);
CREATE INDEX IX_PublicNotices_Ward_Ends ON PublicNotices(ward_unit_id, ends_at);
CREATE INDEX IX_PublicNotices_Vendor ON PublicNotices(vendor_id, ends_at DESC);



/* ============================================================
   3. SIDEWALK SLOT & RENTAL (SIDE, WARD-01/02)
   ============================================================ */

-- WARD-02: pricing/time-window configuration per zone within a ward
CREATE TABLE PricingZones (
    zone_id          INT IDENTITY(1,1)  PRIMARY KEY,
    ward_unit_id     INT                NOT NULL,
    ward_unit_type   AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    zone_name        NVARCHAR(150)      NOT NULL,
    price_per_day    DECIMAL(18,0)      NOT NULL,
    available_from   TIME               NULL,
    available_to     TIME               NULL,
    created_by       BIGINT             NOT NULL,
    creator_role          AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    created_at       DATETIME2          NOT NULL DEFAULT SYSUTCDATETIME(),
    zone_code            NVARCHAR(30)   NULL,
    regulation_ref       NVARCHAR(120)  NULL,  -- decision the zone is opened under
    -- The HĐND resolution that sets the sidewalk fee rate this zone charges (Luật Phí và lệ phí:
    -- the province decides fee rates; the ward only applies them). NULL = not given yet.
    fee_legal_basis      NVARCHAR(500)  NULL,
    segment_from         NVARCHAR(150)  NULL,  -- street segment ends
    segment_to           NVARCHAR(150)  NULL,
    application_deadline DATE           NULL,
    -- A STANDARD zone (a fixed trading location) rents by whole months of 30 days: the rent
    -- of a term is price_per_month x months when an officer entered a monthly price, else
    -- price_per_day x 30 x months. price_per_day is always filled (ROUND(price_per_month / 30, 0)
    -- when a monthly price is entered) and is what an EVENT zone, rented by the day, charges.
    price_display_unit   NVARCHAR(10)   NOT NULL DEFAULT 'DAY',
    price_per_month      DECIMAL(18,0)  NULL,
    -- % taken off the rent (never the fees) of a term that is a whole number of quarters
    -- (3/6/12 months). NULL = no discount. STANDARD zones only.
    quarter_discount_percent DECIMAL(5,2) NULL,
    -- STANDARD: a fixed location rented by the month (3/6/12 months earn the quarterly
    -- discount). EVENT: a short-term / pop-up zone rented by the day. event_* dates bound
    -- the period an EVENT zone is open for.
    rental_mode          NVARCHAR(10)   NOT NULL DEFAULT 'STANDARD',
    event_start_date     DATE           NULL,
    event_end_date       DATE           NULL,
    -- How far either side of a street centre line (ZoneStreetSegments) the zone's area reaches:
    -- a slot may only be placed inside it. Wide boulevards need more than a narrow street.
    area_half_width_meters DECIMAL(4,1) NOT NULL DEFAULT 15,
    -- The zone's own centre line (start -> end): its area is this line +/- area_half_width_meters and
    -- every stretch added later lies inside it. NULL (all four) on a zone made before it existed:
    -- that zone's area is drawn from its stretches.
    area_start_latitude  DECIMAL(9,6)   NULL,
    area_start_longitude DECIMAL(9,6)   NULL,
    area_end_latitude    DECIMAL(9,6)   NULL,
    area_end_longitude   DECIMAL(9,6)   NULL,
    CONSTRAINT CK_PricingZones_AreaAxisAllOrNone CHECK (
        (area_start_latitude IS NULL AND area_start_longitude IS NULL
            AND area_end_latitude IS NULL AND area_end_longitude IS NULL)
        OR (area_start_latitude IS NOT NULL AND area_start_longitude IS NOT NULL
            AND area_end_latitude IS NOT NULL AND area_end_longitude IS NOT NULL)),
    CONSTRAINT CK_PricingZones_AreaHalfWidth
        CHECK (area_half_width_meters BETWEEN 5 AND 40),
    CONSTRAINT UQ_PricingZones_NamePerWard
        UNIQUE (ward_unit_id, zone_name),
    CONSTRAINT CK_PricingZones_PriceDisplayUnit
        CHECK (price_display_unit IN ('DAY','MONTH')),
    CONSTRAINT CK_PricingZones_RentalMode
        CHECK (rental_mode IN ('STANDARD','EVENT')),
    CONSTRAINT CK_PricingZones_EventDatesCoherent
        CHECK (rental_mode = 'STANDARD'
            OR (event_start_date IS NOT NULL AND event_end_date IS NOT NULL AND event_end_date > event_start_date)),
    -- An event's day-by-day pricing has no monthly equivalent worth entering.
    CONSTRAINT CK_PricingZones_EventIsDailyPriced
        CHECK (rental_mode = 'STANDARD' OR price_display_unit = 'DAY'),
    CONSTRAINT CK_PricingZones_QuarterDiscount
        CHECK (quarter_discount_percent IS NULL
            OR (rental_mode = 'STANDARD' AND quarter_discount_percent > 0 AND quarter_discount_percent < 100)),
    CONSTRAINT FK_PricingZones_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_PricingZones_CreatedBy
        FOREIGN KEY (created_by, creator_role)
        REFERENCES UserAccounts(user_id, role_code)
);

-- WARD-01, SIDE-01/02/11, WARD-16
-- A slot has no ward_unit_id of its own: its ward is PricingZones.ward_unit_id,
-- reached through zone_id. Storing it twice only creates a way for the two to
-- disagree, and "slots in ward X" is one join away.
CREATE TABLE SidewalkSlots (
    slot_id                       BIGINT IDENTITY(1,1)  PRIMARY KEY,
    slot_code                     NVARCHAR(30)          NOT NULL UNIQUE,
    zone_id                       INT                   NOT NULL,
    latitude                      DECIMAL(9,6)          NOT NULL,
    longitude                     DECIMAL(9,6)          NOT NULL,
    width_meters                  DECIMAL(5,2)          NULL,
    length_meters                 DECIMAL(5,2)          NULL,
    -- Compass bearing of the length side (along the street), [0, 180). NULL = follow the zone's street.
    bearing_degrees               DECIMAL(5,2)          NULL,
    slot_status                   NVARCHAR(20)          NOT NULL DEFAULT 'AVAILABLE',
    source                        NVARCHAR(20)          NOT NULL DEFAULT 'WARD_DEFINED',
    proposed_by_registration_id   BIGINT                NULL,  -- SIDE-11
    proposal_review_status        NVARCHAR(20)          NULL,  -- WARD-16
    proposal_photo_url            NVARCHAR(500)         NULL,  -- WARD-16 evidence
    proposal_reviewed_by          BIGINT                NULL,
    proposal_reviewer_role AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    proposal_review_reason        NVARCHAR(500)         NULL,
    created_at                    DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    -- Slot detail (vendor slot workspace). Photos live in SlotImages, not here, and are
    -- not proposal_photo_url: that one is proposal evidence bound by CK_SidewalkSlots_ProposalCoherent.
    has_power                     BIT                   NOT NULL DEFAULT 0,
    has_water                     BIT                   NOT NULL DEFAULT 0,
    has_trash_bin                 BIT                   NOT NULL DEFAULT 0,
    -- Bước 8: a prime / sought-after slot; applying for it needs vendor level >= 4 (configurable).
    is_prime                      BIT                   NOT NULL DEFAULT 0,
    business_category             NVARCHAR(30)          NULL,  -- advisory, never enforced on applications
    -- Manual price for this one slot, set by the ward (audited). STANDARD: the monthly rent;
    -- EVENT: the daily rent. NULL = the zone's price applies.
    price_override                DECIMAL(18,0)         NULL,
    CONSTRAINT CK_SidewalkSlots_PriceOverride
        CHECK (price_override IS NULL OR price_override > 0),
    CONSTRAINT CK_SidewalkSlots_Bearing
        CHECK (bearing_degrees IS NULL OR (bearing_degrees >= 0 AND bearing_degrees < 180)),
    CONSTRAINT CK_SidewalkSlots_Status
        CHECK (slot_status IN ('AVAILABLE','PENDING_APPLICATION','ACTIVE','SUSPENDED')),
    CONSTRAINT CK_SidewalkSlots_Source
        CHECK (source IN ('WARD_DEFINED','VENDOR_PROPOSED')),
    CONSTRAINT CK_SidewalkSlots_BusinessCategory
        CHECK (business_category IS NULL
            OR business_category IN ('FOOD_BEVERAGE','RETAIL','SERVICES','CRAFTS','GENERAL')),
    CONSTRAINT CK_SidewalkSlots_ProposalStatus
        CHECK (proposal_review_status IS NULL OR proposal_review_status IN ('PENDING','APPROVED','REJECTED')),
    -- SIDE-11 / WARD-16: the proposal_* columns describe a vendor proposal and
    -- are meaningless on a ward-defined slot. Keep the two shapes from mixing.
    CONSTRAINT CK_SidewalkSlots_ProposalCoherent
        CHECK (
            (source = 'WARD_DEFINED'
                 AND proposed_by_registration_id IS NULL
                 AND proposal_review_status      IS NULL
                 AND proposal_photo_url          IS NULL)
         OR (source = 'VENDOR_PROPOSED'
                 AND proposed_by_registration_id IS NOT NULL
                 AND proposal_review_status      IS NOT NULL
                 -- WARD-16 asks an officer to judge a location that is not on
                 -- the ward's own grid. Without a picture there is nothing to
                 -- judge, so a proposal carries its evidence or is not a proposal.
                 AND proposal_photo_url          IS NOT NULL)
        ),
    CONSTRAINT FK_SidewalkSlots_Zone
        FOREIGN KEY (zone_id) REFERENCES PricingZones(zone_id),
    CONSTRAINT FK_SidewalkSlots_ProposedBy
        FOREIGN KEY (proposed_by_registration_id) REFERENCES BusinessRegistrations(registration_id),
    CONSTRAINT FK_SidewalkSlots_ProposalReviewer
        FOREIGN KEY (proposal_reviewed_by, proposal_reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_SidewalkSlots_Status ON SidewalkSlots(slot_status);
CREATE INDEX IX_SidewalkSlots_Zone   ON SidewalkSlots(zone_id);

-- Photos of a slot, set by the ward. The cover is the lowest sort_order (ties: lowest image_id).
-- image_url is a public URL issued by POST /api/uploads/slot-images. No UNIQUE (slot_id, sort_order):
-- the ward replaces a slot's whole set in one save, and a unique key would make the order of
-- that delete-and-insert matter.
CREATE TABLE SlotImages (
    image_id    BIGINT IDENTITY(1,1)  PRIMARY KEY,
    slot_id     BIGINT                NOT NULL,
    image_url   NVARCHAR(500)         NOT NULL,
    sort_order  INT                   NOT NULL DEFAULT 0,
    created_at  DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_SlotImages_Slot
        FOREIGN KEY (slot_id) REFERENCES SidewalkSlots(slot_id) ON DELETE CASCADE
);
CREATE INDEX IX_SlotImages_Slot ON SlotImages(slot_id, sort_order);

-- Fee table of a zone. The vendor's quote, the contract total and the fee schedule
-- (WARD-08) are all built from these rows plus the zone's rent, so they agree.
CREATE TABLE ZoneFeeComponents (
    component_id    INT IDENTITY(1,1)  PRIMARY KEY,
    zone_id         INT                NOT NULL,
    component_name  NVARCHAR(150)      NOT NULL,
    calc_basis      NVARCHAR(10)       NOT NULL,
    unit_amount     DECIMAL(18,0)      NOT NULL,
    sort_order      INT                NOT NULL DEFAULT 0,
    -- The document that allows charging this line (a fee needs its HĐND resolution; a deposit
    -- the ward's own decision). NULL = not given yet: the screens say so to ward and vendor.
    legal_basis     NVARCHAR(300)      NULL,
    CONSTRAINT CK_ZoneFeeComponents_Basis
        -- PER_DAY x term days; PER_TERM once per term (again on renewal); ONE_TIME and
        -- DEPOSIT once on the first contract only, DEPOSIT being refundable and not a fee.
        CHECK (calc_basis IN ('PER_DAY','PER_TERM','ONE_TIME','DEPOSIT')),
    CONSTRAINT CK_ZoneFeeComponents_Amount
        CHECK (unit_amount >= 0),
    CONSTRAINT FK_ZoneFeeComponents_Zone
        FOREIGN KEY (zone_id) REFERENCES PricingZones(zone_id)
);
CREATE INDEX IX_ZoneFeeComponents_Zone ON ZoneFeeComponents(zone_id);

-- The stretches of street a zone's slot plan is drawn along, one plan each: a zone on a street
-- that bends, or in two places, has one per stretch. Start -> end is the street's centre line
-- (side A = left of start->end). Slots and features stay plain coordinates; each is drawn on the
-- stretch nearest to it. planned_slots_a/b: how many positions each side of the stretch shows,
-- spread evenly along it; NULL = not planned yet.
CREATE TABLE ZoneStreetSegments (
    segment_id       INT IDENTITY(1,1) PRIMARY KEY,
    zone_id          INT               NOT NULL,
    start_latitude   DECIMAL(9,6)      NOT NULL,
    start_longitude  DECIMAL(9,6)      NOT NULL,
    end_latitude     DECIMAL(9,6)      NOT NULL,
    end_longitude    DECIMAL(9,6)      NOT NULL,
    planned_slots_a  INT               NULL,
    planned_slots_b  INT               NULL,
    sort_order       INT               NOT NULL DEFAULT 0,
    CONSTRAINT CK_ZoneStreetSegments_PlannedSlots
        CHECK ((planned_slots_a IS NULL OR planned_slots_a BETWEEN 0 AND 200)
           AND (planned_slots_b IS NULL OR planned_slots_b BETWEEN 0 AND 200)),
    CONSTRAINT FK_ZoneStreetSegments_Zone
        FOREIGN KEY (zone_id) REFERENCES PricingZones(zone_id)
);
CREATE INDEX IX_ZoneStreetSegments_Zone ON ZoneStreetSegments(zone_id);

-- Technical corridors and street furniture along a zone. blocks_business = 1
-- marks a corridor where no slot can operate (e.g. a transformer station).
CREATE TABLE StreetFeatures (
    feature_id       INT IDENTITY(1,1)  PRIMARY KEY,
    zone_id          INT                NOT NULL,
    feature_type     NVARCHAR(30)       NOT NULL,
    label            NVARCHAR(150)      NOT NULL,
    latitude         DECIMAL(9,6)       NOT NULL,
    longitude        DECIMAL(9,6)       NOT NULL,
    blocks_business  BIT                NOT NULL DEFAULT 0,
    note             NVARCHAR(200)      NULL,
    CONSTRAINT CK_StreetFeatures_Type
        CHECK (feature_type IN ('TRANSFORMER','HYDRANT','TREE','LIGHT_POLE','BUS_STOP','PARKING')),
    CONSTRAINT FK_StreetFeatures_Zone
        FOREIGN KEY (zone_id) REFERENCES PricingZones(zone_id)
);
CREATE INDEX IX_StreetFeatures_Zone ON StreetFeatures(zone_id);

-- Short reservation of a slot while a vendor fills in an application.
-- PRIMARY KEY (slot_id) = at most one hold per slot, which is what makes two
-- simultaneous hold requests safe (the loser hits the key violation). An
-- expired row is treated as absent (expires_at <= now); nothing sweeps them.
CREATE TABLE SlotHolds (
    slot_id          BIGINT     NOT NULL PRIMARY KEY,
    registration_id  BIGINT     NOT NULL,
    held_at          DATETIME2  NOT NULL DEFAULT SYSUTCDATETIME(),
    expires_at       DATETIME2  NOT NULL,
    CONSTRAINT CK_SlotHolds_Window
        CHECK (expires_at > held_at),
    CONSTRAINT FK_SlotHolds_Slot
        FOREIGN KEY (slot_id) REFERENCES SidewalkSlots(slot_id),
    CONSTRAINT FK_SlotHolds_Registration
        FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id)
);
CREATE INDEX IX_SlotHolds_Registration ON SlotHolds(registration_id);

-- SIDE-03A/03B, WARD-07/08
CREATE TABLE RentalApplications (
    application_id           BIGINT IDENTITY(1,1)  PRIMARY KEY,
    registration_id          BIGINT                NOT NULL,
    slot_id                  BIGINT                NOT NULL,
    application_method       NVARCHAR(20)          NOT NULL,
    requested_term_days      INT                   NOT NULL,
    application_status       NVARCHAR(30)          NOT NULL DEFAULT 'PENDING',
    reviewed_by               BIGINT                NULL,
    reviewer_role         AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    review_decision_reason   NVARCHAR(500)         NULL,
    reviewed_at               DATETIME2             NULL,
    created_at                DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    commitments_accepted_at   DATETIME2             NULL,  -- when the vendor ticked the commitments
    -- Bước 2: the business location an AUTO_ADJACENT application is adjacent to (NULL for
    -- MANUAL_SELECTED and for applications made before locations existed).
    location_id               BIGINT                NULL,
    CONSTRAINT CK_RentalApplications_Method
        CHECK (application_method IN ('AUTO_ADJACENT','MANUAL_SELECTED')),
    CONSTRAINT CK_RentalApplications_Status
        CHECK (application_status IN
            ('PENDING','UNDER_REVIEW','MORE_INFORMATION_REQUIRED','APPROVED','REJECTED','WITHDRAWN')),
    CONSTRAINT CK_RentalApplications_TermPositive
        CHECK (requested_term_days > 0),
    CONSTRAINT FK_RentalApplications_Registration
        FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id),
    CONSTRAINT FK_RentalApplications_Slot
        FOREIGN KEY (slot_id) REFERENCES SidewalkSlots(slot_id),
    CONSTRAINT FK_RentalApplications_Location
        FOREIGN KEY (location_id) REFERENCES BusinessLocations(location_id),
    CONSTRAINT FK_RentalApplications_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_RentalApplications_Slot ON RentalApplications(slot_id);
CREATE INDEX IX_RentalApplications_Registration ON RentalApplications(registration_id);
CREATE INDEX IX_RentalApplications_Location ON RentalApplications(location_id);
-- BR-16: approval requires registration_status = APPROVED — enforced in application layer.
-- BR-11 (geofence radius) and BR-12 (one active adjacent contract per business location)
-- are enforced in the application layer at approval time.

-- WARD-08 approval outcome
CREATE TABLE RentalContracts (
    contract_id           BIGINT IDENTITY(1,1)  PRIMARY KEY,
    application_id        BIGINT                NOT NULL UNIQUE,
    slot_id               BIGINT                NOT NULL,
    vendor_id             BIGINT                NOT NULL,  -- current owner; changes on approved transfer
    start_date            DATE                  NOT NULL,
    end_date              DATE                  NOT NULL,
    contract_status       NVARCHAR(20)          NOT NULL DEFAULT 'ACTIVE',
    -- SIDE-07. Returning a slot has no ward actor in the use-case list, so it
    -- is the vendor's own action and needs no approval row - but a public
    -- authority still has to be able to say who gave the slot back and why.
    cancelled_by          BIGINT                NULL,
    cancellation_reason   NVARCHAR(500)         NULL,
    cancelled_at          DATETIME2             NULL,
    created_at            DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at            DATETIME2             NULL,
    -- The ground as it was let: the slot's position, size and orientation copied at signing,
    -- so a later dispute is settled against what the contract was made on, not against what
    -- the grid says today. NULL = not recorded (signed before these columns, or unmeasured).
    slot_latitude         DECIMAL(9,6)          NULL,
    slot_longitude        DECIMAL(9,6)          NULL,
    slot_width_meters     DECIMAL(5,2)          NULL,
    slot_length_meters    DECIMAL(5,2)          NULL,
    slot_bearing_degrees  DECIMAL(5,2)          NULL,
    -- The revocation threshold of Điều 6 khoản 2 điểm c as it stood at signing: so many sanction
    -- decisions in force within so many days. A later change of the ward's policy does not reach
    -- back into a signed contract. NULL = the ward had none (or signed before these columns).
    revocation_threshold_count INT              NULL,
    revocation_threshold_days  INT              NULL,
    CONSTRAINT CK_RentalContracts_SlotSnapshot
        CHECK ((slot_latitude IS NULL AND slot_longitude IS NULL)
            OR (slot_latitude IS NOT NULL AND slot_longitude IS NOT NULL)),
    CONSTRAINT CK_RentalContracts_RevocationThreshold
        CHECK ((revocation_threshold_count IS NULL AND revocation_threshold_days IS NULL)
            OR (revocation_threshold_count > 0 AND revocation_threshold_days > 0)),
    CONSTRAINT CK_RentalContracts_Status
        CHECK (contract_status IN ('ACTIVE','EXPIRED','CANCELLED','SUSPENDED','REVOKED')),
    CONSTRAINT CK_RentalContracts_DateOrder
        CHECK (end_date > start_date),
    CONSTRAINT CK_RentalContracts_CancellationEvidence
        CHECK (contract_status <> 'CANCELLED'
               OR (cancelled_by IS NOT NULL AND cancelled_at IS NOT NULL)),
    CONSTRAINT FK_RentalContracts_Application
        FOREIGN KEY (application_id) REFERENCES RentalApplications(application_id),
    CONSTRAINT FK_RentalContracts_Slot
        FOREIGN KEY (slot_id) REFERENCES SidewalkSlots(slot_id),
    CONSTRAINT FK_RentalContracts_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_RentalContracts_CancelledBy
        FOREIGN KEY (cancelled_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_RentalContracts_Vendor ON RentalContracts(vendor_id);
CREATE INDEX IX_RentalContracts_Status ON RentalContracts(contract_status);
-- TR_RentalContracts_NoOverlap reads contracts of one slot under UPDLOCK/HOLDLOCK;
-- without this index it range-locks the whole table and serialises every signing.
CREATE INDEX IX_RentalContracts_Slot ON RentalContracts(slot_id, contract_status) INCLUDE (start_date, end_date);
GO
-- A sidewalk slot is a physical place: it cannot be let to two vendors at once.
-- slot_status alone cannot express this (it is a single flag with no date range,
-- so it does not stop two future contracts being approved for the same slot).
-- SUSPENDED counts as occupied — the vendor still holds the slot, they are just
-- barred from trading. EXPIRED / CANCELLED / REVOKED free it.
CREATE TRIGGER TR_RentalContracts_NoOverlap
ON RentalContracts
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        -- UPDLOCK/HOLDLOCK, not decoration: under READ_COMMITTED_SNAPSHOT (if it
        -- is ever turned on) an unhinted read sees a pre-transaction
        -- snapshot, so two concurrent approvals each find the slot free and both
        -- commit. Verified: without these hints the slot double-books.
        JOIN RentalContracts c WITH (UPDLOCK, HOLDLOCK)
          ON c.slot_id      = i.slot_id
         AND c.contract_id <> i.contract_id
         AND c.contract_status IN ('ACTIVE','SUSPENDED')
         AND i.start_date <= c.end_date      -- half-open overlap test
         AND c.start_date <= i.end_date
        WHERE i.contract_status IN ('ACTIVE','SUSPENDED')
    )
    BEGIN
        RAISERROR (N'Slot already has an active contract overlapping this period.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- SIDE-07. Returning a slot is the vendor's own act with no ward approval in
-- the use-case list, which is fine for the slot itself but must not become an
-- exit from money already owed. BR-27 already refuses a slot TRANSFER while a
-- balance is outstanding; without the same rule here the vendor simply hands
-- the slot back instead and the debt is stranded on a closed contract.
--
-- Only a voluntary CANCELLED is blocked. EXPIRED is the calendar running out
-- and cannot be refused, and REVOKED is the ward acting against the vendor -
-- neither should be held hostage by an unpaid bill. Instalments not yet due do
-- not block either: giving the slot back should not bill you for months you
-- will not use it.
CREATE TRIGGER TR_RentalContracts_NoCancelWithDebt
ON RentalContracts
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF NOT UPDATE(contract_status) RETURN;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        JOIN deleted  d ON d.contract_id = i.contract_id
        WHERE i.contract_status = 'CANCELLED'
          AND d.contract_status <> 'CANCELLED'
          AND (
                EXISTS (
                    SELECT 1
                    FROM FeeSchedules fs
                    -- locked for the same reason as TR_RentalContracts_NoOverlap:
                    -- under RCSI an unhinted read would miss a fee that another
                    -- transaction is marking OVERDUE right now
                    JOIN FeeScheduleItems fi WITH (UPDLOCK, HOLDLOCK)
                      ON fi.fee_schedule_id = fs.fee_schedule_id
                    WHERE fs.contract_id = i.contract_id
                      AND fi.item_status = 'OVERDUE'
                )
             OR EXISTS (
                    SELECT 1
                    FROM Violations v
                    JOIN Penalties p WITH (UPDLOCK, HOLDLOCK)
                      ON p.violation_id = v.violation_id
                    WHERE v.contract_id = i.contract_id
                      AND p.penalty_status = 'UNPAID'
                )
          )
    )
    BEGIN
        RAISERROR (N'Cannot return a slot while fees are overdue or penalties unpaid.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- SIDE-08, BR-19/20
-- contract_id is not UNIQUE: revoking a permit and issuing a replacement for
-- the same contract has to be possible, and the revoked row is the audit trail.
-- The filtered index below is what keeps only one live permit per contract.
CREATE TABLE DigitalPermits (
    permit_id             BIGINT IDENTITY(1,1)  PRIMARY KEY,
    contract_id           BIGINT                NOT NULL,
    qr_payload            NVARCHAR(500)         NOT NULL UNIQUE,  -- signed token, no PII
    permit_status         NVARCHAR(20)          NOT NULL DEFAULT 'ACTIVE',
    issued_at             DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    suspended_at          DATETIME2             NULL,
    suspension_reason     NVARCHAR(500)         NULL,
    -- Điều 25 Luật XLVPHC: a suspension imposed as a sanction runs for a set time (1-24
    -- months). Its last day, a Vietnam date: the permit is back in force the day after
    -- (PermitSuspensionExpiry lifts it). NULL: suspended until the ward lifts it.
    suspended_until       DATE                  NULL,
    revoked_at            DATETIME2             NULL,
    revocation_reason     NVARCHAR(500)         NULL,
    CONSTRAINT CK_DigitalPermits_Status
        CHECK (permit_status IN ('ACTIVE','SUSPENDED','REVOKED')),
    CONSTRAINT CK_DigitalPermits_SuspendedUntil
        CHECK (suspended_until IS NULL OR permit_status = 'SUSPENDED'),
    CONSTRAINT CK_DigitalPermits_StatusCoherent
        CHECK (
            (permit_status = 'ACTIVE'    AND revoked_at IS NULL)
         OR (permit_status = 'SUSPENDED' AND suspended_at IS NOT NULL AND revoked_at IS NULL)
         OR (permit_status = 'REVOKED'   AND revoked_at IS NOT NULL)
        ),
    CONSTRAINT FK_DigitalPermits_Contract
        FOREIGN KEY (contract_id) REFERENCES RentalContracts(contract_id)
);
-- a suspended permit is still that contract's permit; only revocation frees
-- the contract for a replacement
CREATE UNIQUE INDEX UQ_DigitalPermits_LivePerContract
    ON DigitalPermits(contract_id)
    WHERE permit_status <> 'REVOKED';

-- SIDE-12/13, WARD-18
CREATE TABLE SlotTransferRequests (
    transfer_id              BIGINT IDENTITY(1,1)  PRIMARY KEY,
    contract_id              BIGINT                NOT NULL,
    from_vendor_id           BIGINT                NOT NULL,
    to_vendor_id             BIGINT                NOT NULL,
    transfer_status          NVARCHAR(20)          NOT NULL DEFAULT 'PENDING',
    initiated_at              DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    accepted_at                DATETIME2             NULL,
    reviewed_by                BIGINT                NULL,
    reviewer_role         AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    review_decision_reason    NVARCHAR(500)         NULL,
    reviewed_at                DATETIME2             NULL,
    CONSTRAINT CK_SlotTransferRequests_Status
        CHECK (transfer_status IN ('PENDING','ACCEPTED_BY_RECEIVER','APPROVED','REJECTED')),
    CONSTRAINT CK_SlotTransferRequests_DifferentVendors
        CHECK (from_vendor_id <> to_vendor_id),
    CONSTRAINT FK_SlotTransferRequests_Contract
        FOREIGN KEY (contract_id) REFERENCES RentalContracts(contract_id),
    CONSTRAINT FK_SlotTransferRequests_FromVendor
        FOREIGN KEY (from_vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_SlotTransferRequests_ToVendor
        FOREIGN KEY (to_vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_SlotTransferRequests_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_SlotTransferRequests_Contract ON SlotTransferRequests(contract_id);
CREATE INDEX IX_SlotTransferRequests_ToVendor ON SlotTransferRequests(to_vendor_id);
-- BR-26 (receiver must hold an approved registration) and BR-27 (no outstanding
-- balance) are validated in the application layer before WARD-18 approval.

-- WARD-11 and BUY-02. Both use cases scan the same QR, so both land here: a
-- ward officer inspecting on site, and a member of the public checking whether
-- a stall is legitimate. Without this table an enforcement system cannot show
-- that an inspection ever happened, which is the point of WARD-11.
-- scanned_by is NULL for a guest scan (BUY-02 lists Guest as an actor), and
-- qr_payload is stored raw so a scan of an unknown or forged code is still a
-- record rather than a lost event.
CREATE TABLE PermitScanLogs (
    scan_id        BIGINT IDENTITY(1,1)  PRIMARY KEY,
    permit_id      BIGINT                NULL,  -- NULL when the payload matched nothing
    qr_payload     NVARCHAR(500)         NOT NULL,
    scanned_by     BIGINT                NULL,  -- NULL = unauthenticated guest
    scan_context   NVARCHAR(20)          NOT NULL,
    -- A ward inspection must be carried out by an actual ward officer. A public
    -- check (BUY-02) is anyone or nobody, so the constant collapses to NULL and
    -- SQL Server skips the composite foreign key entirely for those rows.
    scanner_role   AS CASE WHEN scan_context = 'WARD_INSPECTION'
                          THEN CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) END PERSISTED,
    scan_result    NVARCHAR(20)          NOT NULL,
    -- optional on purpose: most scans are a routine identity check with nothing
    -- to photograph. The officer shoots when there is something to record, and
    -- that picture is what turns a scan into evidence for WARD-12.
    photo_url      NVARCHAR(500)         NULL,
    latitude       DECIMAL(9,6)          NULL,
    longitude      DECIMAL(9,6)          NULL,
    scanned_at     DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_PermitScanLogs_Context
        CHECK (scan_context IN ('WARD_INSPECTION','PUBLIC_CHECK')),
    CONSTRAINT CK_PermitScanLogs_Result
        CHECK (scan_result IN ('VALID','NOT_YET_VALID','SUSPENDED','REVOKED','EXPIRED','NOT_FOUND')),
    CONSTRAINT CK_PermitScanLogs_NotFoundHasNoPermit
        CHECK (scan_result <> 'NOT_FOUND' OR permit_id IS NULL),
    CONSTRAINT CK_PermitScanLogs_InspectionHasOfficer
        CHECK (scan_context <> 'WARD_INSPECTION' OR scanned_by IS NOT NULL),
    CONSTRAINT FK_PermitScanLogs_Permit
        FOREIGN KEY (permit_id) REFERENCES DigitalPermits(permit_id),
    CONSTRAINT FK_PermitScanLogs_ScannedBy
        FOREIGN KEY (scanned_by, scanner_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_PermitScanLogs_Permit ON PermitScanLogs(permit_id, scanned_at);

-- SIDE-06 (vendor asks) and WARD-09 (ward approves). Renewal is not a new
-- RentalApplications row: the vendor already holds the slot, nothing is being
-- allocated, and WARD-09 is a separate decision from WARD-08. On approval the
-- contract's end_date moves out to new_end_date and its fee schedule is
-- superseded by the next FeeSchedules revision.
CREATE TABLE RenewalRequests (
    renewal_id               BIGINT IDENTITY(1,1)  PRIMARY KEY,
    contract_id              BIGINT                NOT NULL,
    requested_term_days      INT                   NOT NULL,
    renewal_status           NVARCHAR(30)          NOT NULL DEFAULT 'PENDING',
    new_end_date             DATE                  NULL,  -- set on approval
    reviewed_by              BIGINT                NULL,
    reviewer_role         AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    review_decision_reason   NVARCHAR(500)         NULL,
    reviewed_at              DATETIME2             NULL,
    created_at               DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_RenewalRequests_Status
        CHECK (renewal_status IN ('PENDING','UNDER_REVIEW','APPROVED','REJECTED','WITHDRAWN')),
    CONSTRAINT CK_RenewalRequests_TermPositive
        CHECK (requested_term_days > 0),
    CONSTRAINT CK_RenewalRequests_ApprovalHasEndDate
        CHECK (renewal_status <> 'APPROVED' OR new_end_date IS NOT NULL),
    CONSTRAINT FK_RenewalRequests_Contract
        FOREIGN KEY (contract_id) REFERENCES RentalContracts(contract_id),
    CONSTRAINT FK_RenewalRequests_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
-- a vendor cannot queue two renewals for the same contract
CREATE UNIQUE INDEX UQ_RenewalRequests_OpenPerContract
    ON RenewalRequests(contract_id)
    WHERE renewal_status IN ('PENDING','UNDER_REVIEW');

-- SIDE-09 (vendor moves), SIDE-10 (the adjacent slot has to go back) and
-- WARD-17 (the ward settles who gets it) are one workflow, not three edits to
-- BusinessRegistrations.declared_address. Only FIXED_STOREFRONT registrations
-- can raise one: an itinerant vendor has no declared address to change, and
-- no slot is tied to their address.
CREATE TABLE AddressChangeRequests (
    address_change_id          BIGINT IDENTITY(1,1)  PRIMARY KEY,
    registration_id            BIGINT                NOT NULL,
    new_address                NVARCHAR(500)         NOT NULL,
    new_latitude               DECIMAL(9,6)          NULL,
    new_longitude              DECIMAL(9,6)          NULL,
    released_contract_id       BIGINT                NULL,  -- SIDE-10: slot given up
    requested_new_slot_id      BIGINT                NULL,  -- slot adjacent to the new address
    change_status              NVARCHAR(30)          NOT NULL DEFAULT 'PENDING',
    conflict_resolution_note   NVARCHAR(500)         NULL,  -- WARD-17
    reviewed_by                BIGINT                NULL,
    reviewer_role         AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    reviewed_at                DATETIME2             NULL,
    created_at                 DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    -- Bước 2: which business location moves (NULL = the registration itself, older requests).
    location_id                BIGINT                NULL,
    CONSTRAINT CK_AddressChangeRequests_Status
        CHECK (change_status IN ('PENDING','UNDER_REVIEW','APPROVED','REJECTED','WITHDRAWN')),
    CONSTRAINT FK_AddressChangeRequests_Registration
        FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id),
    CONSTRAINT FK_AddressChangeRequests_ReleasedContract
        FOREIGN KEY (released_contract_id) REFERENCES RentalContracts(contract_id),
    CONSTRAINT FK_AddressChangeRequests_NewSlot
        FOREIGN KEY (requested_new_slot_id) REFERENCES SidewalkSlots(slot_id),
    CONSTRAINT FK_AddressChangeRequests_Location
        FOREIGN KEY (location_id) REFERENCES BusinessLocations(location_id),
    CONSTRAINT FK_AddressChangeRequests_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
-- One open request per business location (Bước 2); a NULL location counts as one value.
CREATE UNIQUE INDEX UQ_AddressChangeRequests_OpenPerLocation
    ON AddressChangeRequests(registration_id, location_id)
    WHERE change_status IN ('PENDING','UNDER_REVIEW');
CREATE INDEX IX_AddressChangeRequests_Location ON AddressChangeRequests(location_id);


/* ============================================================
   4. BUYER TRUST & VERIFICATION (BUY)
   ============================================================ */

-- BUY-04. This is the Phase 1 trust signal: anyone who has met the vendor on
-- the street can rate them, with no purchase involved. Reviews (REV-01) is the
-- Phase 2 signal and requires a completed order. They measure different
-- populations and neither replaces the other, so both keep their rating and
-- vw_VendorRatings exposes them as two separate numbers. The UI must show the
-- verified one as the headline; it must never average the two together.
CREATE TABLE VendorComments (
    comment_id          BIGINT IDENTITY(1,1)  PRIMARY KEY,
    vendor_id           BIGINT                NOT NULL,
    customer_user_id    BIGINT                NOT NULL,
    rating              SMALLINT              NULL,
    comment_text        NVARCHAR(1000)        NULL,
    created_at          DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_VendorComments_Rating
        CHECK (rating IS NULL OR rating BETWEEN 1 AND 5),
    -- one voice per person per vendor, otherwise the average is trivially gamed
    CONSTRAINT UQ_VendorComments_OnePerCustomer
        UNIQUE (vendor_id, customer_user_id),
    CONSTRAINT FK_VendorComments_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_VendorComments_Customer
        FOREIGN KEY (customer_user_id) REFERENCES UserAccounts(user_id)
);

-- BUY-05, BUY-07, WARD-19, AIB-01
-- report_type OVERCHARGE ("bán cao hơn giá niêm yết") carries its own price evidence: the server
-- finds the MenuItemPriceHistory row in force at purchased_at and freezes posted_amount = that
-- price x quantity on the report. Nothing the customer types is ever taken as the posted price.
-- due_at is the ward's internal handling target (VendorReports:DueWorkingDays working days), not a
-- statutory deadline. Closing a report is the officer's act (BR-41/43): DISMISSED with a reason
-- written for the reporter, or REVIEWED as MEDIATED (with the refund the vendor paid back, if
-- any) or VIOLATION_RECORDED (a biên bản raised from it: Violations.source_report_id).
CREATE TABLE VendorReports (
    report_id                BIGINT IDENTITY(1,1)  PRIMARY KEY,
    reporter_user_id         BIGINT                NULL,  -- NULL: a guest's report (BUY-05), no account to follow it
    vendor_id                BIGINT                NULL,
    slot_id                  BIGINT                NULL,
    scanned_permit_id        BIGINT                NULL,
    report_reason             NVARCHAR(500)         NOT NULL,
    evidence_url               NVARCHAR(500)         NULL,
    ai_extracted_location     NVARCHAR(200)         NULL,  -- AIB-01 output
    report_status              NVARCHAR(20)          NOT NULL DEFAULT 'PENDING',
    reviewed_by                 BIGINT                NULL,
    reviewer_role         AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    reviewed_at                  DATETIME2             NULL,
    created_at                   DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    report_type                  NVARCHAR(20)          NOT NULL DEFAULT 'GENERAL',
    -- OVERCHARGE price evidence. The two foreign keys are added in section 8: MenuItems and
    -- MenuItemPriceHistory are created further down.
    menu_item_id                 BIGINT                NULL,
    price_history_id             BIGINT                NULL,
    quantity                     INT                   NULL,
    posted_amount                DECIMAL(18,0)         NULL,
    charged_amount               DECIMAL(18,0)         NULL,
    purchased_at                 DATETIME2             NULL,
    due_at                       DATETIME2             NULL,
    resolution                   NVARCHAR(20)          NULL,
    resolution_note              NVARCHAR(500)         NULL,
    refund_amount                DECIMAL(18,0)         NULL,
    -- NOT_CONFIRMED: the officer went and could not establish a violation then (the act was over).
    -- The slot is put on the ward's unannounced-inspection list until this day.
    follow_up_due_on             DATE                  NULL,
    CONSTRAINT CK_VendorReports_Status
        CHECK (report_status IN ('PENDING','REVIEWED','DISMISSED')),
    -- BR-40: a report must reference at least one of vendor / slot / scanned permit.
    CONSTRAINT CK_VendorReports_HasReference
        CHECK (vendor_id IS NOT NULL OR slot_id IS NOT NULL OR scanned_permit_id IS NOT NULL),
    CONSTRAINT CK_VendorReports_Type
        CHECK (report_type IN ('GENERAL','OVERCHARGE','PRICE_NOT_POSTED')),
    -- An overcharge complaint is actionable only with its whole price evidence and a real difference.
    CONSTRAINT CK_VendorReports_OverchargeEvidence
        CHECK (report_type <> 'OVERCHARGE'
               OR (menu_item_id IS NOT NULL AND price_history_id IS NOT NULL AND quantity IS NOT NULL
                   AND posted_amount IS NOT NULL AND charged_amount IS NOT NULL AND purchased_at IS NOT NULL
                   AND quantity > 0 AND charged_amount > posted_amount)),
    CONSTRAINT CK_VendorReports_Amounts
        CHECK ((posted_amount IS NULL OR posted_amount >= 0) AND (charged_amount IS NULL OR charged_amount >= 0)),
    CONSTRAINT CK_VendorReports_Resolution
        CHECK (resolution IS NULL OR resolution IN ('DISMISSED','MEDIATED','VIOLATION_RECORDED','NOT_CONFIRMED')),
    -- The status and the outcome say the same thing, so neither can drift from the other. Each
    -- branch tests resolution IS NOT NULL first: a CHECK that evaluates to UNKNOWN passes.
    CONSTRAINT CK_VendorReports_StatusOutcome
        CHECK ((report_status = 'PENDING' AND resolution IS NULL)
            OR (report_status = 'DISMISSED' AND resolution IS NOT NULL AND resolution = 'DISMISSED'
                AND resolution_note IS NOT NULL)
            OR (report_status = 'REVIEWED' AND resolution IS NOT NULL
                AND resolution IN ('MEDIATED','VIOLATION_RECORDED','NOT_CONFIRMED'))),
    CONSTRAINT CK_VendorReports_MediatedNote
        CHECK (resolution IS NULL OR resolution NOT IN ('MEDIATED','NOT_CONFIRMED') OR resolution_note IS NOT NULL),
    CONSTRAINT CK_VendorReports_FollowUp
        CHECK (follow_up_due_on IS NULL OR (resolution IS NOT NULL AND resolution = 'NOT_CONFIRMED')),
    -- BR-46: a closed report names who closed it and when.
    CONSTRAINT CK_VendorReports_ReviewEvidence
        CHECK (report_status = 'PENDING' OR (reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL)),
    -- A refund is the vendor paying back part of what was charged, only ever on a mediated case.
    CONSTRAINT CK_VendorReports_Refund
        CHECK (refund_amount IS NULL
               OR (resolution IS NOT NULL AND resolution = 'MEDIATED' AND charged_amount IS NOT NULL
                   AND refund_amount >= 0 AND refund_amount <= charged_amount)),
    CONSTRAINT FK_VendorReports_Reporter
        FOREIGN KEY (reporter_user_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_VendorReports_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_VendorReports_Slot
        FOREIGN KEY (slot_id) REFERENCES SidewalkSlots(slot_id),
    CONSTRAINT FK_VendorReports_Permit
        FOREIGN KEY (scanned_permit_id) REFERENCES DigitalPermits(permit_id),
    CONSTRAINT FK_VendorReports_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_VendorReports_Vendor ON VendorReports(vendor_id);
-- "Phản ánh của tôi" and the ward inbox's overdue-first order.
CREATE INDEX IX_VendorReports_Reporter ON VendorReports(reporter_user_id, created_at);
CREATE INDEX IX_VendorReports_StatusDue ON VendorReports(report_status, due_at);
-- One open report per person per vendor: a second one while the first waits adds noise, not
-- evidence. vendor_id IS NOT NULL keeps slot-only reports out and reporter_user_id IS NOT NULL
-- keeps guests' reports out (a unique index treats NULLs as equal).
CREATE UNIQUE INDEX UQ_VendorReports_OnePendingPerReporter
    ON VendorReports(reporter_user_id, vendor_id)
    WHERE report_status = 'PENDING' AND vendor_id IS NOT NULL AND reporter_user_id IS NOT NULL;


/* ============================================================
   5. FEE, PENALTY & INVOICING (FEE, WARD-03, SYS-03/04/05)
   ============================================================ */

-- The shared vocabulary for WARD-03 and WARD-12. Before this existed both
-- tables held a free NVARCHAR(50), so a violation could be recorded with a
-- type that no penalty schedule priced, and the officer would find no amount
-- to charge. A natural key keeps the code readable in both tables.
CREATE TABLE ViolationTypes (
    violation_type_code   NVARCHAR(50)   PRIMARY KEY,
    description           NVARCHAR(200)  NOT NULL,
    is_active             BIT            NOT NULL DEFAULT 1
);

-- WARD-03 config. Rates change; penalties already issued must keep the rate
-- they were issued at, so a rate is never edited in place — it is closed with
-- effective_to and a new row opened. The filtered index guarantees exactly one
-- open rate per ward and violation type, which is what BR-33 looks up.
CREATE TABLE PenaltyFeeSchedules (
    penalty_schedule_id   INT IDENTITY(1,1)  PRIMARY KEY,
    ward_unit_id          INT                NOT NULL,
    ward_unit_type        AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    violation_type        NVARCHAR(50)       NOT NULL,
    penalty_amount        DECIMAL(18,0)      NOT NULL,
    effective_from        DATE               NOT NULL DEFAULT CAST(SYSUTCDATETIME() AS DATE),
    effective_to          DATE               NULL,  -- NULL = currently in force
    created_by            BIGINT             NOT NULL,
    creator_role          AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    created_at            DATETIME2          NOT NULL DEFAULT SYSUTCDATETIME(),
    -- The Nghi dinh / Dieu / Khoan behind penalty_amount. AI only drafts wording from this
    -- column; it never invents a legal citation. One source of truth per (ward, type).
    legal_basis           NVARCHAR(500)      NULL,
    -- What the decree itself allows for this behaviour, beyond the fine. A decision may only
    -- use what its row allows (Điều 3 Luật XLVPHC: sanctions are those the law provides).
    -- Điều 22: cảnh cáo only where the decree provides it (a violator aged 14 to under 16 may
    -- always be warned instead). Điều 25: a tước-giấy-phép frame in months, both ends or none.
    -- Điều 26: tịch thu tang vật only where the decree provides it. All off by default.
    allows_warning               BIT         NOT NULL DEFAULT 0,
    permit_suspension_min_months INT         NULL,
    permit_suspension_max_months INT         NULL,
    allows_confiscation          BIT         NOT NULL DEFAULT 0,
    CONSTRAINT CK_PenaltyFeeSchedules_Amount
        CHECK (penalty_amount >= 0),
    CONSTRAINT CK_PenaltyFeeSchedules_SuspensionFrame
        CHECK ((permit_suspension_min_months IS NULL AND permit_suspension_max_months IS NULL)
            OR (permit_suspension_min_months BETWEEN 1 AND 24
                AND permit_suspension_max_months BETWEEN permit_suspension_min_months AND 24)),
    CONSTRAINT CK_PenaltyFeeSchedules_DateOrder
        CHECK (effective_to IS NULL OR effective_to > effective_from),
    CONSTRAINT FK_PenaltyFeeSchedules_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_PenaltyFeeSchedules_ViolationType
        FOREIGN KEY (violation_type) REFERENCES ViolationTypes(violation_type_code),
    CONSTRAINT FK_PenaltyFeeSchedules_CreatedBy
        FOREIGN KEY (created_by, creator_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE UNIQUE INDEX UQ_PenaltyFeeSchedules_CurrentRate
    ON PenaltyFeeSchedules(ward_unit_id, violation_type)
    WHERE effective_to IS NULL;

-- One row per ward, created on first configuration (no default row seeded). NULL
-- violation_threshold_count = feature off for that ward: no "consider revoking" banner is
-- ever shown and no reminder sweep runs for it. A ward must opt in deliberately, same as
-- PenaltyFeeSchedules.legal_basis being required before a rate is usable. This never gates
-- WardComplianceService.ExecutePermitActionAsync (REVOKE/SUSPEND) itself -- it only decides
-- whether an advisory banner + pre-filled reason appear; the officer always has to act.
CREATE TABLE WardCompliancePolicies (
    ward_unit_id               INT            NOT NULL PRIMARY KEY,
    ward_unit_type             AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    -- Counted over SANCTIONED violations only (never a bare biên bản still awaiting giải
    -- trình/a decision), within violation_window_days of each other.
    violation_threshold_count  INT            NULL,
    violation_window_days      INT            NULL,
    -- Days an UNPAID Penalty may sit past its creation before the overdue reminder sweep
    -- (and the "có khoản phạt chưa nộp" banner) picks it up. Independent of the violation
    -- threshold -- a ward may configure one without the other.
    unpaid_penalty_grace_days  INT            NULL,
    updated_by                 BIGINT         NOT NULL,
    updated_at                 DATETIME2      NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_WardCompliancePolicies_ViolationCoherent
        CHECK (violation_threshold_count IS NULL OR violation_window_days IS NOT NULL),
    CONSTRAINT CK_WardCompliancePolicies_Positive
        CHECK ((violation_threshold_count IS NULL OR violation_threshold_count > 0)
           AND (violation_window_days IS NULL OR violation_window_days > 0)
           AND (unpaid_penalty_grace_days IS NULL OR unpaid_penalty_grace_days > 0)),
    CONSTRAINT FK_WardCompliancePolicies_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_WardCompliancePolicies_UpdatedBy
        FOREIGN KEY (updated_by) REFERENCES UserAccounts(user_id)
);

-- WARD-12. A violation is recorded against whatever the officer can actually
-- identify on the spot. Requiring contract_id would make the central case of
-- this system unrecordable: someone occupying the sidewalk with no contract
-- at all. VendorReports (BR-40) already accepts vendor / slot / permit, so the
-- violation it feeds into has to accept the same shapes.
-- Fields after CK_Violations_HasTarget mirror Mẫu số 01 (Biên bản vi phạm hành chính, Nghị định
-- 118/2021/NĐ-CP): the record must stand on its own as a legal document, so a violator's personal
-- details are frozen here at the time of recording rather than only ever read live through
-- vendor_id -- a later change to their registration must not rewrite past evidence.
CREATE TABLE Violations (
    violation_id       BIGINT IDENTITY(1,1)  PRIMARY KEY,
    contract_id        BIGINT                NULL,  -- NULL = unlicensed occupation
    slot_id            BIGINT                NULL,  -- where it happened, when no contract exists
    vendor_id          BIGINT                NULL,  -- who, if identifiable
    violation_type     NVARCHAR(50)          NOT NULL,
    description        NVARCHAR(1000)        NULL,
    evidence_url       NVARCHAR(500)         NULL,
    recorded_by        BIGINT                NOT NULL,
    recorder_role         AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    source             NVARCHAR(20)          NOT NULL DEFAULT 'ON_SITE',
    source_report_id   BIGINT                NULL,
    recorded_at        DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    -- Mẫu 01 "Số: .../BB-VPHC" -- set right after insert once violation_id is known
    -- (format composed in code: NNNN/BB-VPHC-<ward code>-<year>).
    bien_ban_so         NVARCHAR(50)          NULL,
    -- Mẫu 01 mục "tại(3)": where the record itself was written up, which is not always the
    -- slot's address (may be the ward office if not recorded on the spot).
    prepared_location   NVARCHAR(255)         NULL,
    -- Mẫu 01 mục 2 "Với sự chứng kiến của": required when the violator will not/cannot sign.
    witness_name        NVARCHAR(150)         NULL,
    witness_role        NVARCHAR(20)          NULL,
    witness_occupation  NVARCHAR(150)         NULL,
    witness_address     NVARCHAR(255)         NULL,
    -- Mẫu 01's violator identity block, frozen as of recorded_at (see table comment above).
    violator_full_name       NVARCHAR(150)    NULL,
    violator_date_of_birth   DATE             NULL,
    violator_gender          NVARCHAR(10)     NULL,
    violator_nationality     NVARCHAR(50)     NULL,
    violator_id_number       NVARCHAR(20)     NULL,
    violator_id_issued_date  DATE             NULL,
    violator_id_issued_place NVARCHAR(150)    NULL,
    violator_address         NVARCHAR(255)    NULL,
    -- Mẫu 01 mục 9: containment/preservation measures applied on the spot, if any.
    containment_measures     NVARCHAR(500)    NULL,
    -- Mẫu 01 mục 10 (Điều 61 Luật XLVPHC): the violator's right to explain before a sanction
    -- decision is issued. Not every case requires it -- the officer marks whether this one does.
    explanation_required     BIT              NOT NULL DEFAULT 0,
    explanation_method       NVARCHAR(20)     NULL,  -- DIRECT (2 ngày làm việc) | WRITTEN (5 ngày làm việc)
    explanation_deadline_at  DATETIME2        NULL,
    explanation_received_at  DATETIME2        NULL,
    explanation_content      NVARCHAR(1000)   NULL,
    -- Mẫu 01 closing block + Mẫu "Biên bản về việc không nhận quyết định...": handover of the
    -- record itself to the violator (or their guardian), and the refusal-to-receive case.
    delivered_at              DATETIME2       NULL,
    delivered_to_name         NVARCHAR(150)   NULL,
    delivery_refused          BIT             NOT NULL DEFAULT 0,
    delivery_refusal_reason   NVARCHAR(500)   NULL,
    -- When the act happened, which may be before the record (Điều 6: 1-year limitation counts
    -- from it). NULL: at recorded_at.
    occurred_at               DATETIME2       NULL,
    -- The officer's own QR scan at the slot that found it (Điều 58: the record is made where the
    -- violation is found). Required for a record raised from a citizen's report unless the case
    -- went through a written verification (Điều 59), whose findings are verification_note.
    inspection_scan_id        BIGINT          NULL,
    verification_note         NVARCHAR(2000)  NULL,
    CONSTRAINT CK_Violations_Source
        CHECK (source IN ('ON_SITE','CUSTOMER_REPORT')),
    -- A record raised from a citizen's report is a customer-report record. The reverse does not
    -- hold: a report taken outside the app (phone, 1022) is CUSTOMER_REPORT with no report row.
    CONSTRAINT CK_Violations_SourceReport
        CHECK (source_report_id IS NULL OR source = 'CUSTOMER_REPORT'),
    -- must be pinned to something, or the record is not actionable
    CONSTRAINT CK_Violations_HasTarget
        CHECK (contract_id IS NOT NULL OR slot_id IS NOT NULL OR vendor_id IS NOT NULL),
    CONSTRAINT CK_Violations_WitnessRole
        CHECK (witness_role IS NULL OR witness_role IN ('WITNESS','WARD_REPRESENTATIVE')),
    CONSTRAINT CK_Violations_ExplanationMethod
        CHECK (explanation_method IS NULL OR explanation_method IN ('DIRECT','WRITTEN')),
    -- a case marked as requiring explanation must say which kind, so the deadline can be computed
    CONSTRAINT CK_Violations_ExplanationCoherent
        CHECK (explanation_required = 0 OR explanation_method IS NOT NULL),
    -- refusing to receive the record has to leave a reason behind, same as a waived penalty does
    CONSTRAINT CK_Violations_DeliveryRefusalReason
        CHECK (delivery_refused = 0 OR delivery_refusal_reason IS NOT NULL),
    CONSTRAINT CK_Violations_OccurredBeforeRecord
        CHECK (occurred_at IS NULL OR occurred_at <= recorded_at),
    CONSTRAINT FK_Violations_Type
        FOREIGN KEY (violation_type) REFERENCES ViolationTypes(violation_type_code),
    CONSTRAINT FK_Violations_Contract
        FOREIGN KEY (contract_id) REFERENCES RentalContracts(contract_id),
    CONSTRAINT FK_Violations_Slot
        FOREIGN KEY (slot_id) REFERENCES SidewalkSlots(slot_id),
    CONSTRAINT FK_Violations_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_Violations_RecordedBy
        FOREIGN KEY (recorded_by, recorder_role)
        REFERENCES UserAccounts(user_id, role_code),
    CONSTRAINT FK_Violations_SourceReport
        FOREIGN KEY (source_report_id) REFERENCES VendorReports(report_id),
    CONSTRAINT FK_Violations_InspectionScan
        FOREIGN KEY (inspection_scan_id) REFERENCES PermitScanLogs(scan_id)
);
CREATE INDEX IX_Violations_Contract ON Violations(contract_id);
CREATE INDEX IX_Violations_Slot     ON Violations(slot_id);
CREATE INDEX IX_Violations_Vendor   ON Violations(vendor_id);
-- WARD-19: at most one biên bản per report, even when two officers press "Lập biên bản" at once.
CREATE UNIQUE INDEX UQ_Violations_OnePerSourceReport
    ON Violations(source_report_id)
    WHERE source_report_id IS NOT NULL;

-- BR-33: amount always looked up from PenaltyFeeSchedules, never entered ad hoc,
-- then frozen here — a later rate change must not rewrite an issued penalty.
CREATE TABLE Penalties (
    penalty_id            BIGINT IDENTITY(1,1)  PRIMARY KEY,
    violation_id          BIGINT                NOT NULL UNIQUE,
    penalty_schedule_id   INT                   NOT NULL,
    amount                DECIMAL(18,0)         NOT NULL,
    penalty_status        NVARCHAR(20)          NOT NULL DEFAULT 'UNPAID',
    created_at            DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    paid_at               DATETIME2             NULL,
    waived_by             BIGINT                NULL,
    waiver_role           AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    waiver_reason         NVARCHAR(500)         NULL,
    waived_at             DATETIME2             NULL,
    -- WARD-13 sanction decision: number and signer. Signer name/title come from the
    -- authenticated officer and UserAccounts.sanction_authority_title, never from the client.
    decision_number       NVARCHAR(50)          NULL,
    signer_name           NVARCHAR(150)         NULL,
    signer_title          NVARCHAR(100)         NULL,
    -- Điều 73 Luật XLVPHC: the decision is carried out within 10 days (or the longer time it
    -- states). Past it, 0,05% of the unpaid fine is owed per day late (Điều 78 khoản 3).
    payment_due_date      DATE                  NULL,
    -- The Treasury account named in the decision, copied from the ward when it was signed.
    treasury_account_number NVARCHAR(50)        NULL,
    treasury_account_name   NVARCHAR(150)       NULL,
    treasury_bank_name      NVARCHAR(150)       NULL,
    -- Điều 77: a fine reduced or waived by a decision of the person who imposed it. The original
    -- amount is kept when it was reduced; a waiver also sets WAIVED below.
    relief_decision_number  NVARCHAR(50)        NULL,
    amount_before_relief    DECIMAL(18,0)       NULL,
    -- Điều 21-22 Luật XLVPHC: the main sanction is a warning (cảnh cáo) or a fine. A warning
    -- carries no money (amount 0, status WARNED, no due date, nothing to pay) but still cites
    -- the ward's rate row for its legal basis, and says why a warning was chosen.
    sanction_form           NVARCHAR(20)        NOT NULL DEFAULT 'FINE',
    warning_reason          NVARCHAR(500)       NULL,
    -- Điều 25: the additional sanction of suspending the sidewalk permit for 1-24 months,
    -- written into the same decision (the permit itself carries the dates). NULL: none.
    permit_suspension_months INT                NULL,
    -- Điều 25 khoản 2: the term is the middle of the row's frame unless mitigating or
    -- aggravating circumstances move it; any other term says why.
    permit_suspension_reason NVARCHAR(500)      NULL,
    -- Điều 15 khoản 3 Luật XLVPHC, Điều 35 Luật Khiếu nại: the day the decision's execution was
    -- suspended while a complaint against it runs. NULL: in force. The late-payment amount stops at
    -- this day, no reminder is sent, and on resumption the payment term moves by the days suspended.
    execution_suspended_on   DATE               NULL,
    CONSTRAINT CK_Penalties_Relief
        CHECK (amount_before_relief IS NULL
            OR (relief_decision_number IS NOT NULL AND amount_before_relief > amount)),
    CONSTRAINT CK_Penalties_Status
        CHECK (penalty_status IN ('UNPAID','PAID','WAIVED','CANCELLED','WARNED')),
    CONSTRAINT CK_Penalties_SanctionForm
        CHECK (sanction_form IN ('WARNING','FINE')),
    -- WARNED belongs to a warning and to nothing else; a warning is never owed or paid.
    CONSTRAINT CK_Penalties_FormCoherent
        CHECK ((sanction_form = 'WARNING' AND amount = 0 AND warning_reason IS NOT NULL
                AND penalty_status IN ('WARNED','CANCELLED'))
            OR (sanction_form = 'FINE' AND penalty_status <> 'WARNED')),
    CONSTRAINT CK_Penalties_SuspensionMonths
        CHECK (permit_suspension_months IS NULL OR permit_suspension_months BETWEEN 1 AND 24),
    -- a penalty recorded in error, or forgiven on appeal, has to leave a reason
    -- and a name behind: this is the money side of a public-authority workflow
    CONSTRAINT CK_Penalties_WaiverEvidence
        CHECK (penalty_status NOT IN ('WAIVED','CANCELLED')
               OR (waived_by IS NOT NULL AND waiver_reason IS NOT NULL AND waived_at IS NOT NULL)),
    CONSTRAINT FK_Penalties_Violation
        FOREIGN KEY (violation_id) REFERENCES Violations(violation_id),
    CONSTRAINT FK_Penalties_Schedule
        FOREIGN KEY (penalty_schedule_id) REFERENCES PenaltyFeeSchedules(penalty_schedule_id),
    CONSTRAINT FK_Penalties_WaivedBy
        FOREIGN KEY (waived_by, waiver_role)
        REFERENCES UserAccounts(user_id, role_code)
);
GO
-- Violations may be filed against an unidentified person (slot only). A penalty
-- cannot: Invoices.vendor_id is NOT NULL, so a penalty with nobody to bill would
-- be an unpayable row with no paper trail. The violation stays on record; the
-- penalty waits until the offender is identified and vendor_id is filled in.
CREATE TRIGGER TR_Penalties_RequireIdentifiedOffender
ON Penalties
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        JOIN Violations v ON v.violation_id = i.violation_id
        WHERE v.vendor_id IS NULL AND v.contract_id IS NULL
    )
    BEGIN
        RAISERROR (N'Cannot raise a penalty for a violation with no identified vendor or contract.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- Điều 125-126 Luật XLVPHC: things held as exhibits of a violation (tang vật, phương tiện vi
-- phạm). Each is HELD until the sanction decision confiscates it (tịch thu, an additional
-- sanction) or gives it back; one held by mistake, or past its time, is given back earlier.
-- Who held, decided and resolved each one must be a ward officer.
--   * khoản 1: held only on a ground the law gives (hold_ground), with its condition written
--     down (khoản 9) and sealed in the violator's presence, or a reason it was not (khoản 3).
--   * khoản 2: an officer holding without a decision reports within 24 hours to a holder of
--     the power to hold, who issues a hold decision; without one the things go back at once.
--   * khoản 8: held at most 7 working days from the day held (hold_until), extended only by
--     a decision to 1 month (giải trình/xác minh) or 2 months (complex cases) from that day.
--   * khoản 9: things held after the record get their own biên bản tạm giữ, signed by the
--     violator or, failing that, by at least one witness.
CREATE TABLE ViolationExhibits (
    exhibit_id         BIGINT IDENTITY(1,1)  PRIMARY KEY,
    violation_id       BIGINT                NOT NULL,
    description        NVARCHAR(300)         NOT NULL,
    quantity           DECIMAL(18,2)         NOT NULL,
    unit               NVARCHAR(30)          NOT NULL,
    condition_note     NVARCHAR(300)         NOT NULL,
    hold_ground        NVARCHAR(20)          NOT NULL,
    is_sealed          BIT                   NOT NULL,
    unsealed_reason    NVARCHAR(300)         NULL,
    photo_url          NVARCHAR(500)         NULL,
    -- 1: written in item 9 of the violation record, under its signatures. 0: held later,
    -- under its own biên bản tạm giữ, with the violator's signature or a witness's.
    held_with_record   BIT                   NOT NULL DEFAULT 1,
    violator_signed    BIT                   NULL,
    witness_name       NVARCHAR(150)         NULL,
    exhibit_status     NVARCHAR(20)          NOT NULL DEFAULT 'HELD',
    held_at            DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    held_by            BIGINT                NOT NULL,
    holder_role        AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    hold_until         DATE                  NOT NULL,
    hold_decision_number  NVARCHAR(50)       NULL,
    hold_decided_at       DATETIME2          NULL,
    hold_decided_by       BIGINT             NULL,
    hold_decider_role     AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    hold_extension_ground NVARCHAR(30)       NULL,
    hold_extension_decision_number NVARCHAR(50) NULL,
    hold_extension_reason NVARCHAR(500)      NULL,
    resolved_at        DATETIME2             NULL,
    resolved_by        BIGINT                NULL,
    resolver_role      AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    resolution_note    NVARCHAR(500)         NULL,
    CONSTRAINT CK_ViolationExhibits_Quantity
        CHECK (quantity > 0),
    CONSTRAINT CK_ViolationExhibits_HoldGround
        CHECK (hold_ground IN ('VERIFY','PREVENT','ENFORCE')),
    CONSTRAINT CK_ViolationExhibits_Sealing
        CHECK (is_sealed = 1 OR unsealed_reason IS NOT NULL),
    CONSTRAINT CK_ViolationExhibits_Signature
        CHECK (held_with_record = 1 OR violator_signed = 1 OR witness_name IS NOT NULL),
    CONSTRAINT CK_ViolationExhibits_HoldDecision
        CHECK ((hold_decision_number IS NULL AND hold_decided_at IS NULL AND hold_decided_by IS NULL)
            OR (hold_decision_number IS NOT NULL AND hold_decided_at IS NOT NULL AND hold_decided_by IS NOT NULL)),
    CONSTRAINT CK_ViolationExhibits_Extension
        CHECK ((hold_extension_ground IS NULL AND hold_extension_decision_number IS NULL AND hold_extension_reason IS NULL)
            OR (hold_extension_ground IN ('EXPLANATION_OR_VERIFICATION','COMPLEX')
                AND hold_extension_decision_number IS NOT NULL AND hold_extension_reason IS NOT NULL
                AND hold_decision_number IS NOT NULL)),
    CONSTRAINT CK_ViolationExhibits_Status
        CHECK (exhibit_status IN ('HELD','CONFISCATED','RETURNED')),
    CONSTRAINT CK_ViolationExhibits_Resolved
        CHECK ((exhibit_status = 'HELD' AND resolved_at IS NULL AND resolved_by IS NULL)
            OR (exhibit_status <> 'HELD' AND resolved_at IS NOT NULL AND resolved_by IS NOT NULL)),
    CONSTRAINT FK_ViolationExhibits_Violation
        FOREIGN KEY (violation_id) REFERENCES Violations(violation_id),
    CONSTRAINT FK_ViolationExhibits_HeldBy
        FOREIGN KEY (held_by, holder_role) REFERENCES UserAccounts(user_id, role_code),
    CONSTRAINT FK_ViolationExhibits_HoldDecidedBy
        FOREIGN KEY (hold_decided_by, hold_decider_role) REFERENCES UserAccounts(user_id, role_code),
    CONSTRAINT FK_ViolationExhibits_ResolvedBy
        FOREIGN KEY (resolved_by, resolver_role) REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_ViolationExhibits_Violation ON ViolationExhibits(violation_id);
GO

-- SYS-03: generated per contract from start_date + vendor-selected term (BR-18).
-- Not unique per contract any more: amending a contract supersedes its schedule
-- and generates the next revision, and the superseded rows are the audit trail.
CREATE TABLE FeeSchedules (
    fee_schedule_id   BIGINT IDENTITY(1,1)  PRIMARY KEY,
    contract_id       BIGINT                NOT NULL,
    revision          INT                   NOT NULL DEFAULT 1,
    total_amount      DECIMAL(18,0)         NOT NULL,
    generated_at      DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    superseded_at     DATETIME2             NULL,
    CONSTRAINT UQ_FeeSchedules_ContractRevision
        UNIQUE (contract_id, revision),
    CONSTRAINT FK_FeeSchedules_Contract
        FOREIGN KEY (contract_id) REFERENCES RentalContracts(contract_id)
);
CREATE UNIQUE INDEX UQ_FeeSchedules_CurrentPerContract
    ON FeeSchedules(contract_id)
    WHERE superseded_at IS NULL;

-- FEE-01/02
CREATE TABLE FeeScheduleItems (
    fee_item_id        BIGINT IDENTITY(1,1)  PRIMARY KEY,
    fee_schedule_id    BIGINT                NOT NULL,
    due_date           DATE                  NOT NULL,
    amount             DECIMAL(18,0)         NOT NULL,
    item_status         NVARCHAR(20)          NOT NULL DEFAULT 'PENDING',
    paid_at              DATETIME2             NULL,
    -- The refundable deposit inside this instalment's amount (first instalment only). Kept so
    -- a refund is computed from what was actually paid, not from the zone's price today.
    deposit_amount       DECIMAL(18,0)         NOT NULL DEFAULT 0,
    -- Set when a ward officer corrected the amount or due date by hand: what it was, who
    -- changed it, when and why (the audit log keeps the full trail).
    original_amount      DECIMAL(18,0)         NULL,
    adjusted_by          BIGINT                NULL,
    adjusted_at          DATETIME2             NULL,
    adjustment_reason    NVARCHAR(500)         NULL,
    CONSTRAINT CK_FeeScheduleItems_DepositNotNegative
        CHECK (deposit_amount >= 0),
    CONSTRAINT CK_FeeScheduleItems_AdjustmentEvidence
        CHECK (adjusted_at IS NULL
               OR (adjusted_by IS NOT NULL AND adjustment_reason IS NOT NULL)),
    CONSTRAINT FK_FeeScheduleItems_AdjustedBy
        FOREIGN KEY (adjusted_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT CK_FeeScheduleItems_Status
        -- CANCELLED: a future (not-yet-due) instalment dropped by a voluntary contract
        -- cancellation (SIDE-07) -- never refunded, never collected; PAID instalments are
        -- untouched (Phase D policy: paid periods are not refunded on early cancellation).
        CHECK (item_status IN ('PENDING','PAID','OVERDUE','CANCELLED')),
    CONSTRAINT FK_FeeScheduleItems_Schedule
        FOREIGN KEY (fee_schedule_id) REFERENCES FeeSchedules(fee_schedule_id)
);
CREATE INDEX IX_FeeScheduleItems_DueDate ON FeeScheduleItems(due_date, item_status);
-- Fee list per schedule, and TR_RentalContracts_NoCancelWithDebt (UPDLOCK/HOLDLOCK).
CREATE INDEX IX_FeeScheduleItems_Schedule ON FeeScheduleItems(fee_schedule_id, item_status);

-- The rental deposit handed back when a contract ends. One row per contract: the deposit is
-- taken once (first instalment) and given back once. Money moves outside the system (cash or a
-- bank transfer), so this is the officer's record of it; a partial refund must say why.
CREATE TABLE DepositRefunds (
    refund_id         BIGINT IDENTITY(1,1)  PRIMARY KEY,
    contract_id       BIGINT                NOT NULL UNIQUE,
    deposit_paid      DECIMAL(18,0)         NOT NULL,
    amount            DECIMAL(18,0)         NOT NULL,
    deduction_reason  NVARCHAR(500)         NULL,
    method            NVARCHAR(20)          NOT NULL,
    reference         NVARCHAR(100)         NULL,
    refunded_by       BIGINT                NOT NULL,
    refunded_at       DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_DepositRefunds_Amount
        CHECK (amount >= 0 AND amount <= deposit_paid),
    CONSTRAINT CK_DepositRefunds_DeductionReason
        CHECK (amount = deposit_paid OR deduction_reason IS NOT NULL),
    CONSTRAINT CK_DepositRefunds_Method
        CHECK (method IN ('CASH','BANK_TRANSFER')),
    CONSTRAINT FK_DepositRefunds_Contract
        FOREIGN KEY (contract_id) REFERENCES RentalContracts(contract_id),
    CONSTRAINT FK_DepositRefunds_RefundedBy
        FOREIGN KEY (refunded_by) REFERENCES UserAccounts(user_id)
);

-- FEE-03, SYS-05: issued only after a confirmed payment (BR-32)
CREATE TABLE Invoices (
    invoice_id       BIGINT IDENTITY(1,1)  PRIMARY KEY,
    invoice_number   NVARCHAR(40)          NOT NULL UNIQUE,
    fee_item_id      BIGINT                NULL,
    penalty_id       BIGINT                NULL,
    vendor_id        BIGINT                NOT NULL,
    amount           DECIMAL(18,0)         NOT NULL,
    issued_at         DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    -- exactly one source: an invoice covers a fee instalment or a penalty,
    -- never both, or the amount cannot be reconciled to a single obligation
    CONSTRAINT CK_Invoices_ExactlyOneSource
        CHECK (
            (CASE WHEN fee_item_id IS NULL THEN 0 ELSE 1 END)
          + (CASE WHEN penalty_id  IS NULL THEN 0 ELSE 1 END) = 1
        ),
    CONSTRAINT FK_Invoices_FeeItem
        FOREIGN KEY (fee_item_id) REFERENCES FeeScheduleItems(fee_item_id),
    CONSTRAINT FK_Invoices_Penalty
        FOREIGN KEY (penalty_id) REFERENCES Penalties(penalty_id),
    CONSTRAINT FK_Invoices_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id)
);
CREATE INDEX IX_Invoices_Vendor ON Invoices(vendor_id);
-- One invoice per obligation. The application checks the instalment/penalty is still payable
-- before issuing; this is the backstop for two payments settling it at once.
CREATE UNIQUE INDEX UX_Invoices_FeeItem ON Invoices(fee_item_id) WHERE fee_item_id IS NOT NULL;
CREATE UNIQUE INDEX UX_Invoices_Penalty ON Invoices(penalty_id) WHERE penalty_id IS NOT NULL;

-- Where money is paid TO. StreetBiz holds no money: each household (for its orders) and each
-- ward (for its rental fees) connects its own payOS channel, the payer transfers straight into
-- that account by VietQR, and payOS's webhook / status API tells StreetBiz the money arrived.
-- The channel's API key and checksum key are encrypted by the application (AES-GCM, key in
-- configuration) before they are written; this table never holds them in clear.
-- webhook_token is the unguessable part of the channel's webhook URL
-- (/api/payments/payos/callback/{token}): it tells StreetBiz whose checksum key verifies the
-- request without exposing an id. A disconnected account is DISABLED, not deleted, so a late
-- webhook for one of its earlier payments can still be verified.
CREATE TABLE PayeeAccounts (
    payee_account_id        BIGINT IDENTITY(1,1)  PRIMARY KEY,
    owner_type              NVARCHAR(10)          NOT NULL,
    vendor_id               BIGINT                NULL,
    ward_unit_id            INT                   NULL,
    ward_unit_type          AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    provider                NVARCHAR(20)          NOT NULL DEFAULT 'PAYOS',
    client_id               NVARCHAR(100)         NOT NULL,
    api_key_protected       NVARCHAR(1000)        NOT NULL,
    checksum_key_protected  NVARCHAR(1000)        NOT NULL,
    bank_name               NVARCHAR(100)         NULL,
    account_number          NVARCHAR(50)          NULL,
    account_name            NVARCHAR(150)         NULL,
    webhook_token           NVARCHAR(64)          NOT NULL UNIQUE,
    status                  NVARCHAR(20)          NOT NULL DEFAULT 'ACTIVE',
    last_error              NVARCHAR(500)         NULL,
    webhook_confirmed_at    DATETIME2             NULL,
    verified_at             DATETIME2             NULL,
    last_checked_at         DATETIME2             NULL,
    created_by              BIGINT                NOT NULL,
    created_at              DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at              DATETIME2             NULL,
    CONSTRAINT CK_PayeeAccounts_Owner
        CHECK ((owner_type = 'VENDOR' AND vendor_id IS NOT NULL AND ward_unit_id IS NULL)
            OR (owner_type = 'WARD' AND ward_unit_id IS NOT NULL AND vendor_id IS NULL)),
    CONSTRAINT CK_PayeeAccounts_Provider CHECK (provider IN ('PAYOS')),
    CONSTRAINT CK_PayeeAccounts_Status CHECK (status IN ('ACTIVE','ERROR','DISABLED')),
    CONSTRAINT FK_PayeeAccounts_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_PayeeAccounts_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_PayeeAccounts_CreatedBy
        FOREIGN KEY (created_by) REFERENCES UserAccounts(user_id)
);
-- One receiving account per household and per ward; reconnecting replaces its keys in place.
CREATE UNIQUE INDEX UX_PayeeAccounts_Vendor ON PayeeAccounts(vendor_id) WHERE vendor_id IS NOT NULL;
CREATE UNIQUE INDEX UX_PayeeAccounts_Ward ON PayeeAccounts(ward_unit_id) WHERE ward_unit_id IS NOT NULL;

-- Households pay rental fees into the ward's account, so changing it is a four-eyes step: an
-- officer without sanction authority only proposes new keys (verified with payOS, encrypted like
-- PayeeAccounts); the Chairman/Vice-Chairman (sanction authority) approves or rejects them. One
-- proposal waits per ward; a newer one cancels the older.
CREATE TABLE PayeeAccountChangeRequests (
    request_id              BIGINT IDENTITY(1,1)  PRIMARY KEY,
    ward_unit_id            INT                   NOT NULL,
    ward_unit_type          AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    client_id               NVARCHAR(100)         NOT NULL,
    api_key_protected       NVARCHAR(1000)        NOT NULL,
    checksum_key_protected  NVARCHAR(1000)        NOT NULL,
    bank_name               NVARCHAR(100)         NULL,
    account_number          NVARCHAR(50)          NULL,
    account_name            NVARCHAR(150)         NULL,
    status                  NVARCHAR(20)          NOT NULL DEFAULT 'PENDING',
    requested_by            BIGINT                NOT NULL,
    requested_at            DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    decided_by              BIGINT                NULL,
    decided_at              DATETIME2             NULL,
    decision_note           NVARCHAR(500)         NULL,
    CONSTRAINT CK_PayeeAccountChangeRequests_Status
        CHECK (status IN ('PENDING','APPROVED','REJECTED','CANCELLED')),
    CONSTRAINT CK_PayeeAccountChangeRequests_Decision
        CHECK ((status = 'PENDING' AND decided_by IS NULL AND decided_at IS NULL)
            OR (status = 'CANCELLED' AND decided_at IS NOT NULL)
            OR (status IN ('APPROVED','REJECTED') AND decided_by IS NOT NULL AND decided_at IS NOT NULL
                AND decided_by <> requested_by
                AND (status = 'APPROVED' OR decision_note IS NOT NULL))),
    CONSTRAINT FK_PayeeAccountChangeRequests_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_PayeeAccountChangeRequests_RequestedBy
        FOREIGN KEY (requested_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_PayeeAccountChangeRequests_DecidedBy
        FOREIGN KEY (decided_by) REFERENCES UserAccounts(user_id)
);
CREATE UNIQUE INDEX UX_PayeeAccountChangeRequests_OnePending
    ON PayeeAccountChangeRequests(ward_unit_id) WHERE status = 'PENDING';

-- SYS-04: idempotent callback processing (BR-37). order_id FK added later
-- (ALTER TABLE) once the Phase 2 Orders table exists.
CREATE TABLE PaymentTransactions (
    transaction_id         BIGINT IDENTITY(1,1)  PRIMARY KEY,
    idempotency_key        NVARCHAR(100)         NOT NULL UNIQUE,
    payment_purpose         NVARCHAR(20)          NOT NULL,
    fee_item_id             BIGINT                NULL,
    penalty_id              BIGINT                NULL,
    order_id                BIGINT                NULL,  -- FK added at end of script
    -- REGISTRATION_FEE: the household-business filing whose fee this pays (Bước 4).
    registration_id         BIGINT                NULL,
    provider                 NVARCHAR(30)          NOT NULL,
    provider_reference       NVARCHAR(100)         NULL,
    amount                    DECIMAL(18,0)         NOT NULL,
    transaction_status       NVARCHAR(20)          NOT NULL DEFAULT 'PENDING',
    callback_received_at    DATETIME2             NULL,
    created_at                DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    -- PAYOS: whose account the money goes to (the ward for a fee, the household for an order).
    -- Only that account's webhook can settle the transaction.
    payee_account_id         BIGINT                NULL,
    -- PAYOS: the payment link as payOS returned it (QR content, link, attempt), so the same QR
    -- is shown again after a reload instead of opening a second link.
    checkout_payload         NVARCHAR(MAX)         NULL,
    CONSTRAINT CK_PaymentTransactions_Purpose
        CHECK (payment_purpose IN ('RENTAL_FEE','PENALTY','ORDER','REGISTRATION_FEE')),
    CONSTRAINT CK_PaymentTransactions_Provider
        -- CASH / BANK_TRANSFER: a fee or penalty a ward officer recorded as collected in person.
        -- PAYOS: a VietQR transfer straight into the payee's own payOS account.
        -- TREASURY: a fine paid to the State Treasury, confirmed by the ward from its receipt.
        CHECK (provider IN ('MOMO','ZALOPAY','PAYOS','CASH','BANK_TRANSFER','TREASURY')),
    CONSTRAINT CK_PaymentTransactions_PayeeProvider
        CHECK (payee_account_id IS NULL OR provider = 'PAYOS'),
    CONSTRAINT CK_PaymentTransactions_Status
        CHECK (transaction_status IN ('PENDING','SUCCESS','FAILED','REFUND_REQUIRED','REFUNDED')),
    -- payment_purpose must agree with which target column is filled; without
    -- this a RENTAL_FEE row can carry a penalty_id, or no target at all
    CONSTRAINT CK_PaymentTransactions_PurposeMatchesTarget
        CHECK (
            (payment_purpose = 'RENTAL_FEE' AND fee_item_id IS NOT NULL AND penalty_id  IS NULL AND order_id    IS NULL AND registration_id IS NULL)
         OR (payment_purpose = 'PENALTY'    AND penalty_id  IS NOT NULL AND fee_item_id IS NULL AND order_id    IS NULL AND registration_id IS NULL)
         OR (payment_purpose = 'ORDER'      AND order_id    IS NOT NULL AND fee_item_id IS NULL AND penalty_id  IS NULL AND registration_id IS NULL)
         OR (payment_purpose = 'REGISTRATION_FEE' AND registration_id IS NOT NULL AND fee_item_id IS NULL AND penalty_id IS NULL AND order_id IS NULL)
        ),
    CONSTRAINT FK_PaymentTransactions_Registration
        FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id),
    CONSTRAINT FK_PaymentTransactions_FeeItem
        FOREIGN KEY (fee_item_id) REFERENCES FeeScheduleItems(fee_item_id),
    CONSTRAINT FK_PaymentTransactions_Penalty
        FOREIGN KEY (penalty_id) REFERENCES Penalties(penalty_id),
    CONSTRAINT FK_PaymentTransactions_PayeeAccount
        FOREIGN KEY (payee_account_id) REFERENCES PayeeAccounts(payee_account_id)
);
CREATE INDEX IX_PaymentTransactions_Order ON PaymentTransactions(order_id);
CREATE INDEX IX_PaymentTransactions_Registration
    ON PaymentTransactions(registration_id) WHERE registration_id IS NOT NULL;
CREATE INDEX IX_PaymentTransactions_PayeeAccount
    ON PaymentTransactions(payee_account_id) WHERE payee_account_id IS NOT NULL;

-- SYS-04. PaymentTransactions.idempotency_key stops a callback being applied
-- twice, but it keeps nothing of what the provider actually sent. When MoMo or
-- ZaloPay disputes a payment months later, the signed payload is the evidence,
-- so every callback is stored whether or not it matched a transaction and
-- whether or not its signature checked out.
CREATE TABLE PaymentCallbackEvents (
    callback_event_id    BIGINT IDENTITY(1,1)  PRIMARY KEY,
    provider             NVARCHAR(30)          NOT NULL,
    provider_reference   NVARCHAR(100)         NULL,
    transaction_id       BIGINT                NULL,  -- NULL when nothing matched
    raw_payload          NVARCHAR(MAX)         NOT NULL,
    signature_valid      BIT                   NOT NULL,
    processing_result    NVARCHAR(20)          NOT NULL,
    received_at          DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_PaymentCallbackEvents_Provider
        CHECK (provider IN ('MOMO','ZALOPAY','PAYOS')),
    CONSTRAINT CK_PaymentCallbackEvents_Result
        CHECK (processing_result IN ('APPLIED','DUPLICATE','UNMATCHED','REJECTED')),
    CONSTRAINT FK_PaymentCallbackEvents_Transaction
        FOREIGN KEY (transaction_id) REFERENCES PaymentTransactions(transaction_id)
);
CREATE INDEX IX_PaymentCallbackEvents_Reference
    ON PaymentCallbackEvents(provider, provider_reference);

-- The State Treasury's own list of the fines it collected for a ward (the statement the ward
-- receives from its Treasury, imported as an Excel file). The households' receipts are checked
-- against it: a receipt only proves a payment once the Treasury's list has the same money.
CREATE TABLE TreasuryStatementImports (
    import_id       BIGINT IDENTITY(1,1)  PRIMARY KEY,
    ward_unit_id    INT                   NOT NULL,
    ward_unit_type  AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    file_name       NVARCHAR(200)         NOT NULL,
    period_from     DATE                  NULL,
    period_to       DATE                  NULL,
    line_count      INT                   NOT NULL,
    matched_count   INT                   NOT NULL,
    imported_by     BIGINT                NOT NULL,
    importer_role   AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    imported_at     DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_TreasuryStatementImports_Counts
        CHECK (line_count >= 0 AND matched_count BETWEEN 0 AND line_count),
    CONSTRAINT CK_TreasuryStatementImports_Period
        CHECK (period_from IS NULL OR period_to IS NULL OR period_from <= period_to),
    CONSTRAINT FK_TreasuryStatementImports_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_TreasuryStatementImports_ImportedBy
        FOREIGN KEY (imported_by, importer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_TreasuryStatementImports_Ward ON TreasuryStatementImports(ward_unit_id, imported_at);

-- One collected payment on a Treasury statement, and the fine it was matched to (if any).
CREATE TABLE TreasuryStatementLines (
    line_id             BIGINT IDENTITY(1,1)  PRIMARY KEY,
    import_id           BIGINT                NOT NULL,
    line_no             INT                   NOT NULL,
    paid_on             DATE                  NULL,
    reference           NVARCHAR(100)         NULL,   -- the Treasury's document / transaction number
    decision_number     NVARCHAR(50)          NULL,
    amount              DECIMAL(18,0)         NOT NULL,
    payer_name          NVARCHAR(150)         NULL,
    matched_penalty_id  BIGINT                NULL,
    CONSTRAINT CK_TreasuryStatementLines_Amount CHECK (amount > 0),
    CONSTRAINT UQ_TreasuryStatementLines_Line UNIQUE (import_id, line_no),
    CONSTRAINT FK_TreasuryStatementLines_Import
        FOREIGN KEY (import_id) REFERENCES TreasuryStatementImports(import_id),
    CONSTRAINT FK_TreasuryStatementLines_Penalty
        FOREIGN KEY (matched_penalty_id) REFERENCES Penalties(penalty_id)
);
CREATE INDEX IX_TreasuryStatementLines_Reference ON TreasuryStatementLines(reference);

-- A fine is paid to the State Treasury, never through StreetBiz (Luật XLVPHC Điều 78: into the
-- Treasury account named in the decision). The household uploads the receipt; a ward officer
-- checks it and, on ACCEPTED, the penalty is recorded as paid (a TREASURY PaymentTransactions
-- row). One receipt may wait for review per penalty at a time. treasury_line_id is set once the
-- receipt is found on a Treasury statement: from then on the payment is confirmed by the Treasury.
CREATE TABLE PenaltyPaymentReceipts (
    receipt_id            BIGINT IDENTITY(1,1)  PRIMARY KEY,
    penalty_id            BIGINT                NOT NULL,
    submitted_by          BIGINT                NOT NULL,
    receipt_url           NVARCHAR(500)         NOT NULL,
    reference             NVARCHAR(100)         NULL,   -- the Treasury receipt / transfer number
    paid_on               DATE                  NOT NULL,
    note                  NVARCHAR(500)         NULL,
    status                NVARCHAR(20)          NOT NULL DEFAULT 'SUBMITTED',
    submitted_at          DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    reviewed_by           BIGINT                NULL,
    reviewer_role         AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    reviewed_at           DATETIME2             NULL,
    review_note           NVARCHAR(500)         NULL,
    treasury_line_id      BIGINT                NULL,
    treasury_checked_at   DATETIME2             NULL,
    CONSTRAINT CK_PenaltyPaymentReceipts_TreasuryCheck
        CHECK ((treasury_line_id IS NULL AND treasury_checked_at IS NULL)
            OR (treasury_line_id IS NOT NULL AND treasury_checked_at IS NOT NULL)),
    CONSTRAINT FK_PenaltyPaymentReceipts_TreasuryLine
        FOREIGN KEY (treasury_line_id) REFERENCES TreasuryStatementLines(line_id),
    CONSTRAINT CK_PenaltyPaymentReceipts_Status
        CHECK (status IN ('SUBMITTED','ACCEPTED','REJECTED')),
    -- a decision on a receipt names who made it and when; a rejection also says why
    CONSTRAINT CK_PenaltyPaymentReceipts_Review
        CHECK (status = 'SUBMITTED'
            OR (reviewed_by IS NOT NULL AND reviewed_at IS NOT NULL
                AND (status = 'ACCEPTED' OR review_note IS NOT NULL))),
    CONSTRAINT FK_PenaltyPaymentReceipts_Penalty
        FOREIGN KEY (penalty_id) REFERENCES Penalties(penalty_id),
    CONSTRAINT FK_PenaltyPaymentReceipts_SubmittedBy
        FOREIGN KEY (submitted_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_PenaltyPaymentReceipts_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE UNIQUE INDEX UX_PenaltyPaymentReceipts_OnePending
    ON PenaltyPaymentReceipts(penalty_id) WHERE status = 'SUBMITTED';
CREATE INDEX IX_PenaltyPaymentReceipts_Reference
    ON PenaltyPaymentReceipts(reference) WHERE reference IS NOT NULL;
GO

-- How each evidence file came in, kept apart from the file so the privacy stripping of EXIF/GPS
-- from the stored copy does not lose the trail (Luật XLVPHC Điều 58 khoản 7, Điều 64). One row
-- per upload; never changed or removed (TR_EvidenceCaptures_AppendOnly). original_sha256 is the
-- hash of the bytes as the device sent them, sha256 that of the stored copy anyone can download
-- and check. CAMERA is the in-app camera of the ward app; LIBRARY a picked file; WEB the web
-- form. The device's own time and position are what it reported: received_at is the server's.
CREATE TABLE EvidenceCaptures (
    capture_id          BIGINT IDENTITY(1,1)  PRIMARY KEY,
    file_url            NVARCHAR(500)         NOT NULL,
    original_sha256     CHAR(64)              NOT NULL,
    sha256              CHAR(64)              NOT NULL,
    uploaded_by         BIGINT                NOT NULL,
    uploader_role       NVARCHAR(30)          NOT NULL,
    capture_method      NVARCHAR(20)          NOT NULL,
    latitude            DECIMAL(9,6)          NULL,
    longitude           DECIMAL(9,6)          NULL,
    accuracy_meters     DECIMAL(9,2)          NULL,
    device_captured_at  DATETIME2             NULL,
    received_at         DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_EvidenceCaptures_File UNIQUE (file_url),
    CONSTRAINT CK_EvidenceCaptures_Method
        CHECK (capture_method IN ('CAMERA','LIBRARY','WEB')),
    CONSTRAINT CK_EvidenceCaptures_Position
        CHECK ((latitude IS NULL AND longitude IS NULL)
            OR (latitude IS NOT NULL AND longitude IS NOT NULL
                AND latitude BETWEEN -90 AND 90 AND longitude BETWEEN -180 AND 180)),
    CONSTRAINT FK_EvidenceCaptures_UploadedBy
        FOREIGN KEY (uploaded_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_EvidenceCaptures_Uploader ON EvidenceCaptures(uploaded_by, received_at);
GO
CREATE TRIGGER TR_EvidenceCaptures_AppendOnly
ON EvidenceCaptures
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51020, N'EvidenceCaptures is append-only: how a piece of evidence came in is never rewritten or removed.', 1;
END;
GO

-- Thu hồi ô in two steps, as the contract promises (Điều 6 khoản 4): a notice of the intended
-- revocation with its grounds and the money it would settle, the household's explanation within
-- 2 (in person) or 5 (in writing) working days, then a numbered decision signed by the person with
-- authority. VIOLATION follows the contract's ladder; PUBLIC_INTEREST and FORCE_MAJEURE end the use
-- of the slot for reasons not of the household's making, so the unused days of the period it paid
-- for are refunded (Điều 7 khoản 2). The settlement figures are frozen in the decision.
--   NOTICED -> DECIDED | WITHDRAWN;  DECIDED -> ANNULLED (by a complaint decision, SanctionComplaints)
-- An annulled revocation either gives the slot back (restored = 1) or, when the slot has since been
-- let to someone else, refunds the unused days and the whole deposit (restored = 0).
CREATE TABLE PermitRevocations (
    revocation_id          BIGINT IDENTITY(1,1)  PRIMARY KEY,
    contract_id            BIGINT                NOT NULL,
    permit_id              BIGINT                NOT NULL,
    ward_unit_id           INT                   NOT NULL,
    ward_unit_type         AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    revocation_kind        NVARCHAR(20)          NOT NULL,
    grounds                NVARCHAR(1000)        NOT NULL,
    legal_basis            NVARCHAR(500)         NOT NULL,
    based_on_threshold     BIT                   NOT NULL DEFAULT 0,
    revocation_status      NVARCHAR(20)          NOT NULL DEFAULT 'NOTICED',
    noticed_by             BIGINT                NOT NULL,
    noticer_role           AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    noticed_at             DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    explanation_method     NVARCHAR(20)          NOT NULL DEFAULT 'WRITTEN',
    explanation_due_on     DATE                  NOT NULL,
    explanation_text       NVARCHAR(2000)        NULL,
    explained_at           DATETIME2             NULL,
    decision_number        NVARCHAR(50)          NULL,
    decided_by             BIGINT                NULL,
    decider_role           AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    decided_at             DATETIME2             NULL,
    signer_name            NVARCHAR(150)         NULL,
    signer_title           NVARCHAR(100)         NULL,
    decision_reasoning     NVARCHAR(2000)        NULL,
    effective_on           DATE                  NULL,
    handover_due_on        DATE                  NULL,
    -- PUBLIC_INTEREST is noticed 30 days ahead (contract Điều 7); an earlier decision says why.
    urgent_reason          NVARCHAR(500)         NULL,
    -- Settlement as decided. unused_days counts the days of the current paid period after the
    -- last day of use; rent_refund_amount is what of the rent paid comes back.
    unused_days            INT                   NULL,
    rent_refund_amount     DECIMAL(18,0)         NULL,
    deposit_paid           DECIMAL(18,0)         NULL,
    outstanding_fees       DECIMAL(18,0)         NULL,
    deposit_refund_due_on  DATE                  NULL,
    rent_refunded_at       DATETIME2             NULL,
    rent_refund_reference  NVARCHAR(100)         NULL,
    rent_refunded_by       BIGINT                NULL,
    closed_by              BIGINT                NULL,
    closed_at              DATETIME2             NULL,
    close_reason           NVARCHAR(1000)        NULL,
    restored               BIT                   NULL,
    last_reminded_on       DATE                  NULL,
    CONSTRAINT CK_PermitRevocations_Kind
        CHECK (revocation_kind IN ('VIOLATION','PUBLIC_INTEREST','FORCE_MAJEURE')),
    CONSTRAINT CK_PermitRevocations_Status
        CHECK (revocation_status IN ('NOTICED','DECIDED','WITHDRAWN','ANNULLED')),
    CONSTRAINT CK_PermitRevocations_ExplanationMethod
        CHECK (explanation_method IN ('DIRECT','WRITTEN')),
    CONSTRAINT CK_PermitRevocations_Explanation
        CHECK ((explanation_text IS NULL AND explained_at IS NULL)
            OR (explanation_text IS NOT NULL AND explained_at IS NOT NULL)),
    -- A decision names its number, signer, day and settlement; an annulled one keeps them.
    CONSTRAINT CK_PermitRevocations_Decision
        CHECK (revocation_status IN ('NOTICED','WITHDRAWN')
            OR (decision_number IS NOT NULL AND decided_by IS NOT NULL AND decided_at IS NOT NULL
                AND signer_name IS NOT NULL AND signer_title IS NOT NULL AND effective_on IS NOT NULL
                AND handover_due_on IS NOT NULL AND unused_days IS NOT NULL AND rent_refund_amount IS NOT NULL
                AND deposit_paid IS NOT NULL AND outstanding_fees IS NOT NULL)),
    CONSTRAINT CK_PermitRevocations_Closed
        CHECK (revocation_status NOT IN ('WITHDRAWN','ANNULLED')
            OR (closed_by IS NOT NULL AND closed_at IS NOT NULL AND close_reason IS NOT NULL)),
    CONSTRAINT CK_PermitRevocations_Restored
        CHECK ((revocation_status = 'ANNULLED' AND restored IS NOT NULL)
            OR (revocation_status <> 'ANNULLED' AND restored IS NULL)),
    CONSTRAINT CK_PermitRevocations_Amounts
        CHECK ((unused_days IS NULL OR unused_days >= 0)
           AND (rent_refund_amount IS NULL OR rent_refund_amount >= 0)
           AND (deposit_paid IS NULL OR deposit_paid >= 0)
           AND (outstanding_fees IS NULL OR outstanding_fees >= 0)),
    CONSTRAINT CK_PermitRevocations_RentRefund
        CHECK ((rent_refunded_at IS NULL AND rent_refund_reference IS NULL AND rent_refunded_by IS NULL)
            OR (rent_refunded_at IS NOT NULL AND rent_refund_reference IS NOT NULL AND rent_refunded_by IS NOT NULL
                AND rent_refund_amount > 0)),
    CONSTRAINT FK_PermitRevocations_Contract
        FOREIGN KEY (contract_id) REFERENCES RentalContracts(contract_id),
    CONSTRAINT FK_PermitRevocations_Permit
        FOREIGN KEY (permit_id) REFERENCES DigitalPermits(permit_id),
    CONSTRAINT FK_PermitRevocations_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_PermitRevocations_NoticedBy
        FOREIGN KEY (noticed_by, noticer_role)
        REFERENCES UserAccounts(user_id, role_code),
    CONSTRAINT FK_PermitRevocations_DecidedBy
        FOREIGN KEY (decided_by, decider_role)
        REFERENCES UserAccounts(user_id, role_code),
    CONSTRAINT FK_PermitRevocations_RentRefundedBy
        FOREIGN KEY (rent_refunded_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_PermitRevocations_ClosedBy
        FOREIGN KEY (closed_by) REFERENCES UserAccounts(user_id)
);
-- A contract is noticed or revoked once at a time; a withdrawn notice or an annulled decision
-- leaves room for a new one.
CREATE UNIQUE INDEX UQ_PermitRevocations_OneOpenPerContract
    ON PermitRevocations(contract_id) WHERE revocation_status IN ('NOTICED','DECIDED');
CREATE INDEX IX_PermitRevocations_WardStatus ON PermitRevocations(ward_unit_id, revocation_status);

-- Khiếu nại lần đầu (Luật Khiếu nại 2011, sửa đổi 2025) against a sanction decision (a penalty)
-- or a revocation decision, sent to the person who made it. Received in the app, which is the
-- household's signed application (Điều 8: the account that files is the signature).
--   SUBMITTED -> ACCEPTED (thụ lý, Điều 27: within 7 working days) | NOT_ACCEPTED (with the reason,
--                Điều 11) | WITHDRAWN (by the household, any time before the decision)
--   ACCEPTED  -> RESOLVED (Điều 28, 31: within 30 days, 45 when complex) | WITHDRAWN
-- The second complaint goes to the provincial chairman (Điều 21 khoản 2) outside StreetBiz.
-- attachment_urls are the household's own files: kept, shown, and never treated as verified.
-- Execution may be suspended while the complaint runs (Điều 35; Luật XLVPHC Điều 15 khoản 3):
-- no reminders, no late-payment amount, and the days do not count against the payment term.
CREATE TABLE SanctionComplaints (
    complaint_id                BIGINT IDENTITY(1,1)  PRIMARY KEY,
    target_type                 NVARCHAR(20)          NOT NULL,
    penalty_id                  BIGINT                NULL,
    revocation_id               BIGINT                NULL,
    vendor_id                   BIGINT                NOT NULL,
    filed_by                    BIGINT                NOT NULL,
    ward_unit_id                INT                   NOT NULL,
    ward_unit_type              AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    decision_date               DATE                  NOT NULL,
    content                     NVARCHAR(2000)        NOT NULL,
    requested_outcome           NVARCHAR(20)          NOT NULL,
    requested_amount            DECIMAL(18,0)         NULL,
    attachment_urls             NVARCHAR(2000)        NULL,
    complaint_status            NVARCHAR(20)          NOT NULL DEFAULT 'SUBMITTED',
    submitted_at                DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    acceptance_due_on           DATE                  NOT NULL,
    accepted_by                 BIGINT                NULL,
    acceptor_role               AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    accepted_at                 DATETIME2             NULL,
    acceptance_note             NVARCHAR(1000)        NULL,
    is_complex                  BIT                   NOT NULL DEFAULT 0,
    resolution_due_on           DATE                  NULL,
    dialogue_at                 DATETIME2             NULL,
    dialogue_minutes            NVARCHAR(2000)        NULL,
    execution_suspended_at      DATETIME2             NULL,
    suspension_decision_number  NVARCHAR(50)          NULL,
    outcome                     NVARCHAR(20)          NULL,
    resolution_decision_number  NVARCHAR(50)          NULL,
    resolution_summary          NVARCHAR(2000)        NULL,
    amended_amount              DECIMAL(18,0)         NULL,
    resolved_by                 BIGINT                NULL,
    resolver_role               AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    resolved_at                 DATETIME2             NULL,
    resolver_name               NVARCHAR(150)         NULL,
    resolver_title              NVARCHAR(100)         NULL,
    withdrawn_at                DATETIME2             NULL,
    last_reminded_on            DATE                  NULL,
    CONSTRAINT CK_SanctionComplaints_Target
        CHECK ((target_type = 'PENALTY' AND penalty_id IS NOT NULL AND revocation_id IS NULL)
            OR (target_type = 'REVOCATION' AND revocation_id IS NOT NULL AND penalty_id IS NULL)),
    CONSTRAINT CK_SanctionComplaints_Requested
        CHECK (requested_outcome IN ('ANNUL','AMEND')
           AND (requested_amount IS NULL OR (requested_outcome = 'AMEND' AND requested_amount >= 0))),
    CONSTRAINT CK_SanctionComplaints_Status
        CHECK (complaint_status IN ('SUBMITTED','ACCEPTED','NOT_ACCEPTED','WITHDRAWN','RESOLVED')),
    -- Who received it and when, for every status past SUBMITTED but a withdrawal before that.
    CONSTRAINT CK_SanctionComplaints_Acceptance
        CHECK (complaint_status IN ('SUBMITTED','WITHDRAWN')
            OR (accepted_by IS NOT NULL AND accepted_at IS NOT NULL)),
    CONSTRAINT CK_SanctionComplaints_NotAcceptedReason
        CHECK (complaint_status <> 'NOT_ACCEPTED' OR acceptance_note IS NOT NULL),
    CONSTRAINT CK_SanctionComplaints_ResolutionDue
        CHECK (complaint_status NOT IN ('ACCEPTED','RESOLVED') OR resolution_due_on IS NOT NULL),
    CONSTRAINT CK_SanctionComplaints_Dialogue
        CHECK ((dialogue_at IS NULL AND dialogue_minutes IS NULL)
            OR (dialogue_at IS NOT NULL AND dialogue_minutes IS NOT NULL)),
    CONSTRAINT CK_SanctionComplaints_Suspension
        CHECK ((execution_suspended_at IS NULL AND suspension_decision_number IS NULL)
            OR (execution_suspended_at IS NOT NULL AND suspension_decision_number IS NOT NULL)),
    CONSTRAINT CK_SanctionComplaints_Outcome
        CHECK (outcome IS NULL OR outcome IN ('UPHELD','AMENDED','ANNULLED')),
    -- Điều 31: a resolution is a numbered decision, signed, with its findings and conclusion.
    CONSTRAINT CK_SanctionComplaints_Resolution
        CHECK ((complaint_status = 'RESOLVED'
                AND outcome IS NOT NULL AND resolution_decision_number IS NOT NULL
                AND resolution_summary IS NOT NULL AND resolved_by IS NOT NULL AND resolved_at IS NOT NULL
                AND resolver_name IS NOT NULL AND resolver_title IS NOT NULL)
            OR (complaint_status <> 'RESOLVED' AND outcome IS NULL)),
    -- Only a fine is amended to a lower amount; a revocation is upheld or annulled.
    CONSTRAINT CK_SanctionComplaints_Amended
        CHECK ((outcome IS NULL OR outcome <> 'AMENDED' OR (target_type = 'PENALTY' AND amended_amount IS NOT NULL AND amended_amount > 0))
           AND (amended_amount IS NULL OR outcome = 'AMENDED')),
    CONSTRAINT CK_SanctionComplaints_Withdrawn
        CHECK (complaint_status <> 'WITHDRAWN' OR withdrawn_at IS NOT NULL),
    CONSTRAINT FK_SanctionComplaints_Penalty
        FOREIGN KEY (penalty_id) REFERENCES Penalties(penalty_id),
    CONSTRAINT FK_SanctionComplaints_Revocation
        FOREIGN KEY (revocation_id) REFERENCES PermitRevocations(revocation_id),
    CONSTRAINT FK_SanctionComplaints_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_SanctionComplaints_FiledBy
        FOREIGN KEY (filed_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_SanctionComplaints_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_SanctionComplaints_AcceptedBy
        FOREIGN KEY (accepted_by, acceptor_role)
        REFERENCES UserAccounts(user_id, role_code),
    CONSTRAINT FK_SanctionComplaints_ResolvedBy
        FOREIGN KEY (resolved_by, resolver_role)
        REFERENCES UserAccounts(user_id, role_code)
);
-- One open complaint per decision. A NOT_ACCEPTED or WITHDRAWN one leaves room for another;
-- the code refuses a new one once a first complaint was RESOLVED (the next step is lần hai).
CREATE UNIQUE INDEX UQ_SanctionComplaints_OpenPerPenalty
    ON SanctionComplaints(penalty_id)
    WHERE penalty_id IS NOT NULL AND complaint_status IN ('SUBMITTED','ACCEPTED');
CREATE UNIQUE INDEX UQ_SanctionComplaints_OpenPerRevocation
    ON SanctionComplaints(revocation_id)
    WHERE revocation_id IS NOT NULL AND complaint_status IN ('SUBMITTED','ACCEPTED');
CREATE INDEX IX_SanctionComplaints_WardStatus ON SanctionComplaints(ward_unit_id, complaint_status);
CREATE INDEX IX_SanctionComplaints_Vendor ON SanctionComplaints(vendor_id, submitted_at);

-- A fine given back after its decision was annulled or lowered (by a complaint decision or by
-- the decider's own correction). The money is in the State budget, so the ward issues a Lệnh
-- hoàn trả to the State Treasury, which pays it back within 1 working day of receiving the order
-- (NĐ 347/2025). StreetBiz never touches the money: it keeps the household's account, the order's
-- number, the Treasury's reference and the household's acknowledgement.
--   AWAITING_ACCOUNT -> AWAITING_ORDER -> ORDER_SENT -> REFUNDED -> CONFIRMED | DISPUTED
--   DISPUTED -> REFUNDED (the ward records the Treasury's answer again)
-- late_amount is the late-payment money paid on the part refunded (Điều 78 khoản 3), returned with it.
CREATE TABLE PenaltyRefunds (
    refund_id               BIGINT IDENTITY(1,1)  PRIMARY KEY,
    penalty_id              BIGINT                NOT NULL,
    complaint_id            BIGINT                NULL,
    payment_transaction_id  BIGINT                NULL,
    vendor_id               BIGINT                NOT NULL,
    ward_unit_id            INT                   NOT NULL,
    ward_unit_type          AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    basis_decision_number   NVARCHAR(50)          NOT NULL,
    basis_decided_at        DATETIME2             NOT NULL,
    fine_amount             DECIMAL(18,0)         NOT NULL,
    late_amount             DECIMAL(18,0)         NOT NULL DEFAULT 0,
    refund_status           NVARCHAR(20)          NOT NULL DEFAULT 'AWAITING_ACCOUNT',
    account_holder          NVARCHAR(150)         NULL,
    account_number          NVARCHAR(50)          NULL,
    bank_name               NVARCHAR(150)         NULL,
    account_submitted_at    DATETIME2             NULL,
    order_due_on            DATE                  NULL,
    order_number            NVARCHAR(50)          NULL,
    order_issued_on         DATE                  NULL,
    order_recorded_by       BIGINT                NULL,
    order_recorder_role     AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    treasury_reference      NVARCHAR(100)         NULL,
    treasury_refunded_on    DATE                  NULL,
    treasury_recorded_by    BIGINT                NULL,
    treasury_recorder_role  AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    vendor_confirmed_at     DATETIME2             NULL,
    disputed_at             DATETIME2             NULL,
    dispute_note            NVARCHAR(500)         NULL,
    created_at              DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    last_reminded_on        DATE                  NULL,
    CONSTRAINT CK_PenaltyRefunds_Amounts
        CHECK (fine_amount > 0 AND late_amount >= 0),
    CONSTRAINT CK_PenaltyRefunds_Status
        CHECK (refund_status IN ('AWAITING_ACCOUNT','AWAITING_ORDER','ORDER_SENT','REFUNDED','CONFIRMED','DISPUTED')),
    CONSTRAINT CK_PenaltyRefunds_Account
        CHECK (refund_status = 'AWAITING_ACCOUNT'
            OR (account_holder IS NOT NULL AND account_number IS NOT NULL AND bank_name IS NOT NULL
                AND account_submitted_at IS NOT NULL AND order_due_on IS NOT NULL)),
    CONSTRAINT CK_PenaltyRefunds_Order
        CHECK (refund_status IN ('AWAITING_ACCOUNT','AWAITING_ORDER')
            OR (order_number IS NOT NULL AND order_issued_on IS NOT NULL AND order_recorded_by IS NOT NULL)),
    CONSTRAINT CK_PenaltyRefunds_Treasury
        CHECK (refund_status IN ('AWAITING_ACCOUNT','AWAITING_ORDER','ORDER_SENT')
            OR (treasury_reference IS NOT NULL AND treasury_refunded_on IS NOT NULL AND treasury_recorded_by IS NOT NULL)),
    CONSTRAINT CK_PenaltyRefunds_Confirmed
        CHECK (refund_status <> 'CONFIRMED' OR vendor_confirmed_at IS NOT NULL),
    CONSTRAINT CK_PenaltyRefunds_Disputed
        CHECK (refund_status <> 'DISPUTED' OR (disputed_at IS NOT NULL AND dispute_note IS NOT NULL)),
    CONSTRAINT FK_PenaltyRefunds_Penalty
        FOREIGN KEY (penalty_id) REFERENCES Penalties(penalty_id),
    CONSTRAINT FK_PenaltyRefunds_Complaint
        FOREIGN KEY (complaint_id) REFERENCES SanctionComplaints(complaint_id),
    CONSTRAINT FK_PenaltyRefunds_Payment
        FOREIGN KEY (payment_transaction_id) REFERENCES PaymentTransactions(transaction_id),
    CONSTRAINT FK_PenaltyRefunds_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_PenaltyRefunds_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_PenaltyRefunds_OrderRecordedBy
        FOREIGN KEY (order_recorded_by, order_recorder_role)
        REFERENCES UserAccounts(user_id, role_code),
    CONSTRAINT FK_PenaltyRefunds_TreasuryRecordedBy
        FOREIGN KEY (treasury_recorded_by, treasury_recorder_role)
        REFERENCES UserAccounts(user_id, role_code)
);
-- One refund in progress per fine (a disputed one is still in progress); a fine lowered and later
-- annulled gets a second one once the first is confirmed.
CREATE UNIQUE INDEX UQ_PenaltyRefunds_OpenPerPenalty
    ON PenaltyRefunds(penalty_id) WHERE refund_status <> 'CONFIRMED';
CREATE INDEX IX_PenaltyRefunds_WardStatus ON PenaltyRefunds(ward_unit_id, refund_status);
CREATE INDEX IX_PenaltyRefunds_Vendor ON PenaltyRefunds(vendor_id, created_at);


/* ============================================================
   6. PLATFORM ADMINISTRATION & SYSTEM (ADM, SYS)
   ============================================================ */

CREATE TABLE FoodCategories (
    category_id     INT IDENTITY(1,1)  PRIMARY KEY,
    category_name   NVARCHAR(100)      NOT NULL UNIQUE,
    -- High-risk categories: a dish here is sold only while an APPROVED, unexpired
    -- FoodSafetyApplications row covers it (derived in the application layer).
    requires_food_safety BIT          NOT NULL DEFAULT 0,
    created_by       BIGINT             NOT NULL,
    creator_role          AS CAST(N'PLATFORM_ADMIN' AS NVARCHAR(30)) PERSISTED,
    CONSTRAINT FK_FoodCategories_CreatedBy
        FOREIGN KEY (created_by, creator_role)
        REFERENCES UserAccounts(user_id, role_code)
);

CREATE TABLE Notifications (
    notification_id       BIGINT IDENTITY(1,1)  PRIMARY KEY,
    user_id                BIGINT                NOT NULL,
    notification_type     NVARCHAR(50)          NOT NULL,
    title                   NVARCHAR(200)         NOT NULL,
    body                    NVARCHAR(1000)        NOT NULL,
    related_entity_type    NVARCHAR(50)          NULL,
    related_entity_id      BIGINT                NULL,
    is_read                  BIT                   NOT NULL DEFAULT 0,
    sent_at                  DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_Notifications_User
        FOREIGN KEY (user_id) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_Notifications_User_Read ON Notifications(user_id, is_read);

-- BR-46: audit trail for registration/rental/fee/penalty/permit state changes
CREATE TABLE AuditLogs (
    audit_id         BIGINT IDENTITY(1,1)  PRIMARY KEY,
    actor_user_id    BIGINT                NOT NULL,
    action           NVARCHAR(100)         NOT NULL,
    entity_type      NVARCHAR(50)          NOT NULL,
    entity_id        BIGINT                NOT NULL,
    details          NVARCHAR(MAX)         NULL,
    before_json      NVARCHAR(MAX)         NULL,  -- Bước 10: the changed values before
    after_json       NVARCHAR(MAX)         NULL,  -- and after the change
    ip_address       NVARCHAR(45)          NULL,
    created_at        DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_AuditLogs_Actor
        FOREIGN KEY (actor_user_id) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_AuditLogs_Entity ON AuditLogs(entity_type, entity_id);
-- Bước 10: append-only. Rows written by the data-change interceptor carry the values before and
-- after (JSON, identification numbers masked) and the caller's IP.
GO
CREATE TRIGGER TR_AuditLogs_AppendOnly
ON AuditLogs
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51022, N'AuditLogs is append-only.', 1;
END;
GO

-- Bước 10 (Luật 91/2025/QH15, Nghị định 356/2025): every time an officer opens a CCCD photo, a
-- portrait or a full identification number, and every file the retention job deletes (actor
-- NULL, purpose RETENTION_PURGE).
CREATE TABLE PersonalDataAccessLogs (
    id               BIGINT IDENTITY(1,1) PRIMARY KEY,
    actor_id         BIGINT          NULL,
    registration_id  BIGINT          NULL,
    field_or_file    NVARCHAR(200)   NOT NULL,
    purpose          NVARCHAR(500)   NOT NULL,
    ip_address       NVARCHAR(45)    NULL,
    created_at       DATETIME2       NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_PersonalDataAccessLogs_Actor FOREIGN KEY (actor_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_PersonalDataAccessLogs_Registration FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id)
);
CREATE INDEX IX_PersonalDataAccessLogs_Registration ON PersonalDataAccessLogs(registration_id, created_at DESC);

-- Bước 10: consent to process personal data, per purpose, tied to the policy text's version.
-- Withdrawing ETHNICITY clears the stored value; withdrawing SELFIE deletes the portrait.
CREATE TABLE ConsentRecords (
    id                    BIGINT IDENTITY(1,1) PRIMARY KEY,
    account_id            BIGINT          NOT NULL,
    purpose               NVARCHAR(40)    NOT NULL,
    consent_text_version  NVARCHAR(20)    NOT NULL,
    granted_at            DATETIME2       NOT NULL DEFAULT SYSUTCDATETIME(),
    withdrawn_at          DATETIME2       NULL,
    CONSTRAINT CK_ConsentRecords_Purpose
        CHECK (purpose IN ('REGISTRATION_PROCESSING','ID_IMAGE_STORAGE','ETHNICITY','SELFIE')),
    CONSTRAINT FK_ConsentRecords_Account FOREIGN KEY (account_id) REFERENCES UserAccounts(user_id)
);
CREATE UNIQUE INDEX UX_ConsentRecords_Active ON ConsentRecords(account_id, purpose) WHERE withdrawn_at IS NULL;

-- BR-41/BR-42: every AI Core Extension / AI Marketplace suggestion is logged
-- and labelled; acceptance/override is recorded but never auto-applied.
-- ai_output holds a {"inputKey","output"} envelope (see AiAssistanceLogs.cs): inputKey
-- is a hash of whatever the suggestion was computed from, so the same log row also
-- serves as the cache that stops a page reload from re-billing the AI provider.
CREATE TABLE AIAssistanceLogs (
    ai_log_id      BIGINT IDENTITY(1,1)  PRIMARY KEY,
    feature_code   NVARCHAR(20)          NOT NULL,  -- e.g. AIC-01, AIB-01, AIP-02
    entity_type    NVARCHAR(50)          NOT NULL,
    entity_id      BIGINT                NOT NULL,
    ai_output      NVARCHAR(MAX)         NOT NULL,
    confidence     DECIMAL(5,2)          NULL,
    reviewed_by    BIGINT                NULL,
    accepted       BIT                   NULL,
    reviewed_at    DATETIME2             NULL,
    created_at      DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT FK_AIAssistanceLogs_Reviewer
        FOREIGN KEY (reviewed_by) REFERENCES UserAccounts(user_id),
    -- all three review columns are filled together or not at all
    CONSTRAINT CK_AIAssistanceLogs_ReviewCoherent
        CHECK ((reviewed_by IS NULL AND accepted IS NULL AND reviewed_at IS NULL)
            OR (reviewed_by IS NOT NULL AND accepted IS NOT NULL AND reviewed_at IS NOT NULL)),
    -- a shape check, not a fixed list: new AIC/AIB/AIP feature codes need no DDL change
    CONSTRAINT CK_AIAssistanceLogs_FeatureCode
        CHECK (feature_code LIKE 'AI[A-Z]-[0-9][0-9]'),
    CONSTRAINT CK_AIAssistanceLogs_Confidence
        CHECK (confidence IS NULL OR confidence BETWEEN 0 AND 100)
);
CREATE INDEX IX_AIAssistanceLogs_Entity ON AIAssistanceLogs(entity_type, entity_id, created_at);

-- ADM-07, and the download side of WARD-14 / WARD-15 / ADM-06. An export is
-- generated in the background and collected later, so the request needs a row
-- of its own to hold the status and the resulting file.
CREATE TABLE ReportExports (
    export_id        BIGINT IDENTITY(1,1)  PRIMARY KEY,
    requested_by     BIGINT                NOT NULL,
    report_type      NVARCHAR(50)          NOT NULL,
    parameters       NVARCHAR(MAX)         NULL,  -- JSON: date range, ward, filters
    export_status    NVARCHAR(20)          NOT NULL DEFAULT 'PENDING',
    file_url         NVARCHAR(500)         NULL,
    failure_reason   NVARCHAR(500)         NULL,
    requested_at     DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    completed_at     DATETIME2             NULL,
    CONSTRAINT CK_ReportExports_Status
        CHECK (export_status IN ('PENDING','READY','FAILED')),
    CONSTRAINT CK_ReportExports_ReadyHasFile
        CHECK (export_status <> 'READY' OR file_url IS NOT NULL),
    CONSTRAINT FK_ReportExports_RequestedBy
        FOREIGN KEY (requested_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_ReportExports_Requester ON ReportExports(requested_by, requested_at);


/* ============================================================
   7. PHASE 2 — MARKETPLACE (gated by REG + SIDE, BR-48)
   ============================================================ */

-- BR-48 marketplace gate: an APPROVED registration plus an ACTIVE rental
-- contract. This applies to both vendor types. An itinerant vendor is not a
-- vendor without a slot - SIDE-03B has them apply for open slots from the map
-- and Actor 4 lets them hold several at once. The difference between the two
-- types is only how they reach a slot: FIXED_STOREFRONT applies for the slot
-- adjacent to its declared address (AUTO_ADJACENT), ITINERANT picks any open
-- slot (MANUAL_SELECTED).
--
-- One storefront per contract, because a pickup-only order needs a single
-- unambiguous place to collect from. A household renting several slots trades at
-- each of them under its one registration (BR-06, Bước 2): a registration may have
-- several storefronts, one per rented slot.
CREATE TABLE Storefronts (
    storefront_id         BIGINT IDENTITY(1,1)  PRIMARY KEY,
    registration_id       BIGINT                NOT NULL,
    contract_id           BIGINT                NOT NULL,
    storefront_name       NVARCHAR(180)         NOT NULL,
    description           NVARCHAR(1000)        NULL,
    image_url             NVARCHAR(500)         NULL,
    availability_status   NVARCHAR(20)          NOT NULL DEFAULT 'CLOSED',
    created_at            DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at            DATETIME2             NULL,
    CONSTRAINT CK_Storefronts_Availability
        CHECK (availability_status IN ('OPEN','PAUSED','CLOSED')),
    -- one rented slot cannot host two storefronts
    CONSTRAINT UQ_Storefronts_Contract
        UNIQUE (contract_id),
    CONSTRAINT FK_Storefronts_Registration
        FOREIGN KEY (registration_id) REFERENCES BusinessRegistrations(registration_id),
    CONSTRAINT FK_Storefronts_Contract
        FOREIGN KEY (contract_id) REFERENCES RentalContracts(contract_id)
);
CREATE INDEX IX_Storefronts_Registration ON Storefronts(registration_id);
GO
CREATE TRIGGER TR_Storefronts_Phase2Gate
ON Storefronts
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM inserted i
        JOIN BusinessRegistrations r ON r.registration_id = i.registration_id
        WHERE r.registration_status <> 'APPROVED'
    )
    BEGIN
        RAISERROR (N'Storefront requires an APPROVED business registration.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    IF EXISTS (
        SELECT 1
        FROM inserted i
        JOIN RentalContracts c ON c.contract_id = i.contract_id
        WHERE c.contract_status <> 'ACTIVE'
    )
    BEGIN
        RAISERROR (N'Storefront requires an ACTIVE rental contract.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END

    -- the contract and the storefront must belong to the same vendor
    IF EXISTS (
        SELECT 1
        FROM inserted i
        JOIN BusinessRegistrations r ON r.registration_id = i.registration_id
        JOIN RentalContracts c       ON c.contract_id     = i.contract_id
        WHERE c.vendor_id <> r.vendor_id
    )
    BEGIN
        RAISERROR (N'Storefront contract belongs to a different vendor.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

CREATE TABLE StorefrontBusinessHours (
    hour_id         BIGINT IDENTITY(1,1)  PRIMARY KEY,
    storefront_id   BIGINT                NOT NULL,
    day_of_week     SMALLINT              NOT NULL,
    opens_at        TIME                  NOT NULL,
    closes_at       TIME                  NOT NULL,
    CONSTRAINT CK_StorefrontBusinessHours_Day
        CHECK (day_of_week BETWEEN 1 AND 7),
    CONSTRAINT CK_StorefrontBusinessHours_TimeOrder
        CHECK (opens_at < closes_at),
    CONSTRAINT FK_StorefrontBusinessHours_Storefront
        FOREIGN KEY (storefront_id) REFERENCES Storefronts(storefront_id)
);
CREATE INDEX IX_StorefrontBusinessHours_Storefront ON StorefrontBusinessHours(storefront_id);

-- The menu is also the stall's price board (BUY-06). Luật Giá 2023 Điều 29 ties a posted price
-- to its unit of sale ("ổ", "ly", "kg"), so price_unit is mandatory. A dish is on the price board
-- while it is AVAILABLE or SOLD_OUT; HIDDEN and ARCHIVED take it off. This is a legal duty, not a
-- marketplace feature: the public board shows even while the storefront is PAUSED or CLOSED.
CREATE TABLE MenuItems (
    menu_item_id         BIGINT IDENTITY(1,1)  PRIMARY KEY,
    storefront_id         BIGINT                NOT NULL,
    category_id           INT                   NOT NULL,
    item_name             NVARCHAR(180)         NOT NULL,
    item_name_en          NVARCHAR(180)         NULL,  -- optional, typed by the vendor (D8)
    description            NVARCHAR(500)         NULL,
    image_url               NVARCHAR(500)         NULL,
    unit_price             DECIMAL(18,0)         NOT NULL,
    price_unit             NVARCHAR(30)          NOT NULL DEFAULT N'phần',
    availability_status    NVARCHAR(20)          NOT NULL DEFAULT 'AVAILABLE',
    created_at               DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at               DATETIME2             NULL,
    CONSTRAINT CK_MenuItems_Price
        CHECK (unit_price >= 0),
    CONSTRAINT CK_MenuItems_PriceUnit
        CHECK (LEN(LTRIM(price_unit)) > 0),
    CONSTRAINT CK_MenuItems_Availability
        CHECK (availability_status IN ('AVAILABLE','SOLD_OUT','HIDDEN','ARCHIVED')),
    CONSTRAINT FK_MenuItems_Storefront
        FOREIGN KEY (storefront_id) REFERENCES Storefronts(storefront_id),
    CONSTRAINT FK_MenuItems_Category
        FOREIGN KEY (category_id) REFERENCES FoodCategories(category_id)
);
CREATE INDEX IX_MenuItems_Storefront ON MenuItems(storefront_id);
CREATE INDEX IX_MenuItems_Category ON MenuItems(category_id);

-- BUY-06 / BUY-07: every change to what a dish's posted price says -- created, renamed, repriced,
-- unit changed, taken off or put back on the board -- appends one row that snapshots the whole
-- dish, written in the same transaction as the change, by whoever made it (the vendor, or a
-- moderator hiding/restoring the dish). A customer's overcharge complaint is judged against the
-- row in force at purchased_at, so a later price change cannot rewrite the evidence: the trigger
-- below refuses UPDATE and DELETE. The storefront's "bản số N" is its count of rows here, which
-- only ever grows and says nothing about the prices themselves. storefront_id is copied from the
-- dish (it never changes) so a board's history is one index seek.
CREATE TABLE MenuItemPriceHistory (
    price_history_id   BIGINT IDENTITY(1,1)  PRIMARY KEY,
    menu_item_id       BIGINT                NOT NULL,
    storefront_id      BIGINT                NOT NULL,
    item_name          NVARCHAR(180)         NOT NULL,
    item_name_en       NVARCHAR(180)         NULL,
    price_unit         NVARCHAR(30)          NOT NULL,
    unit_price         DECIMAL(18,0)         NOT NULL,
    is_listed          BIT                   NOT NULL,
    change_kind        NVARCHAR(20)          NOT NULL,
    changed_by         BIGINT                NOT NULL,
    changed_at         DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_MenuItemPriceHistory_Price
        CHECK (unit_price >= 0),
    CONSTRAINT CK_MenuItemPriceHistory_ChangeKind
        CHECK (change_kind IN ('CREATED','UPDATED','ARCHIVED','RESTORED')),
    CONSTRAINT FK_MenuItemPriceHistory_MenuItem
        FOREIGN KEY (menu_item_id) REFERENCES MenuItems(menu_item_id),
    CONSTRAINT FK_MenuItemPriceHistory_Storefront
        FOREIGN KEY (storefront_id) REFERENCES Storefronts(storefront_id),
    CONSTRAINT FK_MenuItemPriceHistory_ChangedBy
        FOREIGN KEY (changed_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_MenuItemPriceHistory_Item       ON MenuItemPriceHistory(menu_item_id, changed_at);
CREATE INDEX IX_MenuItemPriceHistory_Storefront ON MenuItemPriceHistory(storefront_id, changed_at);
GO
CREATE TRIGGER TR_MenuItemPriceHistory_AppendOnly
ON MenuItemPriceHistory
INSTEAD OF UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    THROW 51010, N'MenuItemPriceHistory is append-only: a posted price, once recorded, is never rewritten or removed.', 1;
END;
GO

-- Food-safety (ATTP) certificate for some dishes of one storefront. Workflow:
--   SUBMITTED -> (ward) MORE_INFORMATION_REQUIRED -> SUBMITTED again
--   SUBMITTED -> (ward) REJECTED | FORWARDED to the department (Chi cuc ATTP, outside the system)
--   FORWARDED -> (ward records the department's result) APPROVED | REJECTED
--   SUBMITTED -> (vendor) WITHDRAWN
-- The ward is the storefront registration's ward (no copy kept here). Reviewer columns
-- must be WARD_AUTHORITY accounts; checked in the application layer. Expiry is not a
-- status: an APPROVED row with expires_on < today simply stops covering its dishes.
CREATE TABLE FoodSafetyApplications (
    application_id        BIGINT IDENTITY(1,1)  PRIMARY KEY,
    storefront_id         BIGINT                NOT NULL,
    vendor_id             BIGINT                NOT NULL,
    application_status    NVARCHAR(30)          NOT NULL DEFAULT 'SUBMITTED',
    vendor_note           NVARCHAR(500)         NULL,
    reviewed_by           BIGINT                NULL,
    review_reason         NVARCHAR(500)         NULL,
    reviewed_at           DATETIME2             NULL,
    forwarded_at          DATETIME2             NULL,
    department_name       NVARCHAR(200)         NULL,
    certificate_number    NVARCHAR(60)          NULL,
    issued_on             DATE                  NULL,
    expires_on            DATE                  NULL,
    result_reason         NVARCHAR(500)         NULL,
    result_recorded_by    BIGINT                NULL,
    result_recorded_at    DATETIME2             NULL,
    submitted_at          DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    created_at            DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at            DATETIME2             NULL,
    CONSTRAINT CK_FoodSafetyApplications_Status
        CHECK (application_status IN
            ('SUBMITTED','MORE_INFORMATION_REQUIRED','FORWARDED','APPROVED','REJECTED','WITHDRAWN')),
    CONSTRAINT CK_FoodSafetyApplications_ApprovedHasCertificate
        CHECK (application_status <> 'APPROVED' OR
            (certificate_number IS NOT NULL AND issued_on IS NOT NULL AND expires_on IS NOT NULL)),
    CONSTRAINT CK_FoodSafetyApplications_Validity
        CHECK (expires_on IS NULL OR issued_on IS NULL OR expires_on > issued_on),
    CONSTRAINT FK_FoodSafetyApplications_Storefront
        FOREIGN KEY (storefront_id) REFERENCES Storefronts(storefront_id),
    CONSTRAINT FK_FoodSafetyApplications_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_FoodSafetyApplications_ReviewedBy
        FOREIGN KEY (reviewed_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_FoodSafetyApplications_ResultRecordedBy
        FOREIGN KEY (result_recorded_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_FoodSafetyApplications_Storefront ON FoodSafetyApplications(storefront_id);
CREATE INDEX IX_FoodSafetyApplications_Status ON FoodSafetyApplications(application_status);

-- The dishes one application covers.
CREATE TABLE FoodSafetyApplicationItems (
    application_id  BIGINT  NOT NULL,
    menu_item_id    BIGINT  NOT NULL,
    CONSTRAINT PK_FoodSafetyApplicationItems PRIMARY KEY (application_id, menu_item_id),
    CONSTRAINT FK_FoodSafetyApplicationItems_Application
        FOREIGN KEY (application_id) REFERENCES FoodSafetyApplications(application_id) ON DELETE CASCADE,
    CONSTRAINT FK_FoodSafetyApplicationItems_MenuItem
        FOREIGN KEY (menu_item_id) REFERENCES MenuItems(menu_item_id)
);
CREATE INDEX IX_FoodSafetyApplicationItems_MenuItem ON FoodSafetyApplicationItems(menu_item_id);

-- Private evidence files (same /api/uploads/evidence channel as REG-02). Dossier per Điều 36
-- NĐ 15/2018/NĐ-CP (sửa bởi NĐ 155/2018): APPLICATION_FORM, BUSINESS_REGISTRATION,
-- PREMISES_DESCRIPTION, HEALTH_CHECK and TRAINING are required (FoodSafetyEvidenceTypes.Required).
CREATE TABLE FoodSafetyEvidence (
    evidence_id      BIGINT IDENTITY(1,1)  PRIMARY KEY,
    application_id   BIGINT                NOT NULL,
    evidence_type    NVARCHAR(30)          NOT NULL,
    file_url         NVARCHAR(500)         NOT NULL,
    uploaded_at      DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_FoodSafetyEvidence_Type
        CHECK (evidence_type IN ('APPLICATION_FORM','BUSINESS_REGISTRATION','PREMISES_DESCRIPTION',
                                 'HEALTH_CHECK','TRAINING','PREMISES_PHOTO','CERTIFICATE','OTHER')),
    CONSTRAINT FK_FoodSafetyEvidence_Application
        FOREIGN KEY (application_id) REFERENCES FoodSafetyApplications(application_id) ON DELETE CASCADE
);
CREATE INDEX IX_FoodSafetyEvidence_Application ON FoodSafetyEvidence(application_id);

-- BR-52: a cart holds items from exactly one storefront (enforced by storefront_id here)
CREATE TABLE ShoppingCarts (
    cart_id             BIGINT IDENTITY(1,1)  PRIMARY KEY,
    customer_user_id    BIGINT                NOT NULL,
    storefront_id        BIGINT                NOT NULL,
    cart_status           NVARCHAR(20)          NOT NULL DEFAULT 'ACTIVE',
    created_at              DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_ShoppingCarts_Status
        CHECK (cart_status IN ('ACTIVE','CHECKED_OUT','ABANDONED')),
    CONSTRAINT FK_ShoppingCarts_Customer
        FOREIGN KEY (customer_user_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_ShoppingCarts_Storefront
        FOREIGN KEY (storefront_id) REFERENCES Storefronts(storefront_id)
);
-- At most one ACTIVE cart per customer per storefront:
CREATE UNIQUE INDEX UQ_ShoppingCarts_ActivePerStorefront
    ON ShoppingCarts(customer_user_id, storefront_id)
    WHERE cart_status = 'ACTIVE';

CREATE TABLE ShoppingCartItems (
    cart_item_id     BIGINT IDENTITY(1,1)  PRIMARY KEY,
    cart_id          BIGINT                NOT NULL,
    menu_item_id     BIGINT                NOT NULL,
    quantity         INT                   NOT NULL,
    note             NVARCHAR(300)         NULL,
    CONSTRAINT CK_ShoppingCartItems_Quantity
        CHECK (quantity >= 1),
    CONSTRAINT FK_ShoppingCartItems_Cart
        FOREIGN KEY (cart_id) REFERENCES ShoppingCarts(cart_id),
    CONSTRAINT FK_ShoppingCartItems_MenuItem
        FOREIGN KEY (menu_item_id) REFERENCES MenuItems(menu_item_id)
);
CREATE INDEX IX_ShoppingCartItems_Cart ON ShoppingCartItems(cart_id);

-- ORD-01: pickup-only lifecycle. An order is created as PENDING_PAYMENT and
-- only becomes PLACED once a payment succeeds (BR-54) — PaymentTransactions
-- references order_id, so the order necessarily exists before the payment does.
CREATE TABLE Orders (
    order_id                BIGINT IDENTITY(1,1)  PRIMARY KEY,
    order_code               NVARCHAR(30)          NOT NULL UNIQUE,
    customer_user_id         BIGINT                NOT NULL,
    storefront_id             BIGINT                NOT NULL,
    order_status               NVARCHAR(20)          NOT NULL DEFAULT 'PENDING_PAYMENT',
    subtotal_amount           DECIMAL(18,0)         NOT NULL,
    total_amount               DECIMAL(18,0)         NOT NULL,
    rejection_reason          NVARCHAR(500)         NULL,
    placed_at                   DATETIME2             NULL,
    completed_at                 DATETIME2             NULL,
    created_at                   DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    -- The pickup address as it read when the order was placed; a later address change on
    -- the registration must not rewrite it.
    storefront_address_snapshot  NVARCHAR(500)         NULL,
    CONSTRAINT CK_Orders_Status
        CHECK (order_status IN
            ('PENDING_PAYMENT','PLACED','ACCEPTED','REJECTED','PREPARING','READY_FOR_PICKUP','COMPLETED','CANCELLED')),
    CONSTRAINT FK_Orders_Customer
        FOREIGN KEY (customer_user_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_Orders_Storefront
        FOREIGN KEY (storefront_id) REFERENCES Storefronts(storefront_id)
);
CREATE INDEX IX_Orders_Customer ON Orders(customer_user_id);
CREATE INDEX IX_Orders_Storefront ON Orders(storefront_id);

CREATE TABLE OrderItems (
    order_item_id           BIGINT IDENTITY(1,1)  PRIMARY KEY,
    order_id                 BIGINT                NOT NULL,
    menu_item_id              BIGINT                NOT NULL,
    item_name_snapshot        NVARCHAR(180)         NOT NULL,
    unit_price_snapshot       DECIMAL(18,0)         NOT NULL,
    quantity                   INT                   NOT NULL,
    note                        NVARCHAR(300)         NULL,
    CONSTRAINT CK_OrderItems_Quantity
        CHECK (quantity >= 1),
    CONSTRAINT FK_OrderItems_Order
        FOREIGN KEY (order_id) REFERENCES Orders(order_id),
    CONSTRAINT FK_OrderItems_MenuItem
        FOREIGN KEY (menu_item_id) REFERENCES MenuItems(menu_item_id)
);
CREATE INDEX IX_OrderItems_Order ON OrderItems(order_id);

-- ORD-02. order_status holds only where the order is now; the tracking screen
-- has to show when it was accepted, when it started being prepared and when it
-- became ready. AuditLogs is the ward-side compliance trail and is not what a
-- customer-facing timeline should read from.
CREATE TABLE OrderStatusHistory (
    history_id     BIGINT IDENTITY(1,1)  PRIMARY KEY,
    order_id       BIGINT                NOT NULL,
    from_status    NVARCHAR(20)          NULL,  -- NULL on the first row
    to_status      NVARCHAR(20)          NOT NULL,
    changed_by     BIGINT                NULL,  -- NULL = system, e.g. a payment callback
    note           NVARCHAR(500)         NULL,
    changed_at     DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_OrderStatusHistory_ToStatus
        CHECK (to_status IN
            ('PENDING_PAYMENT','PLACED','ACCEPTED','REJECTED','PREPARING','READY_FOR_PICKUP','COMPLETED','CANCELLED')),
    CONSTRAINT FK_OrderStatusHistory_Order
        FOREIGN KEY (order_id) REFERENCES Orders(order_id),
    CONSTRAINT FK_OrderStatusHistory_ChangedBy
        FOREIGN KEY (changed_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_OrderStatusHistory_Order ON OrderStatusHistory(order_id, changed_at);

-- REV-01/02: review only after COMPLETED (BR-56), one review per order.
CREATE TABLE Reviews (
    review_id            BIGINT IDENTITY(1,1)  PRIMARY KEY,
    order_id              BIGINT                NOT NULL UNIQUE,
    customer_user_id      BIGINT                NOT NULL,
    rating                 SMALLINT              NOT NULL,
    review_text            NVARCHAR(1000)        NULL,
    created_at               DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    edited_at                DATETIME2             NULL,
    CONSTRAINT CK_Reviews_Rating
        CHECK (rating BETWEEN 1 AND 5),
    CONSTRAINT FK_Reviews_Order
        FOREIGN KEY (order_id) REFERENCES Orders(order_id),
    CONSTRAINT FK_Reviews_Customer
        FOREIGN KEY (customer_user_id) REFERENCES UserAccounts(user_id)
);

-- REV-04
CREATE TABLE Complaints (
    complaint_id                BIGINT IDENTITY(1,1)  PRIMARY KEY,
    order_id                     BIGINT                NOT NULL,
    customer_user_id             BIGINT                NOT NULL,
    complaint_type                NVARCHAR(20)          NOT NULL,
    description                    NVARCHAR(1000)        NOT NULL,
    requested_refund_amount      DECIMAL(18,0)         NULL,
    status                         NVARCHAR(20)          NOT NULL DEFAULT 'OPEN',
    resolved_by                    BIGINT                NULL,
    resolver_role         AS CAST(N'PLATFORM_ADMIN' AS NVARCHAR(30)) PERSISTED,
    resolution_notes               NVARCHAR(1000)        NULL,
    created_at                      DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    resolved_at                     DATETIME2             NULL,
    CONSTRAINT CK_Complaints_Type
        CHECK (complaint_type IN ('COMPLAINT','REFUND_REQUEST')),
    CONSTRAINT CK_Complaints_Status
        CHECK (status IN ('OPEN','UNDER_REVIEW','RESOLVED','REJECTED')),
    CONSTRAINT FK_Complaints_Order
        FOREIGN KEY (order_id) REFERENCES Orders(order_id),
    CONSTRAINT FK_Complaints_Customer
        FOREIGN KEY (customer_user_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_Complaints_ResolvedBy
        FOREIGN KEY (resolved_by, resolver_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_Complaints_Order ON Complaints(order_id);

-- PAY-04. The marketplace takes money up front and hands goods over at the
-- stall, so every REJECTED order (SORD-01) and every CANCELLED paid order
-- (ORD-03) owes the customer their money back, plus whatever ADM-05 awards on
-- a complaint. Complaints.requested_refund_amount records the asking; this
-- table records the paying.
--
-- A refund is a separate movement, not a status on PaymentTransactions: the
-- money did come in, that row stays true, and the provider issues a distinct
-- reference for the return that has to be stored somewhere.
CREATE TABLE RefundTransactions (
    refund_id                   BIGINT IDENTITY(1,1)  PRIMARY KEY,
    order_id                    BIGINT                NOT NULL,
    payment_transaction_id      BIGINT                NOT NULL,
    complaint_id                BIGINT                NULL,  -- NULL = automatic on reject/cancel
    idempotency_key             NVARCHAR(100)         NOT NULL UNIQUE,
    amount                      DECIMAL(18,0)         NOT NULL,
    refund_reason               NVARCHAR(30)          NOT NULL,
    provider                    NVARCHAR(30)          NOT NULL,
    provider_refund_reference   NVARCHAR(100)         NULL,
    refund_status               NVARCHAR(20)          NOT NULL DEFAULT 'PENDING',
    requested_at                DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    completed_at                DATETIME2             NULL,
    -- A payOS order was paid straight into the household's account, so the household refunds it
    -- by hand: who recorded the refund, and the proof of the transfer (an evidence file URL).
    refunded_by                 BIGINT                NULL,
    proof_url                   NVARCHAR(500)         NULL,
    -- The customer's answer: money received, or "not received" (the refund reopens as PENDING).
    customer_confirmed_at       DATETIME2             NULL,
    disputed_at                 DATETIME2             NULL,
    dispute_note                NVARCHAR(500)         NULL,
    CONSTRAINT CK_RefundTransactions_DisputeNote
        CHECK (disputed_at IS NULL OR dispute_note IS NOT NULL),
    CONSTRAINT FK_RefundTransactions_RefundedBy
        FOREIGN KEY (refunded_by) REFERENCES UserAccounts(user_id),
    CONSTRAINT CK_RefundTransactions_Reason
        CHECK (refund_reason IN ('ORDER_REJECTED','ORDER_CANCELLED','COMPLAINT_RESOLVED')),
    CONSTRAINT CK_RefundTransactions_Provider
        -- PAYOS refunds are bank transfers made by hand by the household that was paid, and
        -- recorded here.
        CHECK (provider IN ('MOMO','ZALOPAY','PAYOS')),
    CONSTRAINT CK_RefundTransactions_Status
        CHECK (refund_status IN ('PENDING','SUCCESS','FAILED')),
    CONSTRAINT CK_RefundTransactions_AmountPositive
        CHECK (amount > 0),
    CONSTRAINT CK_RefundTransactions_SuccessIsComplete
        CHECK (refund_status <> 'SUCCESS'
               OR (completed_at IS NOT NULL AND provider_refund_reference IS NOT NULL)),
    -- a refund raised from a complaint must say which one
    CONSTRAINT CK_RefundTransactions_ComplaintReason
        CHECK ((refund_reason = 'COMPLAINT_RESOLVED' AND complaint_id IS NOT NULL)
            OR (refund_reason <> 'COMPLAINT_RESOLVED' AND complaint_id IS NULL)),
    CONSTRAINT FK_RefundTransactions_Order
        FOREIGN KEY (order_id) REFERENCES Orders(order_id),
    CONSTRAINT FK_RefundTransactions_Payment
        FOREIGN KEY (payment_transaction_id) REFERENCES PaymentTransactions(transaction_id),
    CONSTRAINT FK_RefundTransactions_Complaint
        FOREIGN KEY (complaint_id) REFERENCES Complaints(complaint_id)
);
CREATE INDEX IX_RefundTransactions_Order ON RefundTransactions(order_id);
-- TR_RefundTransactions_NotMoreThanPaid sums refunds of one payment under
-- UPDLOCK/HOLDLOCK; the index keeps that lock to the one payment.
CREATE INDEX IX_RefundTransactions_Payment ON RefundTransactions(payment_transaction_id, refund_status) INCLUDE (amount);
GO
-- Refunding more than was taken would be a hole straight through the ledger,
-- and partial refunds are legitimate (ADM-05 can award part of an order), so
-- the cap is on the running total rather than on any single row.
CREATE TRIGGER TR_RefundTransactions_NotMoreThanPaid
ON RefundTransactions
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1
        FROM (SELECT DISTINCT payment_transaction_id FROM inserted) i
        JOIN PaymentTransactions p ON p.transaction_id = i.payment_transaction_id
        CROSS APPLY (
            SELECT SUM(r.amount) AS refunded
            -- same reason as TR_RentalContracts_NoOverlap: a running-total cap
            -- is a write-skew invariant and needs the range locked, or two
            -- concurrent refunds both pass and together overdraw the payment
            FROM RefundTransactions r WITH (UPDLOCK, HOLDLOCK)
            WHERE r.payment_transaction_id = i.payment_transaction_id
              AND r.refund_status IN ('PENDING','SUCCESS')
        ) t
        WHERE t.refunded > p.amount
    )
    BEGIN
        RAISERROR (N'Total refunds would exceed the amount actually paid.', 16, 1);
        ROLLBACK TRANSACTION;
        RETURN;
    END
END;
GO

-- CHAT-01/02: direct messages between one customer and one storefront's seller.
--
-- The thread is keyed on (storefront, customer) rather than on an order: buyers
-- ask whether a dish is still available before they order anything, so a thread
-- has to exist with no order and outlive every order that follows it. A vendor
-- can run several storefronts, and a buyer talking to two of them is holding two
-- separate conversations, which is why this hangs off Storefronts and not Vendors.
CREATE TABLE ChatConversations (
    conversation_id        BIGINT IDENTITY(1,1)  PRIMARY KEY,
    storefront_id          BIGINT                NOT NULL,
    customer_user_id       BIGINT                NOT NULL,
    created_at             DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    -- Denormalised from ChatMessages so both inboxes can be ordered without
    -- touching the message table; NULL until the first message is sent.
    last_message_at        DATETIME2             NULL,
    CONSTRAINT UQ_ChatConversations_OnePerPair
        UNIQUE (storefront_id, customer_user_id),
    CONSTRAINT FK_ChatConversations_Storefront
        FOREIGN KEY (storefront_id) REFERENCES Storefronts(storefront_id),
    CONSTRAINT FK_ChatConversations_Customer
        FOREIGN KEY (customer_user_id) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_ChatConversations_Customer
    ON ChatConversations(customer_user_id, last_message_at DESC);
CREATE INDEX IX_ChatConversations_Storefront
    ON ChatConversations(storefront_id, last_message_at DESC);

CREATE TABLE ChatMessages (
    message_id             BIGINT IDENTITY(1,1)  PRIMARY KEY,
    conversation_id        BIGINT                NOT NULL,
    sender_user_id         BIGINT                NOT NULL,
    body                   NVARCHAR(2000)        NOT NULL,
    sent_at                DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    -- A thread has exactly two participants, so every message has exactly one
    -- recipient and one timestamp is enough to drive unread counts for both
    -- sides: unread = messages the other party sent that still have NULL here.
    read_at                DATETIME2             NULL,
    CONSTRAINT CK_ChatMessages_BodyNotBlank
        CHECK (LEN(LTRIM(RTRIM(body))) > 0),
    CONSTRAINT FK_ChatMessages_Conversation
        FOREIGN KEY (conversation_id) REFERENCES ChatConversations(conversation_id),
    CONSTRAINT FK_ChatMessages_Sender
        FOREIGN KEY (sender_user_id) REFERENCES UserAccounts(user_id)
);
-- Keyed on message_id, not sent_at: identity order is insertion order, and it is
-- what both reading a page and paging backwards (WHERE message_id < @before)
-- order by, so this index answers them without a sort.
CREATE INDEX IX_ChatMessages_Thread ON ChatMessages(conversation_id, message_id);
CREATE INDEX IX_ChatMessages_Unread
    ON ChatMessages(conversation_id, read_at) INCLUDE (sender_user_id);

-- REV-03 / ADM-03/04: content moderation queue for Phase 2 marketplace content
CREATE TABLE ReportedContent (
    content_report_id     BIGINT IDENTITY(1,1)  PRIMARY KEY,
    content_type           NVARCHAR(20)          NOT NULL,
    content_id              BIGINT                NOT NULL,
    reporter_user_id       BIGINT                NOT NULL,
    reason                   NVARCHAR(500)         NOT NULL,
    status                    NVARCHAR(20)          NOT NULL DEFAULT 'PENDING',
    reviewed_by               BIGINT                NULL,
    reviewer_role         AS CAST(N'PLATFORM_ADMIN' AS NVARCHAR(30)) PERSISTED,
    reviewed_at                 DATETIME2             NULL,
    created_at                   DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_ReportedContent_Type
        CHECK (content_type IN ('STOREFRONT','MENU_ITEM','REVIEW')),
    CONSTRAINT CK_ReportedContent_Status
        CHECK (status IN ('PENDING','HIDDEN','DISMISSED')),
    CONSTRAINT FK_ReportedContent_Reporter
        FOREIGN KEY (reporter_user_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT FK_ReportedContent_Reviewer
        FOREIGN KEY (reviewed_by, reviewer_role)
        REFERENCES UserAccounts(user_id, role_code)
);


/* ============================================================
   8. DEFERRED FOREIGN KEYS (forward references)
   ============================================================ */

ALTER TABLE PaymentTransactions
    ADD CONSTRAINT FK_PaymentTransactions_Order
    FOREIGN KEY (order_id) REFERENCES Orders(order_id);

-- Bước 4: the payOS payment that paid a registration's fee.
ALTER TABLE BusinessRegistrations
    ADD CONSTRAINT FK_BusinessRegistrations_FeePayment
    FOREIGN KEY (fee_payment_id) REFERENCES PaymentTransactions(transaction_id);

-- VendorReports (section 4) points at the dish and the price row an overcharge complaint names.
ALTER TABLE VendorReports
    ADD CONSTRAINT FK_VendorReports_MenuItem
    FOREIGN KEY (menu_item_id) REFERENCES MenuItems(menu_item_id);

ALTER TABLE VendorReports
    ADD CONSTRAINT FK_VendorReports_PriceHistory
    FOREIGN KEY (price_history_id) REFERENCES MenuItemPriceHistory(price_history_id);


/* ============================================================
   9. VIEWS
   ============================================================ */
GO
-- WARD-11 and BUY-02 ask one question: is the QR in front of me good right now?
--
-- DigitalPermits.permit_status alone cannot answer it. It records what the ward
-- did to the permit (WARD-13) and knows nothing about the contract underneath,
-- so a vendor who returned their slot kept a permit still reading ACTIVE and the
-- QR still scanned as valid.
--
-- The fix is not to copy contract_status into the permit and keep two truths in
-- step. Validity is derived from both, plus today's date, so it is computed here
-- and there is nothing left to synchronise, nothing for a service to forget, and
-- no trigger writing to a table the caller did not ask to touch.
--
-- Order matters: revocation beats suspension, suspension beats a date check.
-- WARD-11 and BUY-02 must read effective_status from this view, never
-- DigitalPermits.permit_status.
CREATE VIEW vw_PermitValidity AS
SELECT
    p.permit_id,
    p.contract_id,
    p.qr_payload,
    c.slot_id,
    c.vendor_id,
    c.start_date,
    c.end_date,
    p.permit_status,
    c.contract_status,
    CASE
        WHEN p.permit_status   = 'REVOKED'                    THEN 'REVOKED'
        WHEN c.contract_status IN ('CANCELLED','REVOKED')      THEN 'REVOKED'
        WHEN p.permit_status   = 'SUSPENDED'                   THEN 'SUSPENDED'
        WHEN c.contract_status = 'SUSPENDED'                   THEN 'SUSPENDED'
        WHEN c.contract_status = 'EXPIRED'                     THEN 'EXPIRED'
        -- start_date/end_date are Vietnamese calendar days: compare with today in UTC+7, not UTC,
        -- or a permit stays VALID until 07:00 the morning after it expires.
        WHEN CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE) > c.end_date   THEN 'EXPIRED'
        WHEN CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE) < c.start_date THEN 'NOT_YET_VALID'
        ELSE 'VALID'
    END AS effective_status
FROM DigitalPermits p
JOIN RentalContracts c ON c.contract_id = p.contract_id;
GO
-- Two rating populations exist and they are not comparable: VendorComments is
-- open to anyone who met the vendor on the street (Phase 1, unverified), while
-- Reviews requires a COMPLETED order (Phase 2, verified purchase). Averaging
-- them together would let unverified opinion move a verified score, so this
-- view returns them side by side and lets the UI decide what to show.
-- Display rule: verified_rating is the headline; community_rating is context.
CREATE VIEW vw_VendorRatings AS
SELECT
    v.vendor_id,
    ISNULL(ver.verified_count, 0)  AS verified_count,
    ver.verified_rating,
    ISNULL(com.community_count, 0) AS community_count,
    com.community_rating
FROM Vendors v
OUTER APPLY (
    SELECT COUNT(*) AS verified_count,
           CAST(AVG(CAST(r.rating AS DECIMAL(4,2))) AS DECIMAL(4,2)) AS verified_rating
    FROM Reviews r
    JOIN Orders o                 ON o.order_id       = r.order_id
    JOIN Storefronts s            ON s.storefront_id  = o.storefront_id
    JOIN BusinessRegistrations br ON br.registration_id = s.registration_id
    WHERE br.vendor_id = v.vendor_id
) ver
OUTER APPLY (
    SELECT COUNT(*) AS community_count,
           CAST(AVG(CAST(c.rating AS DECIMAL(4,2))) AS DECIMAL(4,2)) AS community_rating
    FROM VendorComments c
    WHERE c.vendor_id = v.vendor_id
      AND c.rating IS NOT NULL
) com;
GO


/* ============================================================
   10. REFERENCE DATA
   The rows the application cannot function without, independent of any demo
   scenario: the role vocabulary, the administrative hierarchy every ward-scoped
   table hangs off, and the violation catalogue WARD-03 prices.

   Everything else -- pricing zones, slots, fee schedules, food categories --
   carries a created_by pointing at a real officer or administrator, so it cannot
   exist before accounts do and lives in db/StreetBiz_Demo_Seed.sql instead.

   Add a role, a ward or a violation type HERE, not in a side script.
   ============================================================ */
GO
SET NOCOUNT ON;
GO

-- Roles (AUTH). GUEST is deliberately absent -- see the schema comment: an
-- unauthenticated visitor is an actor, never a row.
INSERT INTO Roles (role_code, role_name) VALUES
    ('CUSTOMER',       N'Khách hàng'),
    ('VENDOR',         N'Hộ kinh doanh'),
    ('WARD_AUTHORITY', N'Cán bộ phường'),
    ('PLATFORM_ADMIN', N'Quản trị hệ thống');
GO

-- AdministrativeUnits: the 94 commune-level units of Đà Nẵng from 1/7/2025 (Nghị quyết
-- 1659/NQ-UBTVQH15, 16/6/2025): 23 phường, 70 xã and đặc khu Hoàng Sa, all directly under the
-- city -- there is no district level any more. unit_type is 'WARD' for every commune-level unit;
-- the name says phường, xã or đặc khu. Ids are pinned with IDENTITY_INSERT because docs, seeds and
-- scripts/e2e-auth-onboarding.sh refer to wards 10/11/12 by number: 10/11/12/14 are the units
-- the former wards Hải Châu 1, Thanh Khê Đông, An Hải Bắc and Hòa Quý now belong to. The rest are
-- numbered from 101 in the resolution's order.
SET IDENTITY_INSERT AdministrativeUnits ON;
INSERT INTO AdministrativeUnits (unit_id, unit_type, unit_name, parent_unit_id, contact_name, contact_phone) VALUES
    (  1, 'PROVINCE', N'Thành phố Đà Nẵng',         NULL, NULL, NULL),
    ( 10, 'WARD',     N'Phường Hải Châu',           1, N'Nguyễn Thị Hồng Vân', N'02363821021'),
    (101, 'WARD',     N'Phường Hòa Cường',          1, NULL, NULL),
    ( 11, 'WARD',     N'Phường Thanh Khê',          1, N'Trần Quốc Bảo', N'02363759112'),
    (102, 'WARD',     N'Phường An Khê',             1, NULL, NULL),
    ( 12, 'WARD',     N'Phường An Hải',             1, N'Lê Thị Minh Thu', N'02363944330'),
    (103, 'WARD',     N'Phường Sơn Trà',            1, NULL, NULL),
    ( 14, 'WARD',     N'Phường Ngũ Hành Sơn',       1, N'Võ Thị Kim Chi', N'02363967208'),
    (104, 'WARD',     N'Phường Hòa Khánh',          1, NULL, NULL),
    (105, 'WARD',     N'Phường Hải Vân',            1, NULL, NULL),
    (106, 'WARD',     N'Phường Liên Chiểu',         1, NULL, NULL),
    (107, 'WARD',     N'Phường Cẩm Lệ',             1, NULL, NULL),
    (108, 'WARD',     N'Phường Hòa Xuân',           1, NULL, NULL),
    (109, 'WARD',     N'Phường Tam Kỳ',             1, NULL, NULL),
    (110, 'WARD',     N'Phường Quảng Phú',          1, NULL, NULL),
    (111, 'WARD',     N'Phường Hương Trà',          1, NULL, NULL),
    (112, 'WARD',     N'Phường Bàn Thạch',          1, NULL, NULL),
    (113, 'WARD',     N'Phường Điện Bàn',           1, NULL, NULL),
    (114, 'WARD',     N'Phường Điện Bàn Đông',      1, NULL, NULL),
    (115, 'WARD',     N'Phường An Thắng',           1, NULL, NULL),
    (116, 'WARD',     N'Phường Điện Bàn Bắc',       1, NULL, NULL),
    (117, 'WARD',     N'Phường Hội An',             1, NULL, NULL),
    (118, 'WARD',     N'Phường Hội An Đông',        1, NULL, NULL),
    (119, 'WARD',     N'Phường Hội An Tây',         1, NULL, NULL),
    (120, 'WARD',     N'Xã Hòa Vang',               1, NULL, NULL),
    (121, 'WARD',     N'Xã Hòa Tiến',               1, NULL, NULL),
    (122, 'WARD',     N'Xã Bà Nà',                  1, NULL, NULL),
    (123, 'WARD',     N'Xã Núi Thành',              1, NULL, NULL),
    (124, 'WARD',     N'Xã Tam Mỹ',                 1, NULL, NULL),
    (125, 'WARD',     N'Xã Tam Anh',                1, NULL, NULL),
    (126, 'WARD',     N'Xã Đức Phú',                1, NULL, NULL),
    (127, 'WARD',     N'Xã Tam Xuân',               1, NULL, NULL),
    (128, 'WARD',     N'Xã Tây Hồ',                 1, NULL, NULL),
    (129, 'WARD',     N'Xã Chiên Đàn',              1, NULL, NULL),
    (130, 'WARD',     N'Xã Phú Ninh',               1, NULL, NULL),
    (131, 'WARD',     N'Xã Lãnh Ngọc',              1, NULL, NULL),
    (132, 'WARD',     N'Xã Tiên Phước',             1, NULL, NULL),
    (133, 'WARD',     N'Xã Thạnh Bình',             1, NULL, NULL),
    (134, 'WARD',     N'Xã Sơn Cẩm Hà',             1, NULL, NULL),
    (135, 'WARD',     N'Xã Trà Liên',               1, NULL, NULL),
    (136, 'WARD',     N'Xã Trà Giáp',               1, NULL, NULL),
    (137, 'WARD',     N'Xã Trà Tân',                1, NULL, NULL),
    (138, 'WARD',     N'Xã Trà Đốc',                1, NULL, NULL),
    (139, 'WARD',     N'Xã Trà My',                 1, NULL, NULL),
    (140, 'WARD',     N'Xã Nam Trà My',             1, NULL, NULL),
    (141, 'WARD',     N'Xã Trà Tập',                1, NULL, NULL),
    (142, 'WARD',     N'Xã Trà Vân',                1, NULL, NULL),
    (143, 'WARD',     N'Xã Trà Linh',               1, NULL, NULL),
    (144, 'WARD',     N'Xã Trà Leng',               1, NULL, NULL),
    (145, 'WARD',     N'Xã Thăng Bình',             1, NULL, NULL),
    (146, 'WARD',     N'Xã Thăng An',               1, NULL, NULL),
    (147, 'WARD',     N'Xã Thăng Trường',           1, NULL, NULL),
    (148, 'WARD',     N'Xã Thăng Điền',             1, NULL, NULL),
    (149, 'WARD',     N'Xã Thăng Phú',              1, NULL, NULL),
    (150, 'WARD',     N'Xã Đồng Dương',             1, NULL, NULL),
    (151, 'WARD',     N'Xã Quế Sơn Trung',          1, NULL, NULL),
    (152, 'WARD',     N'Xã Quế Sơn',                1, NULL, NULL),
    (153, 'WARD',     N'Xã Xuân Phú',               1, NULL, NULL),
    (154, 'WARD',     N'Xã Nông Sơn',               1, NULL, NULL),
    (155, 'WARD',     N'Xã Quế Phước',              1, NULL, NULL),
    (156, 'WARD',     N'Xã Duy Nghĩa',              1, NULL, NULL),
    (157, 'WARD',     N'Xã Nam Phước',              1, NULL, NULL),
    (158, 'WARD',     N'Xã Duy Xuyên',              1, NULL, NULL),
    (159, 'WARD',     N'Xã Thu Bồn',                1, NULL, NULL),
    (160, 'WARD',     N'Xã Điện Bàn Tây',           1, NULL, NULL),
    (161, 'WARD',     N'Xã Gò Nổi',                 1, NULL, NULL),
    (162, 'WARD',     N'Xã Đại Lộc',                1, NULL, NULL),
    (163, 'WARD',     N'Xã Hà Nha',                 1, NULL, NULL),
    (164, 'WARD',     N'Xã Thượng Đức',             1, NULL, NULL),
    (165, 'WARD',     N'Xã Vu Gia',                 1, NULL, NULL),
    (166, 'WARD',     N'Xã Phú Thuận',              1, NULL, NULL),
    (167, 'WARD',     N'Xã Thạnh Mỹ',               1, NULL, NULL),
    (168, 'WARD',     N'Xã Bến Giằng',              1, NULL, NULL),
    (169, 'WARD',     N'Xã Nam Giang',              1, NULL, NULL),
    (170, 'WARD',     N'Xã Đắc Pring',              1, NULL, NULL),
    (171, 'WARD',     N'Xã La Dêê',                 1, NULL, NULL),
    (172, 'WARD',     N'Xã La Êê',                  1, NULL, NULL),
    (173, 'WARD',     N'Xã Sông Vàng',              1, NULL, NULL),
    (174, 'WARD',     N'Xã Sông Kôn',               1, NULL, NULL),
    (175, 'WARD',     N'Xã Đông Giang',             1, NULL, NULL),
    (176, 'WARD',     N'Xã Bến Hiên',               1, NULL, NULL),
    (177, 'WARD',     N'Xã Avương',                 1, NULL, NULL),
    (178, 'WARD',     N'Xã Tây Giang',              1, NULL, NULL),
    (179, 'WARD',     N'Xã Hùng Sơn',               1, NULL, NULL),
    (180, 'WARD',     N'Xã Hiệp Đức',               1, NULL, NULL),
    (181, 'WARD',     N'Xã Việt An',                1, NULL, NULL),
    (182, 'WARD',     N'Xã Phước Trà',              1, NULL, NULL),
    (183, 'WARD',     N'Xã Khâm Đức',               1, NULL, NULL),
    (184, 'WARD',     N'Xã Phước Năng',             1, NULL, NULL),
    (185, 'WARD',     N'Xã Phước Chánh',            1, NULL, NULL),
    (186, 'WARD',     N'Xã Phước Thành',            1, NULL, NULL),
    (187, 'WARD',     N'Xã Phước Hiệp',             1, NULL, NULL),
    (188, 'WARD',     N'Xã Tam Hải',                1, NULL, NULL),
    (189, 'WARD',     N'Xã Tân Hiệp',               1, NULL, NULL),
    (190, 'WARD',     N'Đặc khu Hoàng Sa',          1, NULL, NULL);
SET IDENTITY_INSERT AdministrativeUnits OFF;
GO

-- WardTaxOffices (Bước 6): the tax office named on the "Thông báo cơ quan thuế quản lý" of each
-- commune-level unit. A placeholder for the simulation -- the real assignment of communes to the
-- city's grassroots tax offices (Thuế cơ sở) is not modelled; set the real one per ward if known.
INSERT INTO WardTaxOffices (ward_unit_id, tax_office_name, tax_office_address)
SELECT unit_id, N'Thuế thành phố Đà Nẵng (cơ quan thuế quản lý ' + unit_name + N')', NULL
FROM AdministrativeUnits
WHERE unit_type = 'WARD';
GO

-- ViolationTypes (WARD-12 catalogue). Natural key: the code is what an officer picks on
-- the spot and what PenaltyFeeSchedules prices. The first ten are the operational
-- catalogue; the next five are the legal-citation set the ward compliance module and its
-- AI classifier (AiComplianceService) map onto; the last two are the price-posting pair
-- (Nghị định 87/2024/NĐ-CP Điều 13) a customer's price complaint (BUY-07) leads to.
-- NO_PERMIT and WASTE_DISPOSAL are retired from the start (is_active = 0): they duplicate
-- UNAUTHORIZED_BUSINESS_USE (NĐ 168/2024 Đ12 k5) and HYGIENE_LITTERING (NĐ 45/2022 Đ25), which
-- carry a legal citation. They stay in the catalogue so records that name them still resolve,
-- but the officer's picker no longer offers them.
INSERT INTO ViolationTypes (violation_type_code, description, is_active) VALUES
    ('NO_PERMIT',                 N'Kinh doanh trên vỉa hè không có giấy phép',                 0),
    ('OUTSIDE_SLOT',              N'Bày bán vượt ra ngoài phạm vi ô được thuê',                 1),
    ('OUTSIDE_HOURS',             N'Kinh doanh ngoài khung giờ cho phép của khu vực',           1),
    ('BLOCK_PEDESTRIAN',          N'Cản trở lối đi bộ dành cho người đi đường',                 1),
    ('BLOCK_EMERGENCY',           N'Cản trở lối thoát hiểm, trụ nước chữa cháy hoặc trạm điện', 1),
    ('HYGIENE_VIOLATION',         N'Vi phạm quy định vệ sinh an toàn thực phẩm',                1),
    ('WASTE_DISPOSAL',            N'Xả rác, nước thải không đúng nơi quy định',                 0),
    ('NOISE_VIOLATION',           N'Gây tiếng ồn vượt mức cho phép',                            1),
    ('UNAUTHORIZED_TRANSFER',     N'Tự ý sang nhượng ô cho người khác',                         1),
    ('PERMIT_TAMPERING',          N'Sử dụng giấy phép giả mạo hoặc đã bị thu hồi',              1),
    ('UNAUTHORIZED_BUSINESS_USE', N'Sử dụng trái phép lòng đường, vỉa hè để kinh doanh (không phép hoặc sai nội dung)', 1),
    ('EXPIRED_OR_INVALID_PERMIT', N'Giấy phép sử dụng tạm thời vỉa hè hết hiệu lực hoặc sử dụng sai nội dung giấy phép', 1),
    ('STREET_VENDING_RESTRICTED', N'Bán hàng rong tại tuyến phố cấm',                           1),
    ('HYGIENE_LITTERING',         N'Vứt, thải, để rác thải sinh hoạt trên vỉa hè, lòng đường',  1),
    ('OBSTRUCT_PUBLIC_ORDER',     N'Đổ rác, vật cản gây mất an ninh trật tự công cộng',         1),
    ('PRICE_NOT_POSTED',          N'Không niêm yết giá hàng hóa, dịch vụ bằng hình thức theo quy định', 1),
    ('PRICE_ABOVE_POSTED',        N'Bán cao hơn giá niêm yết',                                  1);
GO

-- BusinessLineCatalog: level-4 codes of the Hệ thống ngành kinh tế Việt Nam related to food
-- service and food retail, the lines a street-food household declares.
-- Source: Quyết định 27/2018/QĐ-TTg ngày 06/7/2018 ban hành Hệ thống ngành kinh tế Việt Nam
-- (VSIC 2018), Phụ lục I; names copied from it.
-- is_conditional: 4724 (thuốc lá) is a conditional line under Phụ lục IV Luật Đầu tư 2020.
-- TODO(HKD-07): confirm against Phụ lục IV whether any food line below should also be flagged
-- (food-safety conditions; retail of alcohol under 4723/4711/4781); left 0 until confirmed.
-- TODO: further codes (e.g. 1010, 1104, 4632) only once checked against the decision's text.
-- keywords: everyday words vendors use for each line (search help and examples, not part of VSIC).
INSERT INTO BusinessLineCatalog (code, name, is_conditional, is_food_related, keywords) VALUES
    ('1071', N'Sản xuất các loại bánh từ bột', 0, 1,
        N'làm bánh mì, bánh bao, bánh ngọt, bánh bông lan, bánh quy, lò bánh'),
    ('1074', N'Sản xuất mì ống, mỳ sợi và sản phẩm tương tự', 0, 1,
        N'làm bún, phở tươi, mì sợi, bánh canh sợi, hủ tiếu sợi, miến'),
    ('1075', N'Sản xuất món ăn, thức ăn chế biến sẵn', 0, 1,
        N'món ăn làm sẵn, cơm hộp làm sẵn bán sỉ, đồ ăn đóng hộp, thực phẩm chế biến sẵn'),
    ('1079', N'Sản xuất thực phẩm khác chưa được phân vào đâu', 0, 1,
        N'nước mắm, tương ớt, nước chấm, mứt, ruốc, đồ khô tự làm'),
    ('4711', N'Bán lẻ lương thực, thực phẩm, đồ uống, thuốc lá, thuốc lào chiếm tỷ trọng lớn trong các cửa hàng kinh doanh tổng hợp', 0, 1,
        N'tạp hóa, cửa hàng tiện lợi, minimart, cửa hàng bách hóa'),
    ('4721', N'Bán lẻ lương thực trong các cửa hàng chuyên doanh', 0, 1,
        N'bán gạo, ngũ cốc, bột mì, đậu đỗ'),
    ('4722', N'Bán lẻ thực phẩm trong các cửa hàng chuyên doanh', 0, 1,
        N'bán thịt, cá, hải sản, rau củ, trái cây, hoa quả, trứng, sữa'),
    ('4723', N'Bán lẻ đồ uống trong các cửa hàng chuyên doanh', 0, 1,
        N'bán bia, rượu, nước ngọt, nước suối, nước giải khát đóng chai'),
    ('4724', N'Bán lẻ sản phẩm thuốc lá, thuốc lào trong các cửa hàng chuyên doanh', 1, 0,
        N'bán thuốc lá, thuốc lào'),
    ('4781', N'Bán lẻ lương thực, thực phẩm, đồ uống, thuốc lá, thuốc lào lưu động hoặc tại chợ', 0, 1,
        N'bán hàng rong, gánh hàng, xe đẩy trái cây, bán rau ở chợ, sạp chợ, bán dạo'),
    ('5610', N'Nhà hàng và các dịch vụ ăn uống phục vụ lưu động', 0, 1,
        N'quán ăn, quán cơm, cơm gà, phở, bún, bún bò, mì quảng, bánh mì, bánh xèo, bánh căn, hủ tiếu, xe đẩy đồ ăn, ăn vặt, bánh tráng nướng, ốc'),
    ('5621', N'Cung cấp dịch vụ ăn uống theo hợp đồng không thường xuyên với khách hàng', 0, 1,
        N'nấu tiệc, nấu cỗ, đám cưới, tiệc lưu động, đãi tiệc'),
    ('5629', N'Dịch vụ ăn uống khác', 0, 1,
        N'suất ăn công nghiệp, cơm văn phòng theo hợp đồng, căng tin, bếp ăn tập thể'),
    ('5630', N'Dịch vụ phục vụ đồ uống', 0, 1,
        N'trà đá, cà phê, cafe, nước mía, sinh tố, trà sữa, nước ép, chè, quán nước, quán bia, giải khát');
GO


/* ============================================================
   11. ASSISTANT PERSISTENCE
   Role-scoped assistant conversations, messages, audit trail, idempotency keys and
   generation leases. Independent of the person-to-person chat in section 7.
   ============================================================ */
-- Assistant persistence is independent of person-to-person chat. No business decisions.
CREATE TABLE ChatbotConversations (
    conversation_id NVARCHAR(32) NOT NULL PRIMARY KEY,
    owner_user_id BIGINT NOT NULL,
    create_request_id NVARCHAR(36) NOT NULL,
    scope NVARCHAR(100) NOT NULL,
    title NVARCHAR(200) NOT NULL,
    created_at DATETIME2 NOT NULL,
    updated_at DATETIME2 NOT NULL,
    deleted_at DATETIME2 NULL,
    active_message_id NVARCHAR(32) NULL,
    lease_until DATETIME2 NULL,
    ordinal BIGINT NOT NULL,
    version BIGINT NOT NULL,
    actor_id BIGINT NOT NULL,
    CONSTRAINT FK_ChatbotConversations_User FOREIGN KEY (owner_user_id) REFERENCES UserAccounts(user_id),
    CONSTRAINT UQ_ChatbotConversations_Create UNIQUE (owner_user_id, create_request_id)
);
CREATE INDEX IX_ChatbotConversations_Owner ON ChatbotConversations(owner_user_id, updated_at);
GO
CREATE TABLE ChatbotMessages (
    message_id NVARCHAR(32) NOT NULL PRIMARY KEY,
    conversation_id NVARCHAR(32) NOT NULL,
    request_id NVARCHAR(36) NOT NULL,
    request_hash NVARCHAR(64) NOT NULL,
    sender NVARCHAR(12) NOT NULL,
    status NVARCHAR(16) NOT NULL,
    payload_json NVARCHAR(MAX) NOT NULL,
    provider NVARCHAR(30) NULL,
    model_id NVARCHAR(150) NULL,
    input_tokens INT NOT NULL,
    output_tokens INT NOT NULL,
    reserved_tokens INT NOT NULL,
    ordinal BIGINT NOT NULL,
    version BIGINT NOT NULL,
    created_at DATETIME2 NOT NULL,
    updated_at DATETIME2 NOT NULL,
    actor_id BIGINT NOT NULL,
    helpful BIT NULL,
    feedback_reason NVARCHAR(300) NULL,
    CONSTRAINT FK_ChatbotMessages_Conversation FOREIGN KEY (conversation_id) REFERENCES ChatbotConversations(conversation_id) ON DELETE CASCADE,
    CONSTRAINT CK_ChatbotMessages_Sender CHECK (sender IN ('USER','ASSISTANT')),
    CONSTRAINT CK_ChatbotMessages_Status CHECK (status IN ('GENERATING','COMPLETED','FAILED','CANCELLED','INTERRUPTED','DELETED')),
    CONSTRAINT UQ_ChatbotMessages_Request UNIQUE (conversation_id, request_id, sender),
    CONSTRAINT UQ_ChatbotMessages_Ordinal UNIQUE (conversation_id, ordinal)
);
CREATE INDEX IX_ChatbotMessages_Budget ON ChatbotMessages(actor_id, created_at);
GO
CREATE TABLE ChatbotAudits (
    audit_id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    message_id NVARCHAR(32) NOT NULL,
    operation NVARCHAR(80) NOT NULL,
    outcome NVARCHAR(40) NOT NULL,
    actor_id BIGINT NOT NULL,
    timestamp DATETIME2 NOT NULL
);
CREATE INDEX IX_ChatbotAudits_Message ON ChatbotAudits(message_id, timestamp);
-- The daily voice allowance (Chatbot:Voice:DailySecondsPerUser) sums one actor's
-- voice_session rows since the start of the Vietnamese day.
CREATE INDEX IX_ChatbotAudits_ActorOperation ON ChatbotAudits(actor_id, operation, timestamp) INCLUDE (outcome);
GO
-- What the assistant has learned from use, per role: a question reduced to its sorted StreetBiz
-- words (question_key: no user, no free text, no numbers), the read-only route that answered it
-- ('tool:vendor.fees' or 'guide:rental'), how often, and how people rated it. It steers which
-- permitted lookup or guide to use next time; it never holds answers or anyone's data, so it
-- outlives conversation retention. Rows nobody rated well are swept after 180 idle days.
CREATE TABLE ChatbotLearnedRoutes (
    learned_route_id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    role NVARCHAR(30) NOT NULL,
    question_key NVARCHAR(200) NOT NULL,
    route NVARCHAR(80) NOT NULL,
    uses INT NOT NULL DEFAULT 0,
    helpful INT NOT NULL DEFAULT 0,
    unhelpful INT NOT NULL DEFAULT 0,
    created_at DATETIME2 NOT NULL,
    updated_at DATETIME2 NOT NULL,
    CONSTRAINT UQ_ChatbotLearnedRoutes_Route UNIQUE (role, question_key, route),
    CONSTRAINT CK_ChatbotLearnedRoutes_Counts CHECK (uses >= 0 AND helpful >= 0 AND unhelpful >= 0)
);
CREATE INDEX IX_ChatbotLearnedRoutes_Role ON ChatbotLearnedRoutes(role, helpful, updated_at);
GO
-- RAG vector store: the embedding of each reviewed passage the assistant may retrieve (guides and
-- the documents in src/StreetBiz.Application/Features/Chatbot/Knowledge). The text lives in code;
-- this table only spares re-embedding unchanged passages after a restart (content_hash changes
-- with the words). float32 vectors as VARBINARY: similarity is computed in the API, in memory.
-- Never holds conversations or user data.
CREATE TABLE ChatbotKnowledgeChunks (
    chunk_id BIGINT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    content_hash NVARCHAR(64) NOT NULL,
    embedding_model NVARCHAR(80) NOT NULL,
    passage_id NVARCHAR(120) NOT NULL,
    section NVARCHAR(200) NOT NULL,
    dimensions INT NOT NULL,
    embedding VARBINARY(MAX) NOT NULL,
    created_at DATETIME2 NOT NULL,
    CONSTRAINT UQ_ChatbotKnowledgeChunks_Hash UNIQUE (content_hash, embedding_model)
);
GO


/* ============================================================
   12. HOUSEHOLD TAX SUPPORT (TAX)
   From 1/1/2026 the lump-sum tax (thuế khoán) is gone: a household keeps its own revenue
   record and declares what it earned. StreetBiz does not file or collect tax. It
     - keeps the household's revenue book from its own orders plus the sales the household
       records (RevenueEntries), and shows where that stands against the no-tax threshold;
     - tracks the notices the household says it has filed (TaxDeclarations);
     - gives the ward the list of households it is asked to keep current for the tax office,
       and the cases it should pass on to it (TaxReferrals), without revealing any household's
       revenue unless that household agreed (VendorTaxProfiles.share_revenue_with_ward).
   Thresholds and rates are NOT constants: the law changed twice in 2026 alone, so they live in
   versioned TaxPolicies rows that a platform administrator publishes. A published version is
   never edited; a correction is a new version, and the highest version of a year is the one
   in force.
   ============================================================ */

CREATE TABLE TaxPolicies (
    policy_id              INT IDENTITY(1,1)  PRIMARY KEY,
    tax_year               INT                NOT NULL,
    version_no             INT                NOT NULL,
    legal_basis            NVARCHAR(500)      NOT NULL,  -- the Nghị định / Luật behind these numbers
    -- At or below this yearly revenue a household owes no VAT and no PIT; it only reports revenue.
    revenue_threshold      DECIMAL(18,0)      NOT NULL,
    -- Above this a household must issue e-invoices (coded, or from a connected cash register).
    einvoice_threshold     DECIMAL(18,0)      NOT NULL,
    -- Upper bounds of the revenue groups above the threshold (group 2 and group 3).
    group2_ceiling         DECIMAL(18,0)      NOT NULL,
    group3_ceiling         DECIMAL(18,0)      NOT NULL,
    -- PIT on revenue is charged on the part above the threshold (1) or on all of it (0).
    pit_deducts_threshold  BIT                NOT NULL DEFAULT 1,
    -- PIT on profit (revenue minus costs), by group.
    pit_profit_rate_g2     DECIMAL(5,4)       NOT NULL,
    pit_profit_rate_g3     DECIMAL(5,4)       NOT NULL,
    pit_profit_rate_g4     DECIMAL(5,4)       NOT NULL,
    -- The yearly revenue notice is due on this day of the FOLLOWING year.
    annual_notice_month    TINYINT            NOT NULL DEFAULT 1,
    annual_notice_day      TINYINT            NOT NULL DEFAULT 31,
    -- Optional second notice in the SAME year for the first six months (2026: 31/7, then 31/1/2027
    -- for the last six months). NULL when the year has a single yearly notice.
    midyear_notice_month   TINYINT            NULL,
    midyear_notice_day     TINYINT            NULL,
    -- Yearly PIT finalisation of a household above the threshold, due on this day of the next year.
    pit_finalization_month TINYINT            NULL,
    pit_finalization_day   TINYINT            NULL,
    -- Share of the threshold at which a household is warned that it is getting close.
    warn_ratio             DECIMAL(5,4)       NOT NULL DEFAULT 0.8000,
    note                   NVARCHAR(1000)     NULL,
    created_by             BIGINT             NOT NULL,
    creator_role           AS CAST(N'PLATFORM_ADMIN' AS NVARCHAR(30)) PERSISTED,
    created_at             DATETIME2          NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_TaxPolicies_YearVersion UNIQUE (tax_year, version_no),
    CONSTRAINT CK_TaxPolicies_Year
        CHECK (tax_year BETWEEN 2026 AND 2100 AND version_no >= 1),
    CONSTRAINT CK_TaxPolicies_Thresholds
        CHECK (revenue_threshold > 0 AND einvoice_threshold > 0
           AND group2_ceiling > revenue_threshold AND group3_ceiling > group2_ceiling),
    CONSTRAINT CK_TaxPolicies_Rates
        CHECK (pit_profit_rate_g2 BETWEEN 0 AND 1 AND pit_profit_rate_g3 BETWEEN 0 AND 1
           AND pit_profit_rate_g4 BETWEEN 0 AND 1),
    CONSTRAINT CK_TaxPolicies_WarnRatio
        CHECK (warn_ratio > 0 AND warn_ratio < 1),
    CONSTRAINT CK_TaxPolicies_NoticeDate
        CHECK ((annual_notice_month IN (1,3,5,7,8,10,12) AND annual_notice_day BETWEEN 1 AND 31)
            OR (annual_notice_month IN (4,6,9,11)        AND annual_notice_day BETWEEN 1 AND 30)
            OR (annual_notice_month = 2                  AND annual_notice_day BETWEEN 1 AND 28)),
    CONSTRAINT CK_TaxPolicies_MidyearNotice
        CHECK ((midyear_notice_month IS NULL AND midyear_notice_day IS NULL)
            OR (midyear_notice_month IN (7,8,10,12) AND midyear_notice_day BETWEEN 1 AND 31)
            OR (midyear_notice_month IN (9,11)      AND midyear_notice_day BETWEEN 1 AND 30)),
    CONSTRAINT CK_TaxPolicies_PitFinalization
        CHECK ((pit_finalization_month IS NULL AND pit_finalization_day IS NULL)
            OR (pit_finalization_month IN (1,3,5,7,8,10,12) AND pit_finalization_day BETWEEN 1 AND 31)
            OR (pit_finalization_month IN (4,6,9,11)        AND pit_finalization_day BETWEEN 1 AND 30)
            OR (pit_finalization_month = 2                  AND pit_finalization_day BETWEEN 1 AND 28)),
    CONSTRAINT FK_TaxPolicies_CreatedBy
        FOREIGN KEY (created_by, creator_role)
        REFERENCES UserAccounts(user_id, role_code)
);

-- Rates on revenue by kind of business, one set per policy version. industry_code is a stable
-- code (the household's profile stores it), the rates change with the policy.
CREATE TABLE TaxIndustryRates (
    rate_id         INT IDENTITY(1,1)  PRIMARY KEY,
    policy_id       INT                NOT NULL,
    industry_code   NVARCHAR(30)       NOT NULL,
    industry_name   NVARCHAR(200)      NOT NULL,
    vat_rate        DECIMAL(5,4)       NOT NULL,
    pit_rate        DECIMAL(5,4)       NOT NULL,
    note            NVARCHAR(300)      NULL,
    CONSTRAINT UQ_TaxIndustryRates_Code UNIQUE (policy_id, industry_code),
    CONSTRAINT CK_TaxIndustryRates_Rates
        CHECK (vat_rate BETWEEN 0 AND 1 AND pit_rate BETWEEN 0 AND 1),
    CONSTRAINT FK_TaxIndustryRates_Policy
        FOREIGN KEY (policy_id) REFERENCES TaxPolicies(policy_id) ON DELETE CASCADE
);

-- One row per household (vendor), created the first time it opens the tax screens.
CREATE TABLE VendorTaxProfiles (
    vendor_id               BIGINT         NOT NULL PRIMARY KEY,
    tax_code                NVARCHAR(14)   NULL,   -- mã số thuế: 10 digits, 10-3, or the 12-digit personal id
    industry_code           NVARCHAR(30)   NOT NULL DEFAULT 'FOOD_SERVICE',
    einvoice_registered     BIT            NOT NULL DEFAULT 0,
    -- Whether the ward officer may see this household's revenue figures and revenue group.
    -- Off by default: the ward always sees whether the notice was filed, never the amounts.
    share_revenue_with_ward BIT            NOT NULL DEFAULT 0,
    consent_updated_at      DATETIME2      NULL,
    -- When the household says it told the tax office which bank accounts / e-wallets it uses for
    -- business (TT 18/2026, mẫu 01/BK-STK) — StreetBiz cannot check it, it only reminds.
    bank_accounts_notified_at DATETIME2    NULL,
    created_at              DATETIME2      NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at              DATETIME2      NULL,
    CONSTRAINT CK_VendorTaxProfiles_TaxCode
        CHECK (tax_code IS NULL
            OR (LEN(tax_code) IN (10, 12, 13, 14) AND tax_code NOT LIKE '%[^0-9-]%')),
    CONSTRAINT FK_VendorTaxProfiles_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id)
);

-- Sales the household records by hand (cash at the stall, a transfer to its own account). Sales
-- through StreetBiz orders are NOT stored here: they are read from Orders, so the book can never
-- count one sale twice. A wrong entry is voided, never edited or deleted, so the book keeps its
-- history.
CREATE TABLE RevenueEntries (
    entry_id     BIGINT IDENTITY(1,1)  PRIMARY KEY,
    vendor_id    BIGINT                NOT NULL,
    entry_date   DATE                  NOT NULL,  -- the Vietnamese calendar day of the sales
    amount       DECIMAL(18,0)         NOT NULL,
    channel      NVARCHAR(20)          NOT NULL,
    note         NVARCHAR(300)         NULL,
    created_at   DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    voided_at    DATETIME2             NULL,
    void_reason  NVARCHAR(300)         NULL,
    CONSTRAINT CK_RevenueEntries_Amount
        CHECK (amount > 0 AND amount <= 10000000000),
    CONSTRAINT CK_RevenueEntries_Channel
        CHECK (channel IN ('CASH','BANK_TRANSFER','EWALLET','OTHER')),
    CONSTRAINT CK_RevenueEntries_Void
        CHECK (voided_at IS NOT NULL OR void_reason IS NULL),
    CONSTRAINT FK_RevenueEntries_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id)
);
CREATE INDEX IX_RevenueEntries_Vendor_Date
    ON RevenueEntries(vendor_id, entry_date) INCLUDE (amount, channel)
    WHERE voided_at IS NULL;

-- A notice or declaration the household confirms it has filed with the tax authority (through
-- the tax portal / eTax Mobile: StreetBiz files nothing). period_type YEAR is the yearly revenue
-- notice (period_no 0); QUARTER is the quarterly declaration a household above the threshold
-- makes (period_no 1-4). revenue_system is StreetBiz's own figure when the household confirmed,
-- kept beside what it declared so a difference stays visible.
CREATE TABLE TaxDeclarations (
    declaration_id       BIGINT IDENTITY(1,1)  PRIMARY KEY,
    vendor_id            BIGINT                NOT NULL,
    tax_year             INT                   NOT NULL,
    period_type          NVARCHAR(10)          NOT NULL,
    period_no            TINYINT               NOT NULL DEFAULT 0,
    revenue_declared     DECIMAL(18,0)         NOT NULL,
    revenue_system       DECIMAL(18,0)         NOT NULL,
    filed_on             DATE                  NOT NULL,  -- the day it was filed with the authority
    authority_reference  NVARCHAR(100)         NULL,      -- the portal's receipt / transaction number
    receipt_url          NVARCHAR(500)         NULL,      -- an uploaded proof (evidence file URL)
    note                 NVARCHAR(500)         NULL,
    created_at           DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    updated_at           DATETIME2             NULL,
    CONSTRAINT UQ_TaxDeclarations_Period UNIQUE (vendor_id, tax_year, period_type, period_no),
    CONSTRAINT CK_TaxDeclarations_Period
        CHECK ((period_type = 'YEAR' AND period_no = 0)
            OR (period_type = 'QUARTER' AND period_no BETWEEN 1 AND 4)
            -- the first-half revenue notice of a year that has two (TaxPolicies.midyear_notice_*)
            OR (period_type = 'HALF' AND period_no = 1)),
    CONSTRAINT CK_TaxDeclarations_Year CHECK (tax_year BETWEEN 2026 AND 2100),
    CONSTRAINT CK_TaxDeclarations_Amounts CHECK (revenue_declared >= 0 AND revenue_system >= 0),
    CONSTRAINT FK_TaxDeclarations_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id)
);

-- The ward's list of things to pass on to the tax office, so a household that sells without
-- being registered, moves, stops trading or is new and has no tax code is not left for the office
-- to find on its own. Generated from the ward's own records and refreshed daily; the unique key
-- makes the refresh idempotent, and the officer's decision on a row (reported / not needed) is
-- kept. A referral is a pointer to a record, never a verdict about the household.
CREATE TABLE TaxReferrals (
    referral_id          BIGINT IDENTITY(1,1)  PRIMARY KEY,
    ward_unit_id         INT                   NOT NULL,
    ward_unit_type       AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    vendor_id            BIGINT                NULL,
    reason_code          NVARCHAR(30)          NOT NULL,
    source_type          NVARCHAR(20)          NOT NULL,
    source_id            BIGINT                NOT NULL,
    summary              NVARCHAR(500)         NOT NULL,
    detected_at          DATETIME2             NOT NULL,  -- when the underlying event happened
    created_at           DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    referral_status      NVARCHAR(10)          NOT NULL DEFAULT 'PENDING',
    handled_by           BIGINT                NULL,      -- NULL when the system closed it itself
    handled_at           DATETIME2             NULL,
    authority_reference  NVARCHAR(100)         NULL,      -- the reference of the letter / submission to the tax office
    handling_note        NVARCHAR(500)         NULL,
    CONSTRAINT UQ_TaxReferrals_Source UNIQUE (reason_code, source_type, source_id),
    CONSTRAINT CK_TaxReferrals_Reason
        CHECK (reason_code IN ('UNREGISTERED_ACTIVITY','INVALID_PERMIT_ACTIVITY','ADDRESS_CHANGED',
                               'BUSINESS_ENDED','NEW_HOUSEHOLD')),
    CONSTRAINT CK_TaxReferrals_SourceType
        CHECK (source_type IN ('VIOLATION','PERMIT_SCAN','ADDRESS_CHANGE','CONTRACT','VENDOR')),
    CONSTRAINT CK_TaxReferrals_Status
        CHECK (referral_status IN ('PENDING','REPORTED','DISMISSED')),
    CONSTRAINT CK_TaxReferrals_Handled
        CHECK (referral_status = 'PENDING' OR handled_at IS NOT NULL),
    CONSTRAINT CK_TaxReferrals_DismissNote
        CHECK (referral_status <> 'DISMISSED' OR handling_note IS NOT NULL),
    CONSTRAINT FK_TaxReferrals_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_TaxReferrals_Vendor
        FOREIGN KEY (vendor_id) REFERENCES Vendors(vendor_id),
    CONSTRAINT FK_TaxReferrals_HandledBy
        FOREIGN KEY (handled_by) REFERENCES UserAccounts(user_id)
);
CREATE INDEX IX_TaxReferrals_Ward_Status ON TaxReferrals(ward_unit_id, referral_status);

-- A message the ward sent to its households about tax, kept so the ward can see what it has
-- already told them. Recipients get an ordinary notification.
CREATE TABLE TaxAnnouncements (
    announcement_id   BIGINT IDENTITY(1,1)  PRIMARY KEY,
    ward_unit_id      INT                   NOT NULL,
    ward_unit_type    AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
    segment           NVARCHAR(20)          NOT NULL,
    tax_year          INT                   NOT NULL,
    title             NVARCHAR(150)         NOT NULL,
    body              NVARCHAR(800)         NOT NULL,
    recipient_count   INT                   NOT NULL,
    created_by        BIGINT                NOT NULL,
    creator_role      AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
    created_at        DATETIME2             NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_TaxAnnouncements_Segment
        CHECK (segment IN ('ALL','NOT_FILED','NO_TAX_CODE')),
    CONSTRAINT CK_TaxAnnouncements_Recipients CHECK (recipient_count >= 0),
    CONSTRAINT FK_TaxAnnouncements_Ward
        FOREIGN KEY (ward_unit_id, ward_unit_type)
        REFERENCES AdministrativeUnits(unit_id, unit_type),
    CONSTRAINT FK_TaxAnnouncements_CreatedBy
        FOREIGN KEY (created_by, creator_role)
        REFERENCES UserAccounts(user_id, role_code)
);
CREATE INDEX IX_TaxAnnouncements_Ward ON TaxAnnouncements(ward_unit_id, created_at DESC);
GO


/* ============================================================
   13. EF MIGRATION HISTORY
   StreetBizDB is database-first: this file is the schema, EF never creates or alters it
   (docs/database.md). The rows are stamped here so EF never believes it has work to do:
   InitialBaseline has an intentionally empty Up() (the schema predates EF) and
   AddOrderStorefrontAddressSnapshot is already part of the Orders table above.
   ProductVersion must match the EF Core version in Directory.Build.props / the csproj.
   ============================================================ */
CREATE TABLE [__EFMigrationsHistory] (
    [MigrationId]    nvarchar(150) NOT NULL,
    [ProductVersion] nvarchar(32)  NOT NULL,
    CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
);
GO
INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES
    (N'20260909122414_InitialBaseline',                   N'8.0.31'),
    (N'20260919163132_AddOrderStorefrontAddressSnapshot', N'8.0.31'),
    (N'20261209090000_Form68HouseholdRegistrationData',   N'8.0.31'),
    (N'20261210090000_HouseholdEntryRoutesAndLocations',  N'8.0.31'),
    (N'20261211090000_HouseholdProcedureSteps4To10',      N'8.0.31'),
    (N'20261211120000_BusinessLineKeywords',              N'8.0.31');
GO


/* ============================================================
   Table count summary
   ------------------------------------------------------------
   1  Identity & Reference ....... 7  (AdministrativeUnits, Roles,
                                      UserAccounts, UserSessions,
                                      OtpChallenges, EmailVerifications,
                                      UserDevices)
   2  Vendor Registration ........ 24 (Vendors, BusinessRegistrations,
                                      RegistrationEvidence,
                                      BusinessRegistrationHouseholdMembers,
                                      KycVerificationResults,
                                      BusinessLineCatalog,
                                      RegistrationBusinessLines,
                                      WardRegistrationPolicies,
                                      RegistrationIdentityClaims,
                                      BusinessLocations,
                                      WorkingCalendarHolidays,
                                      RegistrationReceiptCounters,
                                      WardStaffFunctions, RegistrationReviews,
                                      SupplementRequests, WardTaxOffices,
                                      RegistrationDocuments,
                                      RegistrationChangeRequests,
                                      RegistrationHistory,
                                      VendorLevelDefinitions, VendorLevels,
                                      LevelEvents, SiteInspections,
                                      PublicNotices)
   3  Sidewalk Slot & Rental ..... 14 (PricingZones, SidewalkSlots,
                                      SlotImages, ZoneFeeComponents, ZoneStreetSegments,
                                      StreetFeatures,
                                      SlotHolds, RentalApplications,
                                      RentalContracts, DigitalPermits,
                                      SlotTransferRequests, PermitScanLogs,
                                      RenewalRequests, AddressChangeRequests)
   4  Buyer Trust & Verification . 2  (VendorComments, VendorReports)
   5  Fee, Penalty & Invoicing ... 21 (ViolationTypes, PenaltyFeeSchedules,
                                      WardCompliancePolicies, Violations,
                                      Penalties, ViolationExhibits, FeeSchedules,
                                      FeeScheduleItems, DepositRefunds,
                                      Invoices, PayeeAccounts,
                                      PaymentTransactions,
                                      PaymentCallbackEvents,
                                      PenaltyPaymentReceipts,
                                      PayeeAccountChangeRequests,
                                      TreasuryStatementImports,
                                      TreasuryStatementLines, EvidenceCaptures,
                                      PermitRevocations, SanctionComplaints,
                                      PenaltyRefunds)
   6  Platform Admin & System .... 7  (FoodCategories, Notifications,
                                      AuditLogs, AIAssistanceLogs,
                                      ReportExports, PersonalDataAccessLogs,
                                      ConsentRecords)
                                      -- FoodCategories is shared with Phase 2 menus/search
   7  Phase 2 Marketplace ........ 18 (Storefronts, StorefrontBusinessHours,
                                      MenuItems, MenuItemPriceHistory,
                                      FoodSafetyApplications,
                                      FoodSafetyApplicationItems,
                                      FoodSafetyEvidence, ShoppingCarts,
                                      ShoppingCartItems, Orders, OrderItems,
                                      OrderStatusHistory, Reviews, Complaints,
                                      RefundTransactions, ChatConversations,
                                      ChatMessages, ReportedContent)
   11 Assistant Persistence ...... 5  (ChatbotConversations, ChatbotMessages,
                                      ChatbotAudits, ChatbotLearnedRoutes,
                                      ChatbotKnowledgeChunks)
   12 Household Tax Support ...... 7  (TaxPolicies, TaxIndustryRates,
                                      VendorTaxProfiles, RevenueEntries,
                                      TaxDeclarations, TaxReferrals,
                                      TaxAnnouncements)
   ------------------------------------------------------------
   TOTAL: 105 tables (plus __EFMigrationsHistory), 10 triggers, 2 views
   (counted on a database built from this file, 2026-12-13)

   Use-case coverage: the 70 Core and 31 Phase 2 use cases of the actor
   specification. AIAssistanceLogs backs AIC-01 (document check), AIC-02
   (inspection-photo encroachment), AIC-03 (penalty-schedule suggestion),
   AIC-04 (proposed-slot feasibility), AIC-06 (geofence drift) and AIC-07
   (zone price suggestion) -- all outside that use-case list, since it only
   covers Core/Phase 2, not the AI Core Extension. RegistrationEvidence.
   ocr_extracted_data and VendorReports.ai_extracted_location are also part
   of that AI extension and have no separate use case of their own.
   ============================================================ */
