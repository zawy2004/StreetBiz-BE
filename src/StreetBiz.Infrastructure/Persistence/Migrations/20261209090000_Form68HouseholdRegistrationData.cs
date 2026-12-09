using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StreetBiz.Infrastructure.Persistence.Migrations;

/// <summary>
/// Mẫu số 1 Phụ lục II, Thông tư 68/2025/TT-BTC: the registration fields the form asks for, the
/// members table including the household head, the business-line catalogue and a registration's
/// business lines, and the ward's registration policy. Brings a database built from the schema
/// script before 2026-12-09 to the current script; a database built from the current script
/// already has all of it (and the history stamp), and every step is guarded so it is a no-op there.
///
/// Statements that name a column or table this migration creates run through EXEC, so the batch
/// compiles before they exist (also in an idempotent script).
/// </summary>
public partial class Form68HouseholdRegistrationData : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // ---- BusinessRegistrations: the new columns ----
        migrationBuilder.Sql("""
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'registration_form') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD registration_form NVARCHAR(20) NOT NULL
                    CONSTRAINT DF_BusinessRegistrations_RegistrationForm DEFAULT ''INDIVIDUAL'';');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'business_name_foreign') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD business_name_foreign NVARCHAR(180) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'business_name_short') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD business_name_short NVARCHAR(60) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'hq_phone') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD hq_phone VARCHAR(20) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'no_fixed_location') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD no_fixed_location BIT NOT NULL
                    CONSTRAINT DF_BusinessRegistrations_NoFixedLocation DEFAULT 0;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'current_address') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD current_address NVARCHAR(300) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'id_expiry_date') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD id_expiry_date DATE NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'tax_notice_address') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD tax_notice_address NVARCHAR(300) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'vat_method') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD vat_method NVARCHAR(20) NOT NULL
                    CONSTRAINT DF_BusinessRegistrations_VatMethod DEFAULT ''DECLARATION'';');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'commit_data_sharing_at') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD commit_data_sharing_at DATETIME2 NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'commit_eligibility_at') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD commit_eligibility_at DATETIME2 NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'commit_premises_at') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD commit_premises_at DATETIME2 NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'commit_truthful_at') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD commit_truthful_at DATETIME2 NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'ethnicity_consent_at') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD ethnicity_consent_at DATETIME2 NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'id_image_consent_at') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD id_image_consent_at DATETIME2 NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'ocr_confirmed_at') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD ocr_confirmed_at DATETIME2 NULL;');
            """);

        // Existing rows: an itinerant never trades at its registered address; the old contact
        // address is where the owner lives; members on file mean the household registered together.
        migrationBuilder.Sql("""
            EXEC(N'UPDATE dbo.BusinessRegistrations SET no_fixed_location = 1
                  WHERE vendor_type = ''ITINERANT'' AND no_fixed_location = 0;');
            EXEC(N'UPDATE dbo.BusinessRegistrations SET current_address = contact_address
                  WHERE current_address IS NULL AND contact_address IS NOT NULL;');
            EXEC(N'UPDATE r SET registration_form = ''HOUSEHOLD''
                  FROM dbo.BusinessRegistrations AS r
                  WHERE r.registration_form = ''INDIVIDUAL''
                    AND EXISTS (SELECT 1 FROM dbo.BusinessRegistrationHouseholdMembers AS m
                                WHERE m.registration_id = r.registration_id);');

            IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_RegistrationForm', N'C') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_RegistrationForm
                    CHECK (registration_form IN (''INDIVIDUAL'',''HOUSEHOLD''));');
            IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_VatMethod', N'C') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_VatMethod
                    CHECK (vat_method IN (''DECLARATION'',''PRESUMPTIVE''));');
            IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_ItinerantNoFixedLocation', N'C') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_ItinerantNoFixedLocation
                    CHECK (vendor_type <> ''ITINERANT'' OR no_fixed_location = 1);');
            """);

        // ---- Household members: the new columns, and the household head listed among them ----
        migrationBuilder.Sql("""
            IF COL_LENGTH(N'dbo.BusinessRegistrationHouseholdMembers', N'gender') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrationHouseholdMembers ADD gender NVARCHAR(10) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrationHouseholdMembers', N'nationality') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrationHouseholdMembers ADD nationality NVARCHAR(50) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrationHouseholdMembers', N'ethnicity') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrationHouseholdMembers ADD ethnicity NVARCHAR(50) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrationHouseholdMembers', N'permanent_address') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrationHouseholdMembers ADD permanent_address NVARCHAR(300) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrationHouseholdMembers', N'current_address') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrationHouseholdMembers ADD current_address NVARCHAR(300) NULL;');
            IF COL_LENGTH(N'dbo.BusinessRegistrationHouseholdMembers', N'is_owner') IS NULL
                EXEC(N'ALTER TABLE dbo.BusinessRegistrationHouseholdMembers ADD is_owner BIT NOT NULL
                    CONSTRAINT DF_HouseholdMembers_IsOwner DEFAULT 0;');
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HouseholdMembers_OneOwner'
                           AND object_id = OBJECT_ID(N'dbo.BusinessRegistrationHouseholdMembers'))
                EXEC(N'CREATE UNIQUE INDEX UX_HouseholdMembers_OneOwner
                    ON dbo.BusinessRegistrationHouseholdMembers(registration_id) WHERE is_owner = 1;');

            -- Mẫu số 1, ghi chú 5: a household registered together lists its head among the members.
            EXEC(N'INSERT INTO dbo.BusinessRegistrationHouseholdMembers
                    (registration_id, full_name, date_of_birth, id_number, relationship_to_owner,
                     gender, nationality, ethnicity, permanent_address, current_address, is_owner)
                  SELECT r.registration_id, COALESCE(u.full_name, N''Chủ hộ''), r.owner_date_of_birth, r.id_number,
                         N''Chủ hộ'', r.owner_gender, r.owner_nationality, r.owner_ethnicity,
                         r.permanent_address, r.current_address, 1
                  FROM dbo.BusinessRegistrations AS r
                  INNER JOIN dbo.Vendors AS v ON v.vendor_id = r.vendor_id
                  LEFT JOIN dbo.UserAccounts AS u ON u.user_id = v.user_id
                  WHERE r.registration_form = ''HOUSEHOLD''
                    AND NOT EXISTS (SELECT 1 FROM dbo.BusinessRegistrationHouseholdMembers AS m
                                    WHERE m.registration_id = r.registration_id AND m.is_owner = 1);');
            """);

        // ---- The business-line catalogue (Quyết định 27/2018/QĐ-TTg), as in the schema script ----
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'dbo.BusinessLineCatalog', N'U') IS NULL
                EXEC(N'CREATE TABLE dbo.BusinessLineCatalog (
                    code             CHAR(4)        NOT NULL PRIMARY KEY,
                    name             NVARCHAR(300)  NOT NULL,
                    is_conditional   BIT            NOT NULL CONSTRAINT DF_BusinessLineCatalog_Conditional DEFAULT 0,
                    is_food_related  BIT            NOT NULL CONSTRAINT DF_BusinessLineCatalog_Food DEFAULT 0,
                    CONSTRAINT CK_BusinessLineCatalog_Code CHECK (code LIKE ''[0-9][0-9][0-9][0-9]''));');

            EXEC(N'INSERT INTO dbo.BusinessLineCatalog (code, name, is_conditional, is_food_related)
                  SELECT s.code, s.name, s.is_conditional, s.is_food_related
                  FROM (VALUES
                    (''1071'', N''Sản xuất các loại bánh từ bột'', 0, 1),
                    (''1074'', N''Sản xuất mì ống, mỳ sợi và sản phẩm tương tự'', 0, 1),
                    (''1075'', N''Sản xuất món ăn, thức ăn chế biến sẵn'', 0, 1),
                    (''1079'', N''Sản xuất thực phẩm khác chưa được phân vào đâu'', 0, 1),
                    (''4711'', N''Bán lẻ lương thực, thực phẩm, đồ uống, thuốc lá, thuốc lào chiếm tỷ trọng lớn trong các cửa hàng kinh doanh tổng hợp'', 0, 1),
                    (''4721'', N''Bán lẻ lương thực trong các cửa hàng chuyên doanh'', 0, 1),
                    (''4722'', N''Bán lẻ thực phẩm trong các cửa hàng chuyên doanh'', 0, 1),
                    (''4723'', N''Bán lẻ đồ uống trong các cửa hàng chuyên doanh'', 0, 1),
                    (''4724'', N''Bán lẻ sản phẩm thuốc lá, thuốc lào trong các cửa hàng chuyên doanh'', 1, 0),
                    (''4781'', N''Bán lẻ lương thực, thực phẩm, đồ uống, thuốc lá, thuốc lào lưu động hoặc tại chợ'', 0, 1),
                    (''5610'', N''Nhà hàng và các dịch vụ ăn uống phục vụ lưu động'', 0, 1),
                    (''5621'', N''Cung cấp dịch vụ ăn uống theo hợp đồng không thường xuyên với khách hàng'', 0, 1),
                    (''5629'', N''Dịch vụ ăn uống khác'', 0, 1),
                    (''5630'', N''Dịch vụ phục vụ đồ uống'', 0, 1)
                  ) AS s(code, name, is_conditional, is_food_related)
                  WHERE NOT EXISTS (SELECT 1 FROM dbo.BusinessLineCatalog AS c WHERE c.code = s.code);');
            """);

        // ---- A registration's business lines; the old single line becomes the main one ----
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'dbo.RegistrationBusinessLines', N'U') IS NULL
            BEGIN
                EXEC(N'CREATE TABLE dbo.RegistrationBusinessLines (
                    line_id          BIGINT IDENTITY(1,1) PRIMARY KEY,
                    registration_id  BIGINT         NOT NULL
                        CONSTRAINT FK_RegistrationBusinessLines_Registration
                        REFERENCES dbo.BusinessRegistrations(registration_id) ON DELETE CASCADE,
                    line_code        CHAR(4)        NULL
                        CONSTRAINT FK_RegistrationBusinessLines_Catalog REFERENCES dbo.BusinessLineCatalog(code),
                    line_name        NVARCHAR(300)  NOT NULL,
                    is_main          BIT            NOT NULL CONSTRAINT DF_RegistrationBusinessLines_IsMain DEFAULT 0,
                    created_at       DATETIME2      NOT NULL CONSTRAINT DF_RegistrationBusinessLines_CreatedAt DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT CK_RegistrationBusinessLines_MainHasCode CHECK (is_main = 0 OR line_code IS NOT NULL));');
                EXEC(N'CREATE UNIQUE INDEX UX_RegistrationBusinessLines_OneMain
                    ON dbo.RegistrationBusinessLines(registration_id) WHERE is_main = 1;');
                EXEC(N'CREATE INDEX IX_RegistrationBusinessLines_Registration ON dbo.RegistrationBusinessLines(registration_id);');
            END;

            -- A code that is not a level-4 code in the catalogue cannot be the main line; the line is
            -- kept without it, and HKD-06 asks for one when the file is next submitted.
            EXEC(N'INSERT INTO dbo.RegistrationBusinessLines (registration_id, line_code, line_name, is_main)
                  SELECT r.registration_id, c.code, r.business_line, CASE WHEN c.code IS NULL THEN 0 ELSE 1 END
                  FROM dbo.BusinessRegistrations AS r
                  LEFT JOIN dbo.BusinessLineCatalog AS c ON c.code = LTRIM(RTRIM(r.business_line_code))
                  WHERE r.business_line IS NOT NULL AND LTRIM(RTRIM(r.business_line)) <> N''''
                    AND NOT EXISTS (SELECT 1 FROM dbo.RegistrationBusinessLines AS l
                                    WHERE l.registration_id = r.registration_id);');
            """);

        // ---- The ward's registration policy ----
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'dbo.WardRegistrationPolicies', N'U') IS NULL
                EXEC(N'CREATE TABLE dbo.WardRegistrationPolicies (
                    ward_unit_id           INT             NOT NULL PRIMARY KEY,
                    ward_unit_type         AS CAST(N''WARD'' AS NVARCHAR(20)) PERSISTED,
                    enforce_form68         BIT             NOT NULL CONSTRAINT DF_WardRegistrationPolicies_Enforce DEFAULT 0,
                    allow_presumptive_vat  BIT             NOT NULL CONSTRAINT DF_WardRegistrationPolicies_Presumptive DEFAULT 0,
                    forbidden_name_words   NVARCHAR(1000)  NULL,
                    updated_by             BIGINT          NULL
                        CONSTRAINT FK_WardRegistrationPolicies_UpdatedBy REFERENCES dbo.UserAccounts(user_id),
                    updated_at             DATETIME2       NOT NULL CONSTRAINT DF_WardRegistrationPolicies_UpdatedAt DEFAULT (SYSUTCDATETIME()),
                    CONSTRAINT FK_WardRegistrationPolicies_Ward
                        FOREIGN KEY (ward_unit_id, ward_unit_type)
                        REFERENCES dbo.AdministrativeUnits(unit_id, unit_type));');
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            IF OBJECT_ID(N'dbo.WardRegistrationPolicies', N'U') IS NOT NULL DROP TABLE dbo.WardRegistrationPolicies;
            IF OBJECT_ID(N'dbo.RegistrationBusinessLines', N'U') IS NOT NULL DROP TABLE dbo.RegistrationBusinessLines;
            IF OBJECT_ID(N'dbo.BusinessLineCatalog', N'U') IS NOT NULL DROP TABLE dbo.BusinessLineCatalog;

            IF COL_LENGTH(N'dbo.BusinessRegistrationHouseholdMembers', N'is_owner') IS NOT NULL
            BEGIN
                -- The household head was added as a member by Up; the registration still holds the owner.
                EXEC(N'DELETE FROM dbo.BusinessRegistrationHouseholdMembers WHERE is_owner = 1;');
                IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_HouseholdMembers_OneOwner')
                    DROP INDEX UX_HouseholdMembers_OneOwner ON dbo.BusinessRegistrationHouseholdMembers;
                ALTER TABLE dbo.BusinessRegistrationHouseholdMembers DROP CONSTRAINT DF_HouseholdMembers_IsOwner;
                ALTER TABLE dbo.BusinessRegistrationHouseholdMembers
                    DROP COLUMN gender, nationality, ethnicity, permanent_address, current_address, is_owner;
            END;

            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'registration_form') IS NOT NULL
            BEGIN
                ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT
                    CK_BusinessRegistrations_RegistrationForm, CK_BusinessRegistrations_VatMethod,
                    CK_BusinessRegistrations_ItinerantNoFixedLocation,
                    DF_BusinessRegistrations_RegistrationForm, DF_BusinessRegistrations_NoFixedLocation,
                    DF_BusinessRegistrations_VatMethod;
                ALTER TABLE dbo.BusinessRegistrations DROP COLUMN
                    registration_form, business_name_foreign, business_name_short, hq_phone, no_fixed_location,
                    current_address, id_expiry_date, tax_notice_address, vat_method,
                    commit_data_sharing_at, commit_eligibility_at, commit_premises_at, commit_truthful_at,
                    ethnicity_consent_at, id_image_consent_at, ocr_confirmed_at;
            END;
            """);
    }
}
