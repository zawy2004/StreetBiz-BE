using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace StreetBiz.Infrastructure.Persistence.Migrations;

/// <summary>
/// Bước 2 -- BR-06 under Nghị định 168/2025: one live household business per account and one
/// identification number in one live registration nationwide; several trading points are business
/// locations of the one household. Adds the three entry routes (existing certificate, new
/// registration, exempt itinerant seller), the TERMINATED status, BusinessLocations, the identity
/// lock table, and the location an adjacent-slot application or an address change belongs to.
///
/// Data already in the database is brought in line before the unique indexes are created: an
/// account with several live files keeps one (an approved one first, then the oldest); another
/// approved file of that account becomes a business location of the kept one, its storefronts,
/// applications, address changes and slot holds following it; every other extra file is
/// withdrawn with a note. Every step is guarded, so the migration is a no-op on a database built
/// from the current schema script, and it can be re-run.
///
/// Statements that name a column or table this migration creates run through EXEC, so the batch
/// compiles before they exist (also in an idempotent script).
/// </summary>
public partial class HouseholdEntryRoutesAndLocations : Migration
{
    private const string Live =
        "registration_status NOT IN ('REJECTED','WITHDRAWN','TERMINATED')";

    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        // ---- BusinessRegistrations: the entry route and its fields ----
        migrationBuilder.Sql($"""
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'entry_route') IS NULL
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD entry_route NVARCHAR(30) NOT NULL CONSTRAINT DF_BusinessRegistrations_EntryRoute DEFAULT 'NEW_REGISTRATION';")}
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'household_business_code') IS NULL
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD household_business_code NVARCHAR(30) NULL;")}
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'existing_certificate_issued_on') IS NULL
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD existing_certificate_issued_on DATE NULL;")}
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'existing_certificate_issuer') IS NULL
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD existing_certificate_issuer NVARCHAR(150) NULL;")}
            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'low_income_declared_at') IS NULL
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD low_income_declared_at DATETIME2 NULL;")}
            IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_EntryRoute', N'C') IS NULL
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_EntryRoute CHECK (entry_route IN ('EXISTING_CERTIFICATE','NEW_REGISTRATION','EXEMPT_ITINERANT'));")}
            IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_ExemptIsItinerant', N'C') IS NULL
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_ExemptIsItinerant CHECK (entry_route <> 'EXEMPT_ITINERANT' OR vendor_type = 'ITINERANT');")}
            """);

        // ---- TERMINATED: a household business that has stopped (no workflow reaches it yet) ----
        migrationBuilder.Sql($"""
            IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
                           WHERE name = N'CK_BusinessRegistrations_Status' AND definition LIKE N'%TERMINATED%')
            BEGIN
                IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_Status', N'C') IS NOT NULL
                    ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT CK_BusinessRegistrations_Status;
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_Status CHECK (registration_status IN ('DRAFT','SUBMITTED','UNDER_REVIEW','MORE_INFORMATION_REQUIRED','APPROVED','REJECTED','WITHDRAWN','TERMINATED'));")}
            END;
            IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
                           WHERE name = N'CK_BusinessRegistrations_Certificate' AND definition LIKE N'%TERMINATED%')
            BEGIN
                IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_Certificate', N'C') IS NOT NULL
                    ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT CK_BusinessRegistrations_Certificate;
                {Exec("ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_Certificate CHECK ((certificate_number IS NULL AND certificate_issued_at IS NULL) OR (certificate_number IS NOT NULL AND certificate_issued_at IS NOT NULL AND registration_status IN ('APPROVED','WITHDRAWN','TERMINATED')));")}
            END;
            IF NOT EXISTS (SELECT 1 FROM sys.check_constraints
                           WHERE name = N'CK_RegistrationEvidence_Type' AND definition LIKE N'%BUSINESS_CERTIFICATE%')
            BEGIN
                IF OBJECT_ID(N'dbo.CK_RegistrationEvidence_Type', N'C') IS NOT NULL
                    ALTER TABLE dbo.RegistrationEvidence DROP CONSTRAINT CK_RegistrationEvidence_Type;
                {Exec("ALTER TABLE dbo.RegistrationEvidence ADD CONSTRAINT CK_RegistrationEvidence_Type CHECK (evidence_type IN ('IDENTITY_DOCUMENT','IDENTITY_DOCUMENT_BACK','PORTRAIT_SELFIE','BUSINESS_LICENSE','ADDRESS_PROOF','OTHER','HOUSEHOLD_MEMBER_ID','HOUSEHOLD_MEETING_MINUTES','HOUSEHOLD_AUTHORIZATION','BUSINESS_CERTIFICATE'));")}
            END;
            """);

        // ---- The BR-06 identity lock and the business locations ----
        migrationBuilder.Sql($"""
            IF OBJECT_ID(N'dbo.RegistrationIdentityClaims', N'U') IS NULL
            BEGIN
                {Exec("""
                    CREATE TABLE dbo.RegistrationIdentityClaims (
                        id_number        NVARCHAR(12)   NOT NULL CONSTRAINT PK_RegistrationIdentityClaims PRIMARY KEY,
                        registration_id  BIGINT         NOT NULL
                            CONSTRAINT FK_RegistrationIdentityClaims_Registration
                            REFERENCES dbo.BusinessRegistrations(registration_id) ON DELETE CASCADE,
                        claimed_at       DATETIME2      NOT NULL CONSTRAINT DF_RegistrationIdentityClaims_ClaimedAt DEFAULT (SYSUTCDATETIME()));
                    """)}
                {Exec("CREATE INDEX IX_RegistrationIdentityClaims_Registration ON dbo.RegistrationIdentityClaims(registration_id);")}
            END;
            IF OBJECT_ID(N'dbo.BusinessLocations', N'U') IS NULL
            BEGIN
                {Exec("""
                    CREATE TABLE dbo.BusinessLocations (
                        location_id             BIGINT IDENTITY(1,1)  PRIMARY KEY,
                        registration_id         BIGINT                NOT NULL,
                        address                 NVARCHAR(500)         NOT NULL,
                        ward_unit_id            INT                   NOT NULL,
                        ward_unit_type          AS CAST(N'WARD' AS NVARCHAR(20)) PERSISTED,
                        latitude                DECIMAL(9,6)          NULL,
                        longitude               DECIMAL(9,6)          NULL,
                        location_status         NVARCHAR(20)          NOT NULL CONSTRAINT DF_BusinessLocations_Status DEFAULT 'PENDING',
                        is_head_office          BIT                   NOT NULL CONSTRAINT DF_BusinessLocations_HeadOffice DEFAULT 0,
                        reviewed_by             BIGINT                NULL,
                        reviewer_role           AS CAST(N'WARD_AUTHORITY' AS NVARCHAR(30)) PERSISTED,
                        review_decision_reason  NVARCHAR(500)         NULL,
                        reviewed_at             DATETIME2             NULL,
                        created_at              DATETIME2             NOT NULL CONSTRAINT DF_BusinessLocations_CreatedAt DEFAULT (SYSUTCDATETIME()),
                        CONSTRAINT CK_BusinessLocations_Status CHECK (location_status IN ('PENDING','ACTIVE','CLOSED','REJECTED')),
                        CONSTRAINT FK_BusinessLocations_Registration
                            FOREIGN KEY (registration_id) REFERENCES dbo.BusinessRegistrations(registration_id),
                        CONSTRAINT FK_BusinessLocations_Ward
                            FOREIGN KEY (ward_unit_id, ward_unit_type) REFERENCES dbo.AdministrativeUnits(unit_id, unit_type),
                        CONSTRAINT FK_BusinessLocations_Reviewer
                            FOREIGN KEY (reviewed_by, reviewer_role) REFERENCES dbo.UserAccounts(user_id, role_code));
                    """)}
                {Exec("CREATE INDEX IX_BusinessLocations_Registration ON dbo.BusinessLocations(registration_id);")}
                {Exec("CREATE INDEX IX_BusinessLocations_WardStatus ON dbo.BusinessLocations(ward_unit_id, location_status);")}
                {Exec("CREATE UNIQUE INDEX UX_BusinessLocations_OneHeadOffice ON dbo.BusinessLocations(registration_id) WHERE is_head_office = 1;")}
            END;
            """);

        // ---- Applications and address changes name a location ----
        migrationBuilder.Sql($"""
            IF COL_LENGTH(N'dbo.RentalApplications', N'location_id') IS NULL
                {Exec("ALTER TABLE dbo.RentalApplications ADD location_id BIGINT NULL CONSTRAINT FK_RentalApplications_Location REFERENCES dbo.BusinessLocations(location_id);")}
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RentalApplications_Location'
                           AND object_id = OBJECT_ID(N'dbo.RentalApplications'))
                {Exec("CREATE INDEX IX_RentalApplications_Location ON dbo.RentalApplications(location_id);")}
            IF COL_LENGTH(N'dbo.AddressChangeRequests', N'location_id') IS NULL
                {Exec("ALTER TABLE dbo.AddressChangeRequests ADD location_id BIGINT NULL CONSTRAINT FK_AddressChangeRequests_Location REFERENCES dbo.BusinessLocations(location_id);")}
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AddressChangeRequests_Location'
                           AND object_id = OBJECT_ID(N'dbo.AddressChangeRequests'))
                {Exec("CREATE INDEX IX_AddressChangeRequests_Location ON dbo.AddressChangeRequests(location_id);")}
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UQ_AddressChangeRequests_OpenPerRegistration'
                       AND object_id = OBJECT_ID(N'dbo.AddressChangeRequests'))
                DROP INDEX UQ_AddressChangeRequests_OpenPerRegistration ON dbo.AddressChangeRequests;
            """);

        // ---- Storefronts: one per contract; a registration may have several ----
        migrationBuilder.Sql($"""
            IF OBJECT_ID(N'dbo.UQ_Storefronts_Registration', N'UQ') IS NOT NULL
                ALTER TABLE dbo.Storefronts DROP CONSTRAINT UQ_Storefronts_Registration;
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Storefronts_Registration'
                           AND object_id = OBJECT_ID(N'dbo.Storefronts'))
                {Exec("CREATE INDEX IX_Storefronts_Registration ON dbo.Storefronts(registration_id);")}
            """);

        // ---- Bring the data in line with BR-06 (first run only: before the unique index exists) ----
        migrationBuilder.Sql($"""
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BusinessRegistrations_OneLivePerVendor'
                           AND object_id = OBJECT_ID(N'dbo.BusinessRegistrations'))
            {Exec($"""
                SET NOCOUNT ON;
                DECLARE @ranked TABLE (registration_id BIGINT PRIMARY KEY, keeper_id BIGINT NOT NULL, rn INT NOT NULL);
                INSERT INTO @ranked (registration_id, keeper_id, rn)
                SELECT registration_id,
                       FIRST_VALUE(registration_id) OVER (PARTITION BY vendor_id
                           ORDER BY CASE WHEN registration_status = 'APPROVED' THEN 0 ELSE 1 END, created_at, registration_id),
                       ROW_NUMBER() OVER (PARTITION BY vendor_id
                           ORDER BY CASE WHEN registration_status = 'APPROVED' THEN 0 ELSE 1 END, created_at, registration_id)
                FROM dbo.BusinessRegistrations WHERE {Live};

                -- An extra approved storefront file becomes a business location of the kept file.
                DECLARE @moved TABLE (from_id BIGINT PRIMARY KEY, location_id BIGINT NOT NULL);
                MERGE dbo.BusinessLocations AS target
                USING (SELECT x.registration_id AS from_id, k.keeper_id, r.declared_address, r.ward_unit_id,
                              r.address_latitude, r.address_longitude, r.reviewed_at
                       FROM @ranked AS x
                       JOIN @ranked AS k ON k.registration_id = x.registration_id
                       JOIN dbo.BusinessRegistrations AS r ON r.registration_id = x.registration_id
                       WHERE x.rn > 1 AND r.registration_status = 'APPROVED'
                         AND r.vendor_type = 'FIXED_STOREFRONT' AND r.declared_address IS NOT NULL) AS src
                ON 1 = 0
                WHEN NOT MATCHED THEN
                    INSERT (registration_id, address, ward_unit_id, latitude, longitude, location_status, is_head_office, reviewed_at)
                    VALUES (src.keeper_id, src.declared_address, src.ward_unit_id, src.address_latitude, src.address_longitude,
                            'ACTIVE', 0, src.reviewed_at)
                OUTPUT src.from_id, inserted.location_id INTO @moved (from_id, location_id);

                -- What an extra approved file trades with follows it to the kept file.
                UPDATE s SET registration_id = x.keeper_id
                FROM dbo.Storefronts AS s
                JOIN @ranked AS x ON x.registration_id = s.registration_id AND x.rn > 1
                JOIN dbo.BusinessRegistrations AS r ON r.registration_id = x.registration_id AND r.registration_status = 'APPROVED';
                UPDATE a SET registration_id = x.keeper_id, location_id = COALESCE(m.location_id, a.location_id)
                FROM dbo.RentalApplications AS a
                JOIN @ranked AS x ON x.registration_id = a.registration_id AND x.rn > 1
                JOIN dbo.BusinessRegistrations AS r ON r.registration_id = x.registration_id AND r.registration_status = 'APPROVED'
                LEFT JOIN @moved AS m ON m.from_id = x.registration_id;
                UPDATE c SET registration_id = x.keeper_id, location_id = COALESCE(m.location_id, c.location_id)
                FROM dbo.AddressChangeRequests AS c
                JOIN @ranked AS x ON x.registration_id = c.registration_id AND x.rn > 1
                JOIN dbo.BusinessRegistrations AS r ON r.registration_id = x.registration_id AND r.registration_status = 'APPROVED'
                LEFT JOIN @moved AS m ON m.from_id = x.registration_id;
                UPDATE h SET registration_id = x.keeper_id
                FROM dbo.SlotHolds AS h
                JOIN @ranked AS x ON x.registration_id = h.registration_id AND x.rn > 1;

                UPDATE r SET registration_status = 'WITHDRAWN',
                             review_decision_reason = LEFT(CONCAT(N'BR-06 (Nghị định 168/2025): mỗi tài khoản chỉ còn một hồ sơ còn hiệu lực; gộp vào hồ sơ #',
                                 x.keeper_id, CASE WHEN m.location_id IS NULL THEN N'.' ELSE CONCAT(N' thành địa điểm kinh doanh #', m.location_id, N'.') END), 500)
                FROM dbo.BusinessRegistrations AS r
                JOIN @ranked AS x ON x.registration_id = r.registration_id AND x.rn > 1
                LEFT JOIN @moved AS m ON m.from_id = x.registration_id;

                -- An approved storefront household's head office.
                INSERT INTO dbo.BusinessLocations (registration_id, address, ward_unit_id, latitude, longitude, location_status, is_head_office, reviewed_at)
                SELECT r.registration_id, r.declared_address, r.ward_unit_id, r.address_latitude, r.address_longitude, 'ACTIVE', 1, r.reviewed_at
                FROM dbo.BusinessRegistrations AS r
                WHERE r.registration_status = 'APPROVED' AND r.vendor_type = 'FIXED_STOREFRONT' AND r.declared_address IS NOT NULL
                  AND NOT EXISTS (SELECT 1 FROM dbo.BusinessLocations AS l WHERE l.registration_id = r.registration_id AND l.is_head_office = 1);

                -- Older adjacent applications and address changes belong to the head office.
                UPDATE a SET location_id = l.location_id
                FROM dbo.RentalApplications AS a
                JOIN dbo.BusinessLocations AS l ON l.registration_id = a.registration_id AND l.is_head_office = 1
                WHERE a.location_id IS NULL AND a.application_method = 'AUTO_ADJACENT';
                UPDATE c SET location_id = l.location_id
                FROM dbo.AddressChangeRequests AS c
                JOIN dbo.BusinessLocations AS l ON l.registration_id = c.registration_id AND l.is_head_office = 1
                WHERE c.location_id IS NULL;

                -- Claims: a number shared by several live files goes to the approved, then the oldest one;
                -- the others are stopped at their next filing or approval (HKD-03).
                INSERT INTO dbo.RegistrationIdentityClaims (id_number, registration_id)
                SELECT id_number, registration_id
                FROM (SELECT p.id_number, p.registration_id,
                             ROW_NUMBER() OVER (PARTITION BY p.id_number
                                 ORDER BY CASE WHEN p.registration_status = 'APPROVED' THEN 0 ELSE 1 END, p.created_at, p.registration_id) AS rn
                      FROM (SELECT LTRIM(RTRIM(r.id_number)) AS id_number, r.registration_id, r.registration_status, r.created_at
                            FROM dbo.BusinessRegistrations AS r WHERE r.{Live}
                            UNION
                            SELECT LTRIM(RTRIM(m.id_number)), r.registration_id, r.registration_status, r.created_at
                            FROM dbo.BusinessRegistrationHouseholdMembers AS m
                            JOIN dbo.BusinessRegistrations AS r ON r.registration_id = m.registration_id
                            WHERE r.{Live}) AS p
                      WHERE p.id_number IS NOT NULL AND p.id_number <> N'') AS ranked
                WHERE ranked.rn = 1
                  AND NOT EXISTS (SELECT 1 FROM dbo.RegistrationIdentityClaims AS c WHERE c.id_number = ranked.id_number);
                """)}
            """);

        // ---- The unique indexes, now that the data fits them ----
        migrationBuilder.Sql($"""
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BusinessRegistrations_OneLivePerVendor'
                           AND object_id = OBJECT_ID(N'dbo.BusinessRegistrations'))
                {Exec("CREATE UNIQUE INDEX UX_BusinessRegistrations_OneLivePerVendor ON dbo.BusinessRegistrations(vendor_id) WHERE registration_status <> 'REJECTED' AND registration_status <> 'WITHDRAWN' AND registration_status <> 'TERMINATED';")}
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UQ_AddressChangeRequests_OpenPerLocation'
                           AND object_id = OBJECT_ID(N'dbo.AddressChangeRequests'))
                {Exec("CREATE UNIQUE INDEX UQ_AddressChangeRequests_OpenPerLocation ON dbo.AddressChangeRequests(registration_id, location_id) WHERE change_status IN ('PENDING','UNDER_REVIEW');")}
            """);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // The consolidation is not undone: withdrawn extra files stay withdrawn, and moved
        // storefronts and applications stay with the kept file.
        migrationBuilder.Sql($"""
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_BusinessRegistrations_OneLivePerVendor')
                DROP INDEX UX_BusinessRegistrations_OneLivePerVendor ON dbo.BusinessRegistrations;
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UQ_AddressChangeRequests_OpenPerLocation')
                DROP INDEX UQ_AddressChangeRequests_OpenPerLocation ON dbo.AddressChangeRequests;
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AddressChangeRequests_Location')
                DROP INDEX IX_AddressChangeRequests_Location ON dbo.AddressChangeRequests;
            IF OBJECT_ID(N'dbo.FK_AddressChangeRequests_Location', N'F') IS NOT NULL
                ALTER TABLE dbo.AddressChangeRequests DROP CONSTRAINT FK_AddressChangeRequests_Location;
            IF COL_LENGTH(N'dbo.AddressChangeRequests', N'location_id') IS NOT NULL
                ALTER TABLE dbo.AddressChangeRequests DROP COLUMN location_id;
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_RentalApplications_Location')
                DROP INDEX IX_RentalApplications_Location ON dbo.RentalApplications;
            IF OBJECT_ID(N'dbo.FK_RentalApplications_Location', N'F') IS NOT NULL
                ALTER TABLE dbo.RentalApplications DROP CONSTRAINT FK_RentalApplications_Location;
            IF COL_LENGTH(N'dbo.RentalApplications', N'location_id') IS NOT NULL
                ALTER TABLE dbo.RentalApplications DROP COLUMN location_id;
            IF OBJECT_ID(N'dbo.BusinessLocations', N'U') IS NOT NULL DROP TABLE dbo.BusinessLocations;
            IF OBJECT_ID(N'dbo.RegistrationIdentityClaims', N'U') IS NOT NULL DROP TABLE dbo.RegistrationIdentityClaims;

            -- Back to one open address change per registration, where the data still fits it.
            IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UQ_AddressChangeRequests_OpenPerRegistration')
               AND NOT EXISTS (SELECT registration_id FROM dbo.AddressChangeRequests
                               WHERE change_status IN ('PENDING','UNDER_REVIEW')
                               GROUP BY registration_id HAVING COUNT(*) > 1)
                {Exec("CREATE UNIQUE INDEX UQ_AddressChangeRequests_OpenPerRegistration ON dbo.AddressChangeRequests(registration_id) WHERE change_status IN ('PENDING','UNDER_REVIEW');")}

            -- Back to one storefront per registration, where the data still fits it.
            IF EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_Storefronts_Registration')
                DROP INDEX IX_Storefronts_Registration ON dbo.Storefronts;
            IF OBJECT_ID(N'dbo.UQ_Storefronts_Registration', N'UQ') IS NULL
               AND NOT EXISTS (SELECT registration_id FROM dbo.Storefronts GROUP BY registration_id HAVING COUNT(*) > 1)
                ALTER TABLE dbo.Storefronts ADD CONSTRAINT UQ_Storefronts_Registration UNIQUE (registration_id);

            -- The old checks: a terminated file reads as withdrawn, a certificate photo as "other".
            IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_RegistrationEvidence_Type' AND definition LIKE N'%BUSINESS_CERTIFICATE%')
            BEGIN
                ALTER TABLE dbo.RegistrationEvidence DROP CONSTRAINT CK_RegistrationEvidence_Type;
                UPDATE dbo.RegistrationEvidence SET evidence_type = 'OTHER' WHERE evidence_type = 'BUSINESS_CERTIFICATE';
                ALTER TABLE dbo.RegistrationEvidence ADD CONSTRAINT CK_RegistrationEvidence_Type CHECK (evidence_type IN ('IDENTITY_DOCUMENT','IDENTITY_DOCUMENT_BACK','PORTRAIT_SELFIE','BUSINESS_LICENSE','ADDRESS_PROOF','OTHER','HOUSEHOLD_MEMBER_ID','HOUSEHOLD_MEETING_MINUTES','HOUSEHOLD_AUTHORIZATION'));
            END;
            IF EXISTS (SELECT 1 FROM sys.check_constraints WHERE name = N'CK_BusinessRegistrations_Status' AND definition LIKE N'%TERMINATED%')
            BEGIN
                ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT CK_BusinessRegistrations_Status;
                ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT CK_BusinessRegistrations_Certificate;
                UPDATE dbo.BusinessRegistrations SET registration_status = 'WITHDRAWN' WHERE registration_status = 'TERMINATED';
                ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_Status CHECK (registration_status IN ('DRAFT','SUBMITTED','UNDER_REVIEW','MORE_INFORMATION_REQUIRED','APPROVED','REJECTED','WITHDRAWN'));
                ALTER TABLE dbo.BusinessRegistrations ADD CONSTRAINT CK_BusinessRegistrations_Certificate CHECK ((certificate_number IS NULL AND certificate_issued_at IS NULL) OR (certificate_number IS NOT NULL AND certificate_issued_at IS NOT NULL AND registration_status IN ('APPROVED','WITHDRAWN')));
            END;

            IF COL_LENGTH(N'dbo.BusinessRegistrations', N'entry_route') IS NOT NULL
            BEGIN
                IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_ExemptIsItinerant', N'C') IS NOT NULL
                    ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT CK_BusinessRegistrations_ExemptIsItinerant;
                IF OBJECT_ID(N'dbo.CK_BusinessRegistrations_EntryRoute', N'C') IS NOT NULL
                    ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT CK_BusinessRegistrations_EntryRoute;
                ALTER TABLE dbo.BusinessRegistrations DROP CONSTRAINT DF_BusinessRegistrations_EntryRoute;
                ALTER TABLE dbo.BusinessRegistrations DROP COLUMN
                    entry_route, household_business_code, existing_certificate_issued_on,
                    existing_certificate_issuer, low_income_declared_at;
            END;
            """);
    }

    /// <summary>Wraps one statement in EXEC(N'...'), doubling its quotes.</summary>
    private static string Exec(string sql) => $"EXEC(N'{sql.Replace("'", "''")}');";
}
