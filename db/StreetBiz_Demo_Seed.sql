/* ============================================================
   StreetBiz — demo dataset for LOCAL development

   Creates the people and the scenario: one account per role, ward configuration,
   the Bạch Đằng pilot corridor, and business registrations covering every
   status the review workflow can produce.

   Every account's password is  Password123!
   (BR-59: >= 8 chars, upper, lower, digit, symbol, no whitespace.)
   See docs/database.md for the full account list.

   The password_hash values are real BCrypt work-factor-12 hashes produced by the
   project's own hasher (src/StreetBiz.Infrastructure/Identity/PasswordHasher.cs).
   To regenerate, hash "Password123!" with BCrypt.Net-Next at work factor 12 --
   never invent a hash by hand, and never paste a plaintext password into a column.

   Idempotent: safe to run more than once. Ids are pinned with IDENTITY_INSERT so
   the scenario is stable and docs can refer to rows by number.

   Prerequisite: db/StreetBiz_SQL_Server.sql (schema + reference data: roles, wards,
   violation types). scripts/setup-local-db.ps1 runs both files in order.

   This is the only seed file: every demo row lives here, in the section for its
   subject. Section 15 is the pilot demo of four more wards (36 stalls), generated from
   rows the API wrote; see its header and docs/database.md for its accounts. When the schema gains a column that demo rows should fill, put the value
   in that section's INSERT.

   Do not run against a shared or production database.
   ============================================================ */

SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
GO

IF NOT EXISTS (SELECT 1 FROM Roles) OR NOT EXISTS (SELECT 1 FROM AdministrativeUnits WHERE unit_type = 'WARD')
BEGIN
    RAISERROR(N'Reference data missing. Run db/StreetBiz_SQL_Server.sql first.', 16, 1);
    SET NOEXEC ON;
END;
GO


/* ============================================================
   1. ACCOUNTS
   One per role, plus four vendors to carry the registration scenarios.
   ward_unit_id is NULL only for the platform administrator: a WARD_AUTHORITY
   without a ward is rejected by WardActorResolver, so every officer gets one.
   WARD-13: a sanction decision is signed by the ward chairman, so each officer
   carries that title (sanction_authority_title) -- it is fixed on the account and
   never typed on the sanction form.
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM UserAccounts)
BEGIN
    SET IDENTITY_INSERT UserAccounts ON;

    INSERT INTO UserAccounts
        (user_id, phone_number, password_hash, full_name, role_code, ward_unit_id, account_status, phone_verified_at,
         sanction_authority_title)
    VALUES
        -- Platform administrator (ADM-xx). No ward: they are not a ward actor.
        ( 1, '0900000001', '$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2',
             N'Trần Quản Trị',      'PLATFORM_ADMIN', NULL, 'ACTIVE', SYSUTCDATETIME(),
             NULL),

        -- Ward officers (WARD-xx, REG-06). scripts/e2e-auth-onboarding.sh signs in as the first.
        ( 2, '0983000001', '$2a$12$Zi2yzfahgQFN8mvwwJyNr.wud3D8giLWQA7E7qXWeuILXQ0K2qvTm',
             N'Nguyễn Thị Hồng Vân', 'WARD_AUTHORITY', 10, 'ACTIVE', SYSUTCDATETIME(),
             N'Chủ tịch UBND Phường Hải Châu'),
        ( 3, '0983000002', '$2a$12$vY2IB4IXX7MGXwtZ1H0AkuJpjTTo6AUZJuLtPdBzVmQHu89gqdjMO',
             N'Trần Quốc Bảo',       'WARD_AUTHORITY', 11, 'ACTIVE', SYSUTCDATETIME(),
             N'Chủ tịch UBND Phường Thanh Khê'),
        ( 4, '0983000003', '$2a$12$kZXarpH37Bj0GR.rPlbvneEH0wrgAlJ/wZkClm.eF3eMmH2GwL0Fq',
             N'Lê Thị Minh Thu',     'WARD_AUTHORITY', 12, 'ACTIVE', SYSUTCDATETIME(),
             N'Chủ tịch UBND Phường An Hải'),

        -- Vendors (REG-xx, SIDE-xx). Each carries a different registration scenario.
        ( 5, '0905000101', '$2a$12$mUw/sNqNV5nanEk0.nVzeuXkFfbMefF568bBRklyTeaUoBCrBeVt.',
             N'Phạm Thị Lan',        'VENDOR', 10, 'ACTIVE', SYSUTCDATETIME(),
             NULL),
        ( 6, '0905000102', '$2a$12$TtGD6V0G8dFyTmbi.Mzs9.ZvGiDl2nM7KtMWI8Q8JneRojLJYC4Am',
             N'Hoàng Văn Tám',       'VENDOR', 10, 'ACTIVE', SYSUTCDATETIME(),
             NULL),
        ( 7, '0905000103', '$2a$12$KVMF6ASbLWS0UiFp2dp7i.Gq8NApv94LV8J5evGVX/rpIeOdMDc7m',
             N'Đỗ Thị Mai',          'VENDOR', 11, 'ACTIVE', SYSUTCDATETIME(),
             NULL),
        ( 8, '0905000104', '$2a$12$hRJFILqTiDNqwes4DvQ9HemEqUkA7UI7/M6tK6MBhYJl4jw08zefy',
             N'Vũ Minh Khôi',        'VENDOR', 10, 'ACTIVE', SYSUTCDATETIME(),
             NULL),
        -- BR-06 (Bước 2): one live registration per account, so the ward-queue examples that
        -- used to share accounts 6 and 8 have accounts of their own. Account 7 (0905000103) is
        -- left with no registration, ready to walk the new registration wizard.
        (53, '0905000105', '$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2',
             N'Ngô Văn Sáu',         'VENDOR', 10, 'ACTIVE', SYSUTCDATETIME(),
             NULL),
        (54, '0905000106', '$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2',
             N'Đặng Thị Hoa',        'VENDOR', 11, 'ACTIVE', SYSUTCDATETIME(),
             NULL),
        (55, '0905000107', '$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2',
             N'Bùi Văn Nam',         'VENDOR', 10, 'ACTIVE', SYSUTCDATETIME(),
             NULL),
        (56, '0905000108', '$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2',
             N'Trịnh Thị Thảo',      'VENDOR', 10, 'ACTIVE', SYSUTCDATETIME(),
             NULL),

        -- Customers (BUY-xx, DISC-xx).
        ( 9, '0905000201', '$2a$12$.ONxPZji9PcRb.t0P5Mzv.vSJZQrEX2yQ8LA29QfqDzRDAFJfFLKO',
             N'Nguyễn Khách Hàng',   'CUSTOMER', 10, 'ACTIVE', SYSUTCDATETIME(),
             NULL),
        (10, '0905000202', '$2a$12$RcLiX4dVUY9WIa80ipW22.jxVeB5pq670Iu6dajDGCZSs76Vi26Rq',
             N'Lý Thu Hà',           'CUSTOMER', 12, 'ACTIVE', SYSUTCDATETIME(),
             NULL);

    SET IDENTITY_INSERT UserAccounts OFF;
END;
GO

-- Vendors: one row per VENDOR account. The API creates this row itself during
-- registration (UserAccountRepository), so only fill the gap for seeded accounts.
IF NOT EXISTS (SELECT 1 FROM Vendors)
BEGIN
    SET IDENTITY_INSERT Vendors ON;
    INSERT INTO Vendors (vendor_id, user_id) VALUES (1, 5), (2, 6), (3, 7), (4, 8), (41, 53), (42, 54), (43, 55), (44, 56);
    SET IDENTITY_INSERT Vendors OFF;
END;
GO


/* ============================================================
   2. PLATFORM & WARD CONFIGURATION
   These carry a created_by pinned to a role by composite FK, so they cannot
   exist before the accounts above.
   ============================================================ */

-- FoodCategories.created_by must be a PLATFORM_ADMIN (FK_FoodCategories_CreatedBy).
-- The menu items in section 7 join to these by name; without them they would
-- silently insert zero rows.
IF NOT EXISTS (SELECT 1 FROM FoodCategories)
BEGIN
    SET IDENTITY_INSERT FoodCategories ON;
    -- requires_food_safety = 1: high-risk categories whose dishes need an ATTP certificate.
    INSERT INTO FoodCategories (category_id, category_name, requires_food_safety, created_by) VALUES
        ( 1, N'Món nước',          1, 1),
        ( 2, N'Cơm - Bún - Phở',   1, 1),
        ( 3, N'Bánh mì - Xôi',     1, 1),
        ( 4, N'Đồ uống',           0, 1),
        ( 5, N'Ăn vặt',            0, 1),
        ( 6, N'Chè - Tráng miệng', 0, 1),
        ( 7, N'Hải sản',           1, 1),
        ( 8, N'Đồ chay',           0, 1),
        ( 9, N'Trái cây',          0, 1),
        (10, N'Khác',              0, 1);
    SET IDENTITY_INSERT FoodCategories OFF;
END;
GO

-- WARD-03 penalty rates. One open rate per (ward, violation type) --
-- UQ_PenaltyFeeSchedules_CurrentRate enforces it via a filtered unique index.
IF NOT EXISTS (SELECT 1 FROM PenaltyFeeSchedules)
BEGIN
    -- legal_basis is item 3 ("Quy định tại") of the biên bản and the second "Căn cứ" of the decision.
    INSERT INTO PenaltyFeeSchedules (ward_unit_id, violation_type, penalty_amount, legal_basis, created_by)
    SELECT w.ward_unit_id, v.violation_type_code, v.amount, v.legal_basis, w.officer_id
    FROM (VALUES (10, CAST(2 AS BIGINT)), (11, CAST(3 AS BIGINT)), (12, CAST(4 AS BIGINT))) AS w(ward_unit_id, officer_id)
    CROSS JOIN (VALUES
        ('NO_PERMIT',             CAST(2000000 AS DECIMAL(18,0)),
            N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời một phần vỉa hè để kinh doanh mà không có giấy phép'),
        ('OUTSIDE_SLOT',           CAST( 500000 AS DECIMAL(18,0)),
            N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời vỉa hè vượt quá phạm vi, diện tích ghi trong giấy phép'),
        ('OUTSIDE_HOURS',          CAST( 500000 AS DECIMAL(18,0)),
            N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời vỉa hè không đúng thời gian ghi trong giấy phép'),
        ('BLOCK_PEDESTRIAN',       CAST(1000000 AS DECIMAL(18,0)),
            N'Nghị định 168/2024/NĐ-CP: chiếm dụng phần vỉa hè dành cho người đi bộ'),
        ('BLOCK_EMERGENCY',        CAST(3000000 AS DECIMAL(18,0)),
            N'Nghị định 106/2025/NĐ-CP: cản trở lối thoát nạn, che khuất trụ nước chữa cháy'),
        ('HYGIENE_VIOLATION',      CAST(1500000 AS DECIMAL(18,0)),
            N'Nghị định 115/2018/NĐ-CP (sửa đổi, bổ sung bởi Nghị định 124/2021/NĐ-CP): vi phạm điều kiện bảo đảm an toàn thực phẩm trong kinh doanh thức ăn đường phố'),
        ('WASTE_DISPOSAL',         CAST( 750000 AS DECIMAL(18,0)),
            N'Nghị định 45/2022/NĐ-CP: xả nước thải, đổ rác thải không đúng nơi quy định'),
        ('NOISE_VIOLATION',        CAST( 400000 AS DECIMAL(18,0)),
            N'Nghị định 144/2021/NĐ-CP: gây tiếng động lớn, ồn ào làm ảnh hưởng đến sự yên tĩnh chung'),
        ('UNAUTHORIZED_TRANSFER',  CAST(2500000 AS DECIMAL(18,0)),
            N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời vỉa hè không đúng nội dung giấy phép (người sử dụng không phải người được cấp phép)'),
        ('PERMIT_TAMPERING',       CAST(5000000 AS DECIMAL(18,0)),
            N'Nghị định 144/2021/NĐ-CP: sử dụng giấy phép giả hoặc đã bị thu hồi')
    ) AS v(violation_type_code, amount, legal_basis);
END;
GO

-- WARD-03 / WARD-12: the seven legal-citation violation types, priced per ward with the
-- Nghi dinh they come from (PenaltyFeeSchedules.legal_basis). AI only classifies a
-- violation onto one of these codes and drafts wording from legal_basis; it never
-- invents a citation. Each amount is the midpoint of the statutory bracket quoted in its
-- row (Luật XLVPHC Điều 23 khoản 4), which the officer may move within the bracket.
IF NOT EXISTS (SELECT 1 FROM PenaltyFeeSchedules WHERE violation_type = 'UNAUTHORIZED_BUSINESS_USE')
BEGIN
    INSERT INTO PenaltyFeeSchedules (ward_unit_id, violation_type, penalty_amount, legal_basis, created_by)
    SELECT w.ward_unit_id, v.violation_type_code, v.amount, v.legal_basis, w.officer_id
    FROM (VALUES (10, CAST(2 AS BIGINT)), (11, CAST(3 AS BIGINT)), (12, CAST(4 AS BIGINT))) AS w(ward_unit_id, officer_id)
    CROSS JOIN (VALUES
        ('UNAUTHORIZED_BUSINESS_USE', CAST(2500000 AS DECIMAL(18,0)),
            N'Nghị định 168/2024/NĐ-CP: sử dụng trái phép lòng đường, vỉa hè để kinh doanh dịch vụ ăn uống, bày bán hàng hóa (khung 2.000.000 - 3.000.000đ)'),
        ('EXPIRED_OR_INVALID_PERMIT', CAST(12500000 AS DECIMAL(18,0)),
            N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời lòng đường, vỉa hè không phép hoặc giấy phép hết giá trị/sai nội dung (khung 10.000.000 - 15.000.000đ)'),
        ('STREET_VENDING_RESTRICTED', CAST(225000 AS DECIMAL(18,0)),
            N'Nghị định 168/2024/NĐ-CP: bán hàng rong tại tuyến phố cấm (khung 200.000 - 250.000đ)'),
        ('HYGIENE_LITTERING',         CAST(1500000 AS DECIMAL(18,0)),
            N'Nghị định 45/2022/NĐ-CP: vứt, thải, để rác thải sinh hoạt trên vỉa hè, lòng đường (khung 1.000.000 - 2.000.000đ)'),
        ('OBSTRUCT_PUBLIC_ORDER',     CAST(4000000 AS DECIMAL(18,0)),
            N'Nghị định 144/2021/NĐ-CP: đổ rác, vật cản gây mất an ninh trật tự công cộng (khung 3.000.000 - 5.000.000đ)'),
        -- BUY-07 price complaints. Amounts are for an individual (Điều 3 khoản 4: an organisation
        -- pays double); Nghị định 114/2026/NĐ-CP changed who may fine, not Điều 13.
        ('PRICE_NOT_POSTED',          CAST(750000 AS DECIMAL(18,0)),
            N'Nghị định 87/2024/NĐ-CP, Điều 13, khoản 1, điểm a: không niêm yết giá hàng hóa, dịch vụ bằng một trong các hình thức theo quy định của pháp luật; buộc niêm yết giá theo đúng quy định (khoản 4 điểm a) (khung 500.000 - 1.000.000đ)'),
        ('PRICE_ABOVE_POSTED',        CAST(7500000 AS DECIMAL(18,0)),
            N'Nghị định 87/2024/NĐ-CP, Điều 13, khoản 2: bán cao hơn giá niêm yết hàng hóa, dịch vụ do tổ chức, cá nhân định giá; buộc trả lại cho khách hàng số tiền đã thu cao hơn giá niêm yết (khoản 4 điểm b) (khung 5.000.000 - 10.000.000đ)')
    ) AS v(violation_type_code, amount, legal_basis);
END;
GO




/* ============================================================
   3. PRICING ZONES, SLOTS AND STREET CONTEXT
   The Bạch Đằng pilot corridor (phường Hải Châu), north of the cầu Sông Hàn approach:
   BD-01..10 run up the west (building) sidewalk, BD-11..20 face them on the
   river promenade. Positions are laid on the OpenStreetMap centre line (way 1279915923),
   2 m inside the kerb. Bạch Đằng suits sidewalk vending: wide sidewalks on both sides,
   steady foot traffic along the river, and it is not a through route for heavy traffic.
   The other zones' few slots each stand on their own real street.
   In every zone slots stand edge to edge in clusters, with a walkway between clusters.
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM PricingZones)
BEGIN
    SET IDENTITY_INSERT PricingZones ON;
    INSERT INTO PricingZones
        (zone_id, ward_unit_id, zone_name, price_per_day, price_display_unit, price_per_month,
         quarter_discount_percent, rental_mode, event_start_date, event_end_date,
         available_from, available_to, created_by, zone_code, regulation_ref,
         segment_from, segment_to, application_deadline, fee_legal_basis,
         area_half_width_meters)
    VALUES
        -- STANDARD zones rent fixed locations by the month. Zone 1 is priced per month
        -- (900 000/tháng) with 10% off a 3/6/12-month term; its price_per_day of 30 000 is the
        -- derived day rate, ROUND(900 000 / 30). Zones 2 and 4 are priced per day (x30 per month).
        (1, 10, N'Đường Bạch Đằng', 30000, 'MONTH', 900000, 10.00, 'STANDARD', NULL, NULL,
            '05:00', '22:00', 2, N'HC1-BD', N'QĐ 1247/QĐ-UBND',
            N'Đầu cầu Sông Hàn', N'Hướng cầu Thuận Phước',
            DATEADD(DAY, 60, CAST(SYSUTCDATETIME() AS DATE)), N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0),
        (2, 10, N'Đường Hoàng Diệu',      25000, 'DAY', NULL, NULL, 'STANDARD', NULL, NULL,
            '06:00', '21:00', 2, N'HC1-HD',  N'QĐ 1247/QĐ-UBND',
            N'Nút giao Nguyễn Văn Linh', N'Chợ Hàn',
            DATEADD(DAY, 45, CAST(SYSUTCDATETIME() AS DATE)), N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0),
        (4, 12, N'Đường Ngô Quyền',       22000, 'DAY', NULL, NULL, 'STANDARD', NULL, NULL,
            '06:00', '22:00', 4, N'AHB-NQ',  N'QĐ 0771/QĐ-UBND',
            N'Cầu sông Hàn', N'Nút giao Phạm Văn Đồng',
            DATEADD(DAY, 30, CAST(SYSUTCDATETIME() AS DATE)), N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 25.0),
        -- Zone 5 is the EVENT model: a pop-up day market rented day by day, open only
        -- between its own start and end dates (no monthly price, no quarterly discount).
        (5, 10, N'Phố đi bộ Bạch Đằng - Chợ ngày Cầu Rồng', 60000, 'DAY', NULL, NULL, 'EVENT',
            CAST(SYSUTCDATETIME() AS DATE), DATEADD(DAY, 20, CAST(SYSUTCDATETIME() AS DATE)),
            '06:00', '17:00', 2, N'HC1-BD-EV', N'QĐ 1302/QĐ-UBND',
            N'Cầu Rồng', N'Cầu Sông Hàn',
            DATEADD(DAY, 10, CAST(SYSUTCDATETIME() AS DATE)), N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0);
    SET IDENTITY_INSERT PricingZones OFF;
END;
GO

-- Fee components (SIDE-02 quote). PER_DAY multiplies by the term; ONE_TIME and the
-- refundable DEPOSIT are charged on the first contract only, never again on a renewal.
-- Each line names the document that allows charging it (legal_basis). There is no "phí quản lý
-- hồ sơ": a ward may only charge fees in the Danh mục phí, lệ phí, so the demo does not invent
-- one. Rubbish collection is a service price collected on behalf of the provider, not a fee.
IF NOT EXISTS (SELECT 1 FROM ZoneFeeComponents)
BEGIN
    INSERT INTO ZoneFeeComponents (zone_id, component_name, calc_basis, unit_amount, sort_order, legal_basis)
    SELECT z.zone_id, c.component_name, c.calc_basis, c.unit_amount, c.sort_order, c.legal_basis
    FROM PricingZones z
    CROSS JOIN (VALUES
        (N'Giá dịch vụ thu gom rác (thu hộ)', 'PER_DAY', CAST(  3000 AS DECIMAL(18,0)), 1,
            N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (N'Tiền đặt cọc',                    'DEPOSIT', CAST(500000 AS DECIMAL(18,0)), 2,
            N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)')
    ) AS c(component_name, calc_basis, unit_amount, sort_order, legal_basis);
END;
GO

-- Technical corridors along zone 1. blocks_business = 1 marks a stretch no slot may occupy.
IF NOT EXISTS (SELECT 1 FROM StreetFeatures)
BEGIN
    INSERT INTO StreetFeatures (zone_id, feature_type, label, latitude, longitude, blocks_business, note) VALUES
        (1, 'TRANSFORMER', N'Trạm biến áp BD-T1', 16.072818, 108.224751, 1, N'Hành lang an toàn lưới điện 3 m'),
        (1, 'HYDRANT',     N'Trụ nước chữa cháy',  16.074156, 108.224531, 1, N'Không được che chắn'),
        (1, 'TREE',        N'Cây xanh đô thị',     16.073487, 108.224642, 0, NULL),
        (1, 'LIGHT_POLE',  N'Cột đèn chiếu sáng',  16.073821, 108.224587, 0, NULL),
        (1, 'BUS_STOP',    N'Điểm dừng xe buýt',   16.074538, 108.224467, 1, N'Phạm vi 10 m mỗi bên'),
        (1, 'PARKING',     N'Vạch đỗ xe máy',      16.073105, 108.224706, 0, NULL);
END;
GO

-- 20 slots on the Bạch Đằng corridor, plus a handful in the other zones so
-- every ward has something on its map. All WARD_DEFINED: a VENDOR_PROPOSED slot
-- must carry proposal evidence (CK_SidewalkSlots_ProposalCoherent). A slot is
-- inserted in the status its contract gives it: BD-01, BD-05 and BD-08 are let
-- (contracts 1, 3 and 2), BD-03 has an open application.
IF NOT EXISTS (SELECT 1 FROM SidewalkSlots)
BEGIN
    SET IDENTITY_INSERT SidewalkSlots ON;

    -- West (building) sidewalk, BD-01..10: two clusters of 5 north from the cầu Sông Hàn approach.
    INSERT INTO SidewalkSlots
        (slot_id, slot_code, zone_id, latitude, longitude, width_meters, length_meters,
         slot_status, source, has_power, has_water, has_trash_bin, business_category)
    VALUES
        ( 1, 'BD-01', 1, 16.072626, 108.224773, 2.00, 3.00, 'ACTIVE', 'WARD_DEFINED', 1, 1, 1, 'FOOD_BEVERAGE'),
        ( 2, 'BD-02', 1, 16.072653, 108.224768, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 1, 'FOOD_BEVERAGE'),
        ( 3, 'BD-03', 1, 16.072679, 108.224763, 2.00, 3.00, 'PENDING_APPLICATION', 'WARD_DEFINED', 0, 0, 1, 'RETAIL'),
        ( 4, 'BD-04', 1, 16.072706, 108.224758, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 1, 0, 'FOOD_BEVERAGE'),
        ( 5, 'BD-05', 1, 16.072733, 108.224752, 2.00, 3.00, 'ACTIVE', 'WARD_DEFINED', 0, 0, 0, 'GENERAL'),
        ( 6, 'BD-06', 1, 16.073510, 108.224632, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 1, 'FOOD_BEVERAGE'),
        ( 7, 'BD-07', 1, 16.073536, 108.224627, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 0, 1, 1, 'CRAFTS'),
        ( 8, 'BD-08', 1, 16.073563, 108.224622, 2.00, 3.00, 'ACTIVE', 'WARD_DEFINED', 1, 1, 1, 'FOOD_BEVERAGE'),
        ( 9, 'BD-09', 1, 16.073590, 108.224617, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 0, 0, 0, 'SERVICES'),
        (10, 'BD-10', 1, 16.073616, 108.224612, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 1, 'RETAIL'),

    -- River promenade, BD-11..20: the same run across the road.
        (11, 'BD-11', 1, 16.072635, 108.224942, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 1, 1, 'FOOD_BEVERAGE'),
        (12, 'BD-12', 1, 16.072662, 108.224937, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 0, 0, 1, 'FOOD_BEVERAGE'),
        (13, 'BD-13', 1, 16.072688, 108.224932, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 0, 'RETAIL'),
        (14, 'BD-14', 1, 16.072715, 108.224927, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 0, 1, 1, 'GENERAL'),
        (15, 'BD-15', 1, 16.072742, 108.224921, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 1, 1, 'FOOD_BEVERAGE'),
        (16, 'BD-16', 1, 16.073272, 108.224832, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 0, 0, 0, 'SERVICES'),
        (17, 'BD-17', 1, 16.073299, 108.224827, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 1, 'CRAFTS'),
        (18, 'BD-18', 1, 16.073325, 108.224822, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 0, 1, 0, 'FOOD_BEVERAGE'),
        (19, 'BD-19', 1, 16.073352, 108.224817, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 1, 1, 'FOOD_BEVERAGE'),
        (20, 'BD-20', 1, 16.073379, 108.224811, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 0, 0, 1, 'RETAIL'),

    -- A few slots in the other zones so every ward map has content, each anchored at a
    -- geocoded point on its own real street (Hoàng Diệu, Ngô Quyền).
        (21, 'HD-01',  2, 16.059416, 108.217042, 2.00, 2.50, 'AVAILABLE', 'WARD_DEFINED', 0, 0, 1, 'FOOD_BEVERAGE'),
        (22, 'HD-02',  2, 16.059519, 108.217144, 2.00, 2.50, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 1, 'RETAIL'),
        (23, 'HD-03',  2, 16.059439, 108.217042, 2.00, 2.50, 'AVAILABLE', 'WARD_DEFINED', 0, 1, 0, 'GENERAL'),
        (26, 'NQ-01',  4, 16.080499, 108.234341, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 1, 'FOOD_BEVERAGE'),
        (27, 'NQ-02',  4, 16.080184, 108.234619, 2.00, 3.00, 'AVAILABLE', 'WARD_DEFINED', 0, 1, 1, 'RETAIL'),

    -- The event market (zone 5) along Bạch Đằng, between Cầu Rồng and Cầu Sông Hàn.
        (31, 'BD-EV-01', 5, 16.061979, 108.224223, 2.00, 2.00, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 1, 'FOOD_BEVERAGE'),
        (32, 'BD-EV-02', 5, 16.061997, 108.224223, 2.00, 2.00, 'AVAILABLE', 'WARD_DEFINED', 1, 0, 1, 'FOOD_BEVERAGE'),
        (33, 'BD-EV-03', 5, 16.062015, 108.224222, 2.00, 2.00, 'AVAILABLE', 'WARD_DEFINED', 0, 0, 1, 'CRAFTS');

    SET IDENTITY_INSERT SidewalkSlots OFF;
END;
GO

/* ============================================================
   4. BUSINESS REGISTRATIONS (REG-01..06)
   One registration per status in CK_BusinessRegistrations_Status, so the ward
   queue, the vendor tracking list and every status chip have a live example.

   BR-06 (Nghị định 168/2025, Bước 2): one live registration per vendor -- live is every
   status but REJECTED, WITHDRAWN and TERMINATED (UX_BusinessRegistrations_OneLivePerVendor) --
   and one identification number in one live registration (RegistrationIdentityClaims, below).
   Vendor 4 keeps one live file (4) beside its rejected and withdrawn ones; the other open
   examples belong to vendors 41-44. Cô Lan (vendor 1) trades at two places under her one
   household: its head office and a second business location (BusinessLocations, below).

   A FIXED_STOREFRONT must declare an address (CK_BusinessRegistrations_FixedNeedsAddress);
   an ITINERANT need not, and never trades at its registered address
   (no_fixed_location = 1, CK_BusinessRegistrations_ItinerantNoFixedLocation).
   display_name is the shop's name as the household typed it; household_business_name is the name as
   Mẫu số 1 writes it ("HỘ KINH DOANH" + the proper name, in capitals), filled for every household
   business at the end of this script (a seller's file, EXEMPT_ITINERANT, has none). A reviewed row's reviewed_by must hold WARD_AUTHORITY
   (FK_BusinessRegistrations_Reviewer).
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM BusinessRegistrations)
BEGIN
    SET IDENTITY_INSERT BusinessRegistrations ON;

    INSERT INTO BusinessRegistrations
        (registration_id, vendor_id, vendor_type, display_name, declared_address,
         address_latitude, address_longitude, ward_unit_id, registration_status,
         fast_track_flag, reviewed_by, review_decision_reason, reviewed_at, created_at,
         no_fixed_location)
    VALUES
        -- APPROVED, with a contract, permit, fees and a storefront underneath it.
        (1, 1, 'FIXED_STOREFRONT', N'Bánh mì & Xôi Cô Lan',
            N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng', 16.072626, 108.224771, 10,
            'APPROVED', 0, 2, N'Hồ sơ đầy đủ, vị trí phù hợp quy hoạch vỉa hè.',
            DATEADD(DAY, -28, SYSUTCDATETIME()), DATEADD(DAY, -32, SYSUTCDATETIME()), 0),

        -- SUBMITTED with complete evidence: the ward sees REVIEW/APPROVE/REJECT/REQUEST_INFO.
        (2, 41, 'ITINERANT', N'Xe nước mía Chú Sáu', NULL, NULL, NULL, 10,
            'SUBMITTED', 0, NULL, NULL, NULL, DATEADD(DAY, -3, SYSUTCDATETIME()), 1),

        -- SUBMITTED with NO evidence: BR-07 blocks approval, so the ward sees the
        -- blocker banner and only REVIEW/REJECT/REQUEST_INFO.
        (3, 42, 'FIXED_STOREFRONT', N'Quán chè Cô Hoa',
            N'88 Điện Biên Phủ, Phường Thanh Khê, Đà Nẵng', 16.066229, 108.205945, 11,
            'SUBMITTED', 1, NULL, NULL, NULL, DATEADD(DAY, -1, SYSUTCDATETIME()), 0),

        -- UNDER_REVIEW: an officer has claimed the case.
        (4, 4, 'ITINERANT', N'Gánh bún Minh Khôi', NULL, NULL, NULL, 10,
            'UNDER_REVIEW', 0, 2, NULL, DATEADD(DAY, -1, SYSUTCDATETIME()),
            DATEADD(DAY, -5, SYSUTCDATETIME()), 1),

        -- MORE_INFORMATION_REQUIRED: the vendor sees the reason and can edit (REG-04).
        (5, 43, 'ITINERANT', N'Xe bánh tráng nướng', NULL, NULL, NULL, 10,
            'MORE_INFORMATION_REQUIRED', 0, 2,
            N'Ảnh CCCD mặt sau bị mờ, đề nghị chụp lại rõ nét.',
            DATEADD(DAY, -6, SYSUTCDATETIME()), DATEADD(DAY, -9, SYSUTCDATETIME()), 1),

        -- REJECTED.
        (6, 4, 'FIXED_STOREFRONT', N'Quầy cà phê vỉa hè',
            N'12 Bạch Đằng, Phường Hải Châu, Đà Nẵng', 16.070200, 108.224100, 10,
            'REJECTED', 0, 2,
            N'Vị trí đăng ký nằm trong hành lang an toàn giao thông, không thuộc khu vực được phép kinh doanh.',
            DATEADD(DAY, -14, SYSUTCDATETIME()), DATEADD(DAY, -18, SYSUTCDATETIME()), 0),

        -- WITHDRAWN by the vendor (REG-05).
        (7, 4, 'ITINERANT', N'Xe hoa quả dạo', NULL, NULL, NULL, 10,
            'WITHDRAWN', 0, NULL, NULL, NULL, DATEADD(DAY, -21, SYSUTCDATETIME()), 1),

        -- DRAFT: never submitted, visible only to its owner.
        (8, 44, 'ITINERANT', N'Quầy đồ chay', NULL, NULL, NULL, 10,
            'DRAFT', 0, NULL, NULL, NULL, DATEADD(DAY, -2, SYSUTCDATETIME()), 1);
        -- Registration 9 (Bún chả Hải Châu, a second household of vendor 1) is gone: under BR-06
        -- it is business location 2 of registration 1, below.

    SET IDENTITY_INSERT BusinessRegistrations OFF;
END;
GO

/* Registration 10: vendor 2's APPROVED registration (no contract of its own). It lives here, not with the sidewalk workflows below, because the AIC-07
   occupancy history files rental applications against it and a foreign key needs the
   registration to exist first. */
IF NOT EXISTS (SELECT 1 FROM BusinessRegistrations WHERE registration_id = 10)
BEGIN
    SET IDENTITY_INSERT BusinessRegistrations ON;
    INSERT INTO BusinessRegistrations
        (registration_id, vendor_id, vendor_type, display_name, declared_address,
         address_latitude, address_longitude, ward_unit_id, registration_status,
         fast_track_flag, reviewed_by, review_decision_reason, reviewed_at, created_at,
         no_fixed_location)
    VALUES
        (10, 2, 'ITINERANT', N'Xe nước ép Tám Ù', NULL, NULL, NULL, 10,
            'APPROVED', 0, 2, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh lưu động.',
            DATEADD(DAY, -8, SYSUTCDATETIME()), DATEADD(DAY, -12, SYSUTCDATETIME()), 1);
    SET IDENTITY_INSERT BusinessRegistrations OFF;
END;
GO

/* Business locations (Bước 2). Cô Lan's household (registration 1) trades at its head office,
   123 Bạch Đằng, and at 45 Bạch Đằng -- once a second registration, now a second place of the
   one household, approved by Phường Hải Châu. Address changes 1 and 2 below each move one of
   these places. Head offices of the other approved storefront households follow in section 15. */
IF NOT EXISTS (SELECT 1 FROM BusinessLocations)
BEGIN
    SET IDENTITY_INSERT BusinessLocations ON;
    INSERT INTO BusinessLocations
        (location_id, registration_id, address, ward_unit_id, latitude, longitude, location_status,
         is_head_office, reviewed_by, review_decision_reason, reviewed_at, created_at)
    VALUES
        (1, 1, N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng', 10, 16.072626, 108.224771, 'ACTIVE',
            1, 2, NULL, DATEADD(DAY, -28, SYSUTCDATETIME()), DATEADD(DAY, -28, SYSUTCDATETIME())),
        (2, 1, N'45 Bạch Đằng, Phường Hải Châu, Đà Nẵng', 10, 16.073560, 108.224583, 'ACTIVE',
            0, 2, N'Đủ điều kiện kinh doanh cố định trên vỉa hè.',
            DATEADD(DAY, -11, SYSUTCDATETIME()), DATEADD(DAY, -15, SYSUTCDATETIME()));
    SET IDENTITY_INSERT BusinessLocations OFF;
END;
GO

/* Evidence (REG-02).
   EvidenceTypes.RequiredFor(): IDENTITY_DOCUMENT always, plus BUSINESS_LICENSE for
   a fixed storefront. Registration 3 is deliberately left with none so the ward
   blocker path is demonstrable.

   file_url must be the shape EvidenceFiles.BuildUrl() produces --
   /api/uploads/evidence/{ownerUserId}/{fileName} -- and the file name must satisfy
   EvidenceFiles.IsValidFileName(): exactly 32 lowercase hex characters plus a
   .jpg/.png/.webp/.pdf extension. A readable name like "cccd-lan.jpg" is rejected
   by TryParseUrl and the document download 404s before it reaches disk.

   The matching files must also exist under Storage:RootPath at
   evidence/{ownerUserId}/{fileName} (EvidenceFiles.StoragePath).
   scripts/setup-local-db.ps1 writes them.

   retention_expires_at is EvidenceFiles.RetentionPeriod (730 days, BR-47). */
IF NOT EXISTS (SELECT 1 FROM RegistrationEvidence)
BEGIN
    INSERT INTO RegistrationEvidence
        (registration_id, evidence_type, file_url, uploaded_at, retention_expires_at)
    VALUES
        (1, 'IDENTITY_DOCUMENT', '/api/uploads/evidence/5/0000000000000000000000000000ab01.jpg',
            DATEADD(DAY, -32, SYSUTCDATETIME()), DATEADD(DAY, 698, SYSUTCDATETIME())),
        (1, 'BUSINESS_LICENSE',  '/api/uploads/evidence/5/0000000000000000000000000000ab02.pdf',
            DATEADD(DAY, -32, SYSUTCDATETIME()), DATEADD(DAY, 698, SYSUTCDATETIME())),
        -- Registration 1 has two household members (below), so it also carries their IDs, the
        -- members' meeting minutes and the authorisation of the household head (BR-07).
        (1, 'HOUSEHOLD_MEMBER_ID', '/api/uploads/evidence/5/0000000000000000000000000000ab01.jpg',
            DATEADD(DAY, -32, SYSUTCDATETIME()), DATEADD(DAY, 698, SYSUTCDATETIME())),
        (1, 'HOUSEHOLD_MEMBER_ID', '/api/uploads/evidence/5/0000000000000000000000000000ab01.jpg',
            DATEADD(DAY, -32, SYSUTCDATETIME()), DATEADD(DAY, 698, SYSUTCDATETIME())),
        (1, 'HOUSEHOLD_MEETING_MINUTES', '/api/uploads/evidence/5/0000000000000000000000000000ab02.pdf',
            DATEADD(DAY, -32, SYSUTCDATETIME()), DATEADD(DAY, 698, SYSUTCDATETIME())),
        (1, 'HOUSEHOLD_AUTHORIZATION', '/api/uploads/evidence/5/0000000000000000000000000000ab02.pdf',
            DATEADD(DAY, -32, SYSUTCDATETIME()), DATEADD(DAY, 698, SYSUTCDATETIME())),
        (2, 'IDENTITY_DOCUMENT', '/api/uploads/evidence/53/0000000000000000000000000000ab09.jpg',
            DATEADD(DAY, -3, SYSUTCDATETIME()),  DATEADD(DAY, 727, SYSUTCDATETIME())),
        (4, 'IDENTITY_DOCUMENT', '/api/uploads/evidence/8/0000000000000000000000000000ab05.jpg',
            DATEADD(DAY, -5, SYSUTCDATETIME()),  DATEADD(DAY, 725, SYSUTCDATETIME())),
        (5, 'IDENTITY_DOCUMENT', '/api/uploads/evidence/55/0000000000000000000000000000ab06.jpg',
            DATEADD(DAY, -9, SYSUTCDATETIME()),  DATEADD(DAY, 721, SYSUTCDATETIME()));
END;
GO


/* ============================================================
   5. RENTAL APPLICATIONS, CONTRACTS AND PERMITS (SIDE-xx, WARD-08)
   BR-16: an application may only be approved against an APPROVED registration,
   so only registration 1 carries contracts (one per place it trades at).
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM RentalApplications)
BEGIN
    SET IDENTITY_INSERT RentalApplications ON;
    INSERT INTO RentalApplications
        (application_id, registration_id, slot_id, application_method, requested_term_days,
         application_status, reviewed_by, review_decision_reason, reviewed_at,
         created_at, commitments_accepted_at)
    VALUES
        (1, 1, 1, 'MANUAL_SELECTED',  90, 'APPROVED', 2,
            N'Ô BD-01 còn trống, hồ sơ hợp lệ.',
            DATEADD(DAY, -30, SYSUTCDATETIME()), DATEADD(DAY, -31, SYSUTCDATETIME()), DATEADD(DAY, -31, SYSUTCDATETIME())),
        (2, 1, 8, 'MANUAL_SELECTED', 180, 'APPROVED', 2,
            N'Chấp thuận thuê dài hạn ô BD-08.',
            DATEADD(DAY, -10, SYSUTCDATETIME()), DATEADD(DAY, -11, SYSUTCDATETIME()), DATEADD(DAY, -11, SYSUTCDATETIME())),
        -- Open application, so the ward has a pending rental case to work on.
        (3, 1, 3, 'MANUAL_SELECTED',  60, 'PENDING', NULL, NULL, NULL,
            DATEADD(DAY, -2, SYSUTCDATETIME()), DATEADD(DAY, -2, SYSUTCDATETIME()));
    SET IDENTITY_INSERT RentalApplications OFF;
END;
GO

/* TR_RentalContracts_NoOverlap: one slot cannot be let twice over overlapping
   dates. The two contracts below sit on different slots (1 and 8). */
IF NOT EXISTS (SELECT 1 FROM RentalContracts)
BEGIN
    SET IDENTITY_INSERT RentalContracts ON;
    INSERT INTO RentalContracts
        (contract_id, application_id, slot_id, vendor_id, start_date, end_date, contract_status, created_at,
         slot_latitude, slot_longitude, slot_width_meters, slot_length_meters, slot_bearing_degrees)
    SELECT v.*, s.latitude, s.longitude, s.width_meters, s.length_meters, s.bearing_degrees
    FROM (VALUES
        -- end_date is inclusive: a 90-day term runs start .. start+89.
        (1, 1, 1, 1, DATEADD(DAY, -32, CAST(SYSUTCDATETIME() AS DATE)),
                     DATEADD(DAY,  57, CAST(SYSUTCDATETIME() AS DATE)), 'ACTIVE', DATEADD(DAY, -30, SYSUTCDATETIME())),
        (2, 2, 8, 1, DATEADD(DAY, -10, CAST(SYSUTCDATETIME() AS DATE)),
                     DATEADD(DAY, 169, CAST(SYSUTCDATETIME() AS DATE)), 'ACTIVE', DATEADD(DAY, -10, SYSUTCDATETIME()))
    ) AS v (contract_id, application_id, slot_id, vendor_id, start_date, end_date, contract_status, created_at)
    JOIN SidewalkSlots s ON s.slot_id = v.slot_id;
    SET IDENTITY_INSERT RentalContracts OFF;
END;
GO

/* SIDE-08 permits. qr_payload is a placeholder, NOT a real IPermitTokenService
   token: a real one is signed with Permit:SigningKey, which differs per machine.
   scripts/setup-local-db.ps1 signs these with the local key right after the seed
   (dotnet run -- --sign-demo-permits); run on its own, the seed leaves them
   unscannable. */
IF NOT EXISTS (SELECT 1 FROM DigitalPermits)
BEGIN
    SET IDENTITY_INSERT DigitalPermits ON;
    INSERT INTO DigitalPermits (permit_id, contract_id, qr_payload, permit_status, issued_at) VALUES
        (1, 1, 'SEED-PERMIT-CONTRACT-1-DO-NOT-SCAN', 'ACTIVE', DATEADD(DAY, -30, SYSUTCDATETIME())),
        (2, 2, 'SEED-PERMIT-CONTRACT-2-DO-NOT-SCAN', 'ACTIVE', DATEADD(DAY, -10, SYSUTCDATETIME()));
    SET IDENTITY_INSERT DigitalPermits OFF;
END;
GO

/* AIC-07 occupancy history: zone 1 (Bạch Đằng, 30 000 đ) stays mostly empty over its own
   90-day pricing window (1 of 20 slots let, ~5%) while zone 2 (HD, 25 000 đ) runs
   almost full (an EXPIRED + a CANCELLED + the one ACTIVE contract across its 3
   slots, ~98%) -- GetZonePriceSuggestionAsync should read these as LOWER→27 000
   and RAISE→28 000 respectively. The two REJECTED applications on zone 2 show why:
   both targeted a slot that already had a contract. */
IF NOT EXISTS (SELECT 1 FROM RentalApplications WHERE application_id = 10)
BEGIN
    SET IDENTITY_INSERT RentalApplications ON;
    INSERT INTO RentalApplications
        (application_id, registration_id, slot_id, application_method, requested_term_days,
         application_status, reviewed_by, review_decision_reason, reviewed_at,
         created_at, commitments_accepted_at)
    VALUES
        (10, 1, 2,  'MANUAL_SELECTED', 365, 'APPROVED', 2,
            N'Duyệt để minh hoạ tuyến còn trống (AIC-07).',
            DATEADD(DAY, -88, SYSUTCDATETIME()), DATEADD(DAY, -89, SYSUTCDATETIME()), DATEADD(DAY, -89, SYSUTCDATETIME())),
        (11, 1, 21, 'MANUAL_SELECTED',  90, 'APPROVED', 2,
            N'Duyệt để minh hoạ tuyến lấp đầy cao (AIC-07).',
            DATEADD(DAY, -88, SYSUTCDATETIME()), DATEADD(DAY, -89, SYSUTCDATETIME()), DATEADD(DAY, -89, SYSUTCDATETIME())),
        (12, 1, 22, 'MANUAL_SELECTED', 120, 'APPROVED', 2,
            N'Duyệt để minh hoạ tuyến lấp đầy cao (AIC-07).',
            DATEADD(DAY, -88, SYSUTCDATETIME()), DATEADD(DAY, -89, SYSUTCDATETIME()), DATEADD(DAY, -89, SYSUTCDATETIME())),
        (13, 10, 23, 'MANUAL_SELECTED', 180, 'APPROVED', 2,
            N'Duyệt để minh hoạ tuyến lấp đầy cao (AIC-07).',
            DATEADD(DAY, -88, SYSUTCDATETIME()), DATEADD(DAY, -89, SYSUTCDATETIME()), DATEADD(DAY, -89, SYSUTCDATETIME())),
        -- Both arrived after their slot already had a contract (dates above).
        (14, 10, 21, 'MANUAL_SELECTED', 60, 'REJECTED', 2,
            N'Ô đã có hợp đồng khác trong thời gian yêu cầu.',
            DATEADD(DAY, -45, SYSUTCDATETIME()), DATEADD(DAY, -46, SYSUTCDATETIME()), NULL),
        (15, 10, 23, 'MANUAL_SELECTED', 60, 'REJECTED', 2,
            N'Ô đang có hợp đồng hiệu lực, không thể duyệt thêm.',
            DATEADD(DAY, -20, SYSUTCDATETIME()), DATEADD(DAY, -21, SYSUTCDATETIME()), NULL);
    SET IDENTITY_INSERT RentalApplications OFF;
END;
GO

IF NOT EXISTS (SELECT 1 FROM RentalContracts WHERE contract_id = 10)
BEGIN
    SET IDENTITY_INSERT RentalContracts ON;
    INSERT INTO RentalContracts
        (contract_id, application_id, slot_id, vendor_id, start_date, end_date, contract_status, cancelled_by, cancellation_reason, cancelled_at, created_at,
         slot_latitude, slot_longitude, slot_width_meters, slot_length_meters, slot_bearing_degrees)
    SELECT v.*, s.latitude, s.longitude, s.width_meters, s.length_meters, s.bearing_degrees
    FROM (VALUES
        -- Zone 1 / BD-02: the one occupied slot out of twenty (~5% of the window).
        (10, 10, 2,  1, DATEADD(DAY, -90, CAST(SYSUTCDATETIME() AS DATE)),
                        DATEADD(DAY, 275, CAST(SYSUTCDATETIME() AS DATE)), 'ACTIVE',
            NULL, NULL, NULL, DATEADD(DAY, -90, SYSUTCDATETIME())),
        -- Zone 2 / HD-01: ran the full 90-day window and has already expired.
        (11, 11, 21, 1, DATEADD(DAY, -90, CAST(SYSUTCDATETIME() AS DATE)),
                        DATEADD(DAY,  -1, CAST(SYSUTCDATETIME() AS DATE)), 'EXPIRED',
            NULL, NULL, NULL, DATEADD(DAY, -90, SYSUTCDATETIME())),
        -- Zone 2 / HD-02: returned early -- occupancy is truncated at cancelled_at, not end_date.
        (12, 12, 22, 1, DATEADD(DAY, -90, CAST(SYSUTCDATETIME() AS DATE)),
                        DATEADD(DAY,  30, CAST(SYSUTCDATETIME() AS DATE)), 'CANCELLED',
            5, N'Chủ hộ trả lại ô trước hạn.', DATEADD(DAY, -5, SYSUTCDATETIME()), DATEADD(DAY, -90, SYSUTCDATETIME())),
        -- Zone 2 / HD-03: still active today.
        (13, 13, 23, 2, DATEADD(DAY, -90, CAST(SYSUTCDATETIME() AS DATE)),
                        DATEADD(DAY,  90, CAST(SYSUTCDATETIME() AS DATE)), 'ACTIVE',
            NULL, NULL, NULL, DATEADD(DAY, -90, SYSUTCDATETIME()))
    ) AS v (contract_id, application_id, slot_id, vendor_id, start_date, end_date, contract_status, cancelled_by, cancellation_reason, cancelled_at, created_at)
    JOIN SidewalkSlots s ON s.slot_id = v.slot_id;
    SET IDENTITY_INSERT RentalContracts OFF;

    UPDATE SidewalkSlots SET slot_status = 'ACTIVE' WHERE slot_id IN (2, 23);
END;
GO


/* ============================================================
   6. FEES AND INVOICES (FEE-01..03)
   Zone 1: 900 000/month, -10% on a whole-quarter term, 3 000/day cleaning and a
   500 000 refundable deposit (its two ZoneFeeComponents; no other charge). Same
   numbers the API's FeeQuoteCalculator + FeeInstalmentPlanner produce (30-day
   instalments, the deposit on the first):
     contract 1 ( 90 days): 2 700 000 - 270 000 + 270 000 + 500 000 = 3 200 000
                            = 1 400 000 + 900 000 + 900 000
     contract 2 (180 days): 5 400 000 - 540 000 + 540 000 + 500 000 = 5 900 000
                            = 1 400 000 + 5 x 900 000
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM FeeSchedules)
BEGIN
    SET IDENTITY_INSERT FeeSchedules ON;
    INSERT INTO FeeSchedules (fee_schedule_id, contract_id, revision, total_amount, generated_at) VALUES
        (1, 1, 1, 3200000, DATEADD(DAY, -30, SYSUTCDATETIME())),
        (2, 2, 1, 5900000, DATEADD(DAY, -10, SYSUTCDATETIME()));
    SET IDENTITY_INSERT FeeSchedules OFF;

    SET IDENTITY_INSERT FeeScheduleItems ON;
    -- deposit_amount: the first instalment of each contract carries the 500 000 refundable
    -- deposit, which is what the ward hands back (DepositRefunds) when the contract ends.
    INSERT INTO FeeScheduleItems
        (fee_item_id, fee_schedule_id, due_date, amount, deposit_amount, item_status, paid_at) VALUES
        -- Contract 1: one paid, one overdue, one upcoming -- all three states on screen.
        (1, 1, DATEADD(DAY, -32, CAST(SYSUTCDATETIME() AS DATE)), 1400000, 500000, 'PAID',
               DATEADD(DAY, -29, SYSUTCDATETIME())),
        (2, 1, DATEADD(DAY,  -2, CAST(SYSUTCDATETIME() AS DATE)), 900000, 0, 'OVERDUE', NULL),
        (3, 1, DATEADD(DAY,  28, CAST(SYSUTCDATETIME() AS DATE)), 900000, 0, 'PENDING', NULL),
        -- Contract 2: first instalment paid, the rest ahead.
        (4, 2, DATEADD(DAY, -10, CAST(SYSUTCDATETIME() AS DATE)), 1400000, 500000, 'PAID',
               DATEADD(DAY,  -9, SYSUTCDATETIME())),
        (5, 2, DATEADD(DAY,  20, CAST(SYSUTCDATETIME() AS DATE)),  900000, 0, 'PENDING', NULL),
        (6, 2, DATEADD(DAY,  50, CAST(SYSUTCDATETIME() AS DATE)),  900000, 0, 'PENDING', NULL),
        (7, 2, DATEADD(DAY,  80, CAST(SYSUTCDATETIME() AS DATE)),  900000, 0, 'PENDING', NULL),
        (8, 2, DATEADD(DAY, 110, CAST(SYSUTCDATETIME() AS DATE)),  900000, 0, 'PENDING', NULL),
        (9, 2, DATEADD(DAY, 140, CAST(SYSUTCDATETIME() AS DATE)),  900000, 0, 'PENDING', NULL);
    SET IDENTITY_INSERT FeeScheduleItems OFF;
END;
GO

-- BR-32: an invoice is issued only against a confirmed payment, so only the PAID items.
IF NOT EXISTS (SELECT 1 FROM Invoices)
BEGIN
    INSERT INTO Invoices (invoice_number, fee_item_id, penalty_id, vendor_id, amount, issued_at) VALUES
        (N'HD-2026-000001', 1, NULL, 1, 1400000, DATEADD(DAY, -29, SYSUTCDATETIME())),
        (N'HD-2026-000002', 4, NULL, 1, 1400000, DATEADD(DAY,  -9, SYSUTCDATETIME()));
END;
GO


/* ============================================================
   7. PHASE 2 MARKETPLACE (STORE-xx, DISC-xx, ORD-xx)
   TR_Storefronts_Phase2Gate (BR-48) admits a storefront only when its
   registration is APPROVED, its contract ACTIVE, and both belong to one vendor.
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM Storefronts)
BEGIN
    SET IDENTITY_INSERT Storefronts ON;
    INSERT INTO Storefronts
        (storefront_id, registration_id, contract_id, storefront_name, description, availability_status, created_at)
    VALUES
        (1, 1, 1, N'Bánh mì & Xôi Cô Lan',
            N'Bánh mì thịt nướng, xôi gà, xôi xéo. Bán từ 5h sáng tại ô BD-01.',
            'OPEN', DATEADD(DAY, -28, SYSUTCDATETIME())),
        (2, 1, 2, N'Bún chả Hải Châu',
            N'Bún chả than hoa, nem cua bể. Đặt trước để lấy nhanh tại ô BD-08.',
            'OPEN', DATEADD(DAY, -10, SYSUTCDATETIME()));
    SET IDENTITY_INSERT Storefronts OFF;
END;
GO

IF NOT EXISTS (SELECT 1 FROM StorefrontBusinessHours)
BEGIN
    INSERT INTO StorefrontBusinessHours (storefront_id, day_of_week, opens_at, closes_at)
    SELECT s.storefront_id, d.day_of_week, s.opens_at, s.closes_at
    FROM (VALUES
        (CAST(1 AS BIGINT), CAST('05:00' AS TIME), CAST('11:00' AS TIME)),
        (CAST(2 AS BIGINT), CAST('10:00' AS TIME), CAST('21:00' AS TIME))
    ) AS s(storefront_id, opens_at, closes_at)
    CROSS JOIN (VALUES (1),(2),(3),(4),(5),(6),(7)) AS d(day_of_week);
END;
GO

-- Each dish carries its real unit of sale (BUY-06). Bún chả Hải Châu serves tourists, so its
-- vendor also typed English names; Cô Lan left them empty (optional, D8). Dishes date from
-- their storefront's opening, so the price history below starts there too.
IF NOT EXISTS (SELECT 1 FROM MenuItems)
BEGIN
    SET IDENTITY_INSERT MenuItems ON;
    INSERT INTO MenuItems
        (menu_item_id, storefront_id, category_id, item_name, item_name_en, description, unit_price, price_unit,
         availability_status, created_at, updated_at)
    VALUES
        ( 1, 1, 3, N'Bánh mì thịt nướng', NULL, N'Bánh mì giòn, thịt nướng than hoa, rau thơm.', 25000, N'ổ',
            'AVAILABLE', DATEADD(DAY, -28, SYSUTCDATETIME()), NULL),
        ( 2, 1, 3, N'Bánh mì chả cá',     NULL, N'Chả cá chiên nóng, sốt đặc biệt.',             25000, N'ổ',
            'AVAILABLE', DATEADD(DAY, -28, SYSUTCDATETIME()), NULL),
        ( 3, 1, 3, N'Xôi gà xé',          NULL, N'Xôi nếp dẻo, gà xé phay, hành phi.',           30000, N'gói',
            'AVAILABLE', DATEADD(DAY, -28, SYSUTCDATETIME()), NULL),
        ( 4, 1, 3, N'Xôi xéo',            NULL, N'Xôi đậu xanh, mỡ hành, chà bông.',             25000, N'gói',
            'AVAILABLE', DATEADD(DAY, -28, SYSUTCDATETIME()), NULL),
        ( 5, 1, 4, N'Sữa đậu nành',       NULL, N'Sữa đậu nành nóng, không đường.',              10000, N'ly',
            'AVAILABLE', DATEADD(DAY, -28, SYSUTCDATETIME()), NULL),
        -- Archived: a stall sells at most 5 dishes (MenuRules.MaxActiveItemsPerStorefront).
        ( 6, 1, 4, N'Cà phê sữa đá',      NULL, N'Cà phê phin truyền thống.',                    18000, N'ly',
            'ARCHIVED',  DATEADD(DAY, -28, SYSUTCDATETIME()), DATEADD(DAY, -14, SYSUTCDATETIME())),

        ( 7, 2, 2, N'Bún chả Hà Nội',     N'Hanoi grilled pork with noodles',
            N'Chả miếng, chả viên nướng than, nước mắm chua ngọt.', 45000, N'suất',
            'AVAILABLE', DATEADD(DAY, -10, SYSUTCDATETIME()), NULL),
        ( 8, 2, 2, N'Bún chả đặc biệt',   N'Special grilled pork noodles',
            N'Thêm nem cua bể và chả viên.',                 65000, N'suất',
            'AVAILABLE', DATEADD(DAY, -10, SYSUTCDATETIME()), NULL),
        ( 9, 2, 5, N'Nem cua bể',         N'Crab spring rolls (2 pieces)',
            N'Nem vuông nhân cua bể, chiên giòn (2 cái).',   30000, N'đĩa',
            'AVAILABLE', DATEADD(DAY, -10, SYSUTCDATETIME()), NULL),
        (10, 2, 4, N'Trà đá',             N'Iced tea',
            N'Trà xanh đá, miễn phí khi ăn tại chỗ.',         3000, N'ly',
            'AVAILABLE', DATEADD(DAY, -10, SYSUTCDATETIME()), NULL),
        (11, 2, 4, N'Nước sâm',           N'Herbal cooling drink',
            N'Nước sâm lạnh nấu thủ công.',                 12000, N'ly',
            'ARCHIVED',  DATEADD(DAY, -10, SYSUTCDATETIME()), DATEADD(DAY, -3, SYSUTCDATETIME())),
        (12, 2, 6, N'Chè đỗ đen',         N'Black bean sweet soup',
            N'Chè đỗ đen nước cốt dừa.',                     20000, N'ly',
            'AVAILABLE', DATEADD(DAY, -10, SYSUTCDATETIME()), NULL);
    SET IDENTITY_INSERT MenuItems OFF;
END;
GO

-- BUY-06 price history: one CREATED row per dish, written by the stall's vendor (vendor 1,
-- account 5, owns both storefronts) when the dish was added; the two archived dishes also carry
-- the ARCHIVED row that took them off the board, so the latest row of every dish matches the
-- dish as it stands. Ids are pinned: history row n is dish n's CREATED row (13 and 14 are the
-- archivals), and report 4 below points at row 7. Each board is therefore at "bản số 7".
IF NOT EXISTS (SELECT 1 FROM MenuItemPriceHistory)
BEGIN
    SET IDENTITY_INSERT MenuItemPriceHistory ON;
    INSERT INTO MenuItemPriceHistory
        (price_history_id, menu_item_id, storefront_id, item_name, item_name_en, price_unit, unit_price,
         is_listed, change_kind, changed_by, changed_at)
    SELECT m.menu_item_id, m.menu_item_id, m.storefront_id, m.item_name, m.item_name_en, m.price_unit, m.unit_price,
           1, 'CREATED', 5, m.created_at
    FROM MenuItems m
    WHERE m.menu_item_id BETWEEN 1 AND 12;

    INSERT INTO MenuItemPriceHistory
        (price_history_id, menu_item_id, storefront_id, item_name, item_name_en, price_unit, unit_price,
         is_listed, change_kind, changed_by, changed_at)
    SELECT v.price_history_id, m.menu_item_id, m.storefront_id, m.item_name, m.item_name_en, m.price_unit, m.unit_price,
           0, 'ARCHIVED', 5, m.updated_at
    FROM (VALUES (CAST(13 AS BIGINT), CAST(6 AS BIGINT)), (CAST(14 AS BIGINT), CAST(11 AS BIGINT)))
        AS v(price_history_id, menu_item_id)
    JOIN MenuItems m ON m.menu_item_id = v.menu_item_id;
    SET IDENTITY_INSERT MenuItemPriceHistory OFF;
END;
GO

-- ATTP certificates (ward 10, officer user 2). Dishes in high-risk categories are sold only
-- while an APPROVED, unexpired application covers them:
--   1: APPROVED  - Bún chả Hải Châu: bún chả, bún chả đặc biệt (on sale, "Đạt ATTP" badge)
--   2: APPROVED  - Cô Lan: the two bánh mì (on sale)
--   3: SUBMITTED - Cô Lan: the two xôi (in the ward queue; off sale until approved)
IF NOT EXISTS (SELECT 1 FROM FoodSafetyApplications)
BEGIN
    SET IDENTITY_INSERT FoodSafetyApplications ON;
    INSERT INTO FoodSafetyApplications
        (application_id, storefront_id, vendor_id, application_status, vendor_note,
         reviewed_by, review_reason, reviewed_at, forwarded_at, department_name,
         certificate_number, issued_on, expires_on, result_reason, result_recorded_by, result_recorded_at,
         submitted_at, created_at)
    VALUES
        (1, 2, 1, 'APPROVED', N'Bếp than hoa, nguyên liệu nhập chợ Hàn mỗi sáng.',
            2, N'Hồ sơ đầy đủ, chuyển Chi cục kiểm tra.', DATEADD(DAY, -18, SYSUTCDATETIME()),
            DATEADD(DAY, -18, SYSUTCDATETIME()), N'Chi cục An toàn vệ sinh thực phẩm Đà Nẵng',
            N'ATTP-DN-2026-0142', DATEADD(DAY, -8, CAST(SYSUTCDATETIME() AS DATE)),
            DATEADD(YEAR, 3, CAST(SYSUTCDATETIME() AS DATE)),
            N'Đoàn kiểm tra kết luận cơ sở đạt điều kiện ATTP.', 2, DATEADD(DAY, -7, SYSUTCDATETIME()),
            DATEADD(DAY, -20, SYSUTCDATETIME()), DATEADD(DAY, -20, SYSUTCDATETIME())),
        (2, 1, 1, 'APPROVED', N'Bánh mì nướng tại chỗ, pate tự làm.',
            2, N'Hồ sơ đầy đủ, chuyển Chi cục kiểm tra.', DATEADD(DAY, -25, SYSUTCDATETIME()),
            DATEADD(DAY, -25, SYSUTCDATETIME()), N'Chi cục An toàn vệ sinh thực phẩm Đà Nẵng',
            N'ATTP-DN-2026-0097', DATEADD(DAY, -15, CAST(SYSUTCDATETIME() AS DATE)),
            DATEADD(YEAR, 3, CAST(SYSUTCDATETIME() AS DATE)),
            N'Đạt điều kiện ATTP.', 2, DATEADD(DAY, -14, SYSUTCDATETIME()),
            DATEADD(DAY, -27, SYSUTCDATETIME()), DATEADD(DAY, -27, SYSUTCDATETIME())),
        (3, 1, 1, 'SUBMITTED', N'Xin cấp thêm cho hai món xôi mới.',
            NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL,
            DATEADD(HOUR, -5, SYSUTCDATETIME()), DATEADD(HOUR, -5, SYSUTCDATETIME()));
    SET IDENTITY_INSERT FoodSafetyApplications OFF;

    INSERT INTO FoodSafetyApplicationItems (application_id, menu_item_id) VALUES
        (1, 7), (1, 8), (2, 1), (2, 2), (3, 3), (3, 4);

    -- Files owned by vendor 1's account (user 5); setup-local-db.ps1 writes placeholders.
    INSERT INTO FoodSafetyEvidence (application_id, evidence_type, file_url, uploaded_at) VALUES
        (1, 'CERTIFICATE',    '/api/uploads/evidence/5/0000000000000000000000000000ab07.pdf', DATEADD(DAY, -20, SYSUTCDATETIME())),
        (2, 'CERTIFICATE',    '/api/uploads/evidence/5/0000000000000000000000000000ab07.pdf', DATEADD(DAY, -27, SYSUTCDATETIME())),
        (3, 'HEALTH_CHECK',   '/api/uploads/evidence/5/0000000000000000000000000000ab07.pdf', DATEADD(HOUR, -5, SYSUTCDATETIME())),
        (3, 'PREMISES_PHOTO', '/api/uploads/evidence/5/0000000000000000000000000000ab08.jpg', DATEADD(HOUR, -5, SYSUTCDATETIME()));
END;
GO

IF NOT EXISTS (SELECT 1 FROM Orders)
BEGIN
    SET IDENTITY_INSERT Orders ON;
    INSERT INTO Orders
        (order_id, order_code, customer_user_id, storefront_id, order_status,
         subtotal_amount, total_amount, rejection_reason, placed_at, completed_at, created_at)
    VALUES
        (1, N'DH-2026-0001',  9, 1, 'COMPLETED',        60000, 60000, NULL,
            DATEADD(DAY, -6, SYSUTCDATETIME()), DATEADD(DAY, -6, SYSUTCDATETIME()), DATEADD(DAY, -6, SYSUTCDATETIME())),
        (2, N'DH-2026-0002', 10, 2, 'READY_FOR_PICKUP', 75000, 75000, NULL,
            DATEADD(HOUR, -2, SYSUTCDATETIME()), NULL, DATEADD(HOUR, -2, SYSUTCDATETIME())),
        (3, N'DH-2026-0003',  9, 2, 'PREPARING',        45000, 45000, NULL,
            DATEADD(MINUTE, -25, SYSUTCDATETIME()), NULL, DATEADD(MINUTE, -25, SYSUTCDATETIME())),
        (4, N'DH-2026-0004', 10, 1, 'PENDING_PAYMENT',  50000, 50000, NULL,
            NULL, NULL, DATEADD(MINUTE, -5, SYSUTCDATETIME())),
        (5, N'DH-2026-0005',  9, 1, 'REJECTED',         25000, 25000,
            N'Đã hết bánh mì thịt nướng trong hôm nay.',
            DATEADD(DAY, -2, SYSUTCDATETIME()), NULL, DATEADD(DAY, -2, SYSUTCDATETIME()));
    SET IDENTITY_INSERT Orders OFF;

    INSERT INTO OrderItems (order_id, menu_item_id, item_name_snapshot, unit_price_snapshot, quantity, note) VALUES
        (1,  1, N'Bánh mì thịt nướng', 25000, 2, N'Không rau mùi'),
        (1,  5, N'Sữa đậu nành',       10000, 1, NULL),
        (2,  8, N'Bún chả đặc biệt',   65000, 1, NULL),
        (2, 10, N'Trà đá',              3000, 1, NULL),
        (2,  9, N'Nem cua bể',         30000, 1, N'Giòn kỹ giúp em'),
        (3,  7, N'Bún chả Hà Nội',     45000, 1, NULL),
        (4,  3, N'Xôi gà xé',          30000, 1, NULL),
        (4,  4, N'Xôi xéo',            25000, 1, NULL),
        (5,  1, N'Bánh mì thịt nướng', 25000, 1, NULL);

    INSERT INTO OrderStatusHistory (order_id, from_status, to_status, changed_by, note, changed_at) VALUES
        (1, NULL,               'PENDING_PAYMENT',  9,    NULL,                         DATEADD(DAY, -6, SYSUTCDATETIME())),
        (1, 'PENDING_PAYMENT',  'PLACED',           NULL, N'Thanh toán đã xác nhận.',   DATEADD(DAY, -6, SYSUTCDATETIME())),
        (1, 'PLACED',           'ACCEPTED',         5,    NULL,                         DATEADD(DAY, -6, SYSUTCDATETIME())),
        (1, 'ACCEPTED',         'PREPARING',        5,    NULL,                         DATEADD(DAY, -6, SYSUTCDATETIME())),
        (1, 'PREPARING',        'READY_FOR_PICKUP', 5,    NULL,                         DATEADD(DAY, -6, SYSUTCDATETIME())),
        (1, 'READY_FOR_PICKUP', 'COMPLETED',        5,    N'Khách đã nhận hàng.',       DATEADD(DAY, -6, SYSUTCDATETIME())),

        (2, NULL,               'PENDING_PAYMENT', 10,    NULL,                         DATEADD(HOUR, -2, SYSUTCDATETIME())),
        (2, 'PENDING_PAYMENT',  'PLACED',           NULL, N'Thanh toán đã xác nhận.',   DATEADD(HOUR, -2, SYSUTCDATETIME())),
        (2, 'PLACED',           'ACCEPTED',         5,    NULL,                         DATEADD(MINUTE, -95, SYSUTCDATETIME())),
        (2, 'ACCEPTED',         'PREPARING',        5,    NULL,                         DATEADD(MINUTE, -80, SYSUTCDATETIME())),
        (2, 'PREPARING',        'READY_FOR_PICKUP', 5,    N'Đơn đã sẵn sàng.',          DATEADD(MINUTE, -60, SYSUTCDATETIME())),

        (3, NULL,               'PENDING_PAYMENT',  9,    NULL,                         DATEADD(MINUTE, -25, SYSUTCDATETIME())),
        (3, 'PENDING_PAYMENT',  'PLACED',           NULL, N'Thanh toán đã xác nhận.',   DATEADD(MINUTE, -24, SYSUTCDATETIME())),
        (3, 'PLACED',           'ACCEPTED',         5,    NULL,                         DATEADD(MINUTE, -20, SYSUTCDATETIME())),
        (3, 'ACCEPTED',         'PREPARING',        5,    NULL,                         DATEADD(MINUTE, -15, SYSUTCDATETIME())),

        (4, NULL,               'PENDING_PAYMENT', 10,    NULL,                         DATEADD(MINUTE, -5, SYSUTCDATETIME())),

        (5, NULL,               'PENDING_PAYMENT',  9,    NULL,                         DATEADD(DAY, -2, SYSUTCDATETIME())),
        (5, 'PENDING_PAYMENT',  'PLACED',           NULL, N'Thanh toán đã xác nhận.',   DATEADD(DAY, -2, SYSUTCDATETIME())),
        (5, 'PLACED',           'REJECTED',         5,    N'Đã hết bánh mì thịt nướng.', DATEADD(DAY, -2, SYSUTCDATETIME()));
END;
GO


/* ============================================================
   8. SIDEWALK WORKFLOWS (SIDE-06, 09..13, WARD-09, 16..18)
   Something in every queue and list the vendor and ward screens show, so no
   screen opens empty. Registration 10 is vendor 2's APPROVED registration with
   no contract: the natural receiver of a slot transfer and a vendor who can hold
   a slot and apply for one.
   ============================================================ */

-- Registration 10 itself is created with the other registrations, above: the AIC-07
-- occupancy history files rental applications against it before this section runs.

-- Evidence for registration 10, and the CCCD back / portrait for registration 2 (eKYC).
-- The files are the placeholders scripts/setup-local-db.ps1 writes; several rows share one.
IF NOT EXISTS (SELECT 1 FROM RegistrationEvidence WHERE registration_id = 10)
    INSERT INTO RegistrationEvidence (registration_id, evidence_type, file_url, uploaded_at, retention_expires_at)
    VALUES (10, 'IDENTITY_DOCUMENT', '/api/uploads/evidence/6/0000000000000000000000000000ab04.jpg',
            DATEADD(DAY, -12, SYSUTCDATETIME()), DATEADD(DAY, 718, SYSUTCDATETIME()));
IF NOT EXISTS (SELECT 1 FROM RegistrationEvidence WHERE registration_id = 2 AND evidence_type = 'IDENTITY_DOCUMENT_BACK')
    INSERT INTO RegistrationEvidence (registration_id, evidence_type, file_url, uploaded_at, retention_expires_at)
    VALUES (2, 'IDENTITY_DOCUMENT_BACK', '/api/uploads/evidence/53/0000000000000000000000000000ab09.jpg',
            DATEADD(DAY, -3, SYSUTCDATETIME()), DATEADD(DAY, 727, SYSUTCDATETIME()));
IF NOT EXISTS (SELECT 1 FROM RegistrationEvidence WHERE registration_id = 2 AND evidence_type = 'PORTRAIT_SELFIE')
    INSERT INTO RegistrationEvidence (registration_id, evidence_type, file_url, uploaded_at, retention_expires_at)
    VALUES (2, 'PORTRAIT_SELFIE', '/api/uploads/evidence/53/0000000000000000000000000000ab09.jpg',
            DATEADD(DAY, -3, SYSUTCDATETIME()), DATEADD(DAY, 727, SYSUTCDATETIME()));
GO

-- SIDE-11 / WARD-16: one proposal of each review state. A proposal must carry its
-- photo (CK_SidewalkSlots_ProposalCoherent) and takes the VP-{zone}-{timestamp} code
-- the API generates.
IF NOT EXISTS (SELECT 1 FROM SidewalkSlots WHERE slot_id = 28)
BEGIN
    SET IDENTITY_INSERT SidewalkSlots ON;
    INSERT INTO SidewalkSlots
        (slot_id, slot_code, zone_id, latitude, longitude, width_meters, length_meters,
         slot_status, source, proposed_by_registration_id, proposal_review_status,
         proposal_photo_url, proposal_reviewed_by, proposal_review_reason, created_at)
    VALUES
        -- On the west sidewalk, 2 m inside the kerb like BD-01..10 (29 further north;
        -- 30 against the transformer it was rejected for).
        (28, 'VP-1-20260101000000001', 1, 16.074251, 108.224508, 2.00, 2.50,
            'AVAILABLE', 'VENDOR_PROPOSED', 1, 'PENDING',
            '/api/uploads/evidence/5/0000000000000000000000000000ab01.jpg', NULL, NULL,
            DATEADD(DAY, -1, SYSUTCDATETIME())),
        (29, 'VP-1-20260101000000002', 1, 16.074044, 108.224542, 2.00, 2.50,
            'AVAILABLE', 'VENDOR_PROPOSED', 10, 'APPROVED',
            '/api/uploads/evidence/6/0000000000000000000000000000ab04.jpg', 2,
            N'Vị trí phù hợp quy hoạch, đủ 1,5 m lối đi bộ.',
            DATEADD(DAY, -9, SYSUTCDATETIME())),
        (30, 'VP-1-20260101000000003', 1, 16.072866, 108.224736, 2.00, 2.50,
            'AVAILABLE', 'VENDOR_PROPOSED', 10, 'REJECTED',
            '/api/uploads/evidence/6/0000000000000000000000000000ab04.jpg', 2,
            N'Vị trí nằm trong hành lang an toàn của trạm biến áp.',
            DATEADD(DAY, -15, SYSUTCDATETIME()));
    SET IDENTITY_INSERT SidewalkSlots OFF;
END;
GO

-- Holds on two Bạch Đằng slots. Real holds last 15 minutes (SlotHolds:TtlMinutes); these use a
-- day so the demo still shows them after the seed has been loaded for a while.
IF NOT EXISTS (SELECT 1 FROM SlotHolds)
    INSERT INTO SlotHolds (slot_id, registration_id, held_at, expires_at) VALUES
        (5, 10, SYSUTCDATETIME(), DATEADD(DAY, 1, SYSUTCDATETIME())),
        (6,  1, SYSUTCDATETIME(), DATEADD(DAY, 1, SYSUTCDATETIME()));
GO

-- SIDE-12/13, WARD-18: contract 1 is on offer to vendor 2 (PENDING), contract 2 has been
-- accepted by vendor 2 and waits for the ward, and an older offer to vendor 4 was
-- rejected because vendor 4 has no approved registration (BR-26).
IF NOT EXISTS (SELECT 1 FROM SlotTransferRequests)
BEGIN
    SET IDENTITY_INSERT SlotTransferRequests ON;
    INSERT INTO SlotTransferRequests
        (transfer_id, contract_id, from_vendor_id, to_vendor_id, transfer_status, initiated_at,
         accepted_at, reviewed_by, review_decision_reason, reviewed_at)
    VALUES
        (1, 1, 1, 2, 'PENDING',              DATEADD(DAY,  -1, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (2, 2, 1, 2, 'ACCEPTED_BY_RECEIVER', DATEADD(DAY,  -3, SYSUTCDATETIME()), DATEADD(DAY, -2, SYSUTCDATETIME()), NULL, NULL, NULL),
        (3, 1, 1, 4, 'REJECTED',             DATEADD(DAY, -20, SYSUTCDATETIME()), DATEADD(DAY, -19, SYSUTCDATETIME()), 2,
            N'Người nhận chưa có hồ sơ đăng ký được duyệt (BR-26).', DATEADD(DAY, -18, SYSUTCDATETIME()));
    SET IDENTITY_INSERT SlotTransferRequests OFF;
END;
GO

-- SIDE-06 / WARD-09: an open renewal on contract 1, and a past rejected one on contract 2.
IF NOT EXISTS (SELECT 1 FROM RenewalRequests)
BEGIN
    SET IDENTITY_INSERT RenewalRequests ON;
    INSERT INTO RenewalRequests
        (renewal_id, contract_id, requested_term_days, renewal_status, new_end_date,
         reviewed_by, review_decision_reason, reviewed_at, created_at)
    VALUES
        (1, 1, 90, 'PENDING',  NULL, NULL, NULL, NULL, DATEADD(DAY, -1, SYSUTCDATETIME())),
        (2, 2, 60, 'REJECTED', NULL, 2,
            N'Hợp đồng còn hơn 150 ngày, chưa đến thời điểm gia hạn.',
            DATEADD(DAY, -8, SYSUTCDATETIME()), DATEADD(DAY, -9, SYSUTCDATETIME()));
    SET IDENTITY_INSERT RenewalRequests OFF;
END;
GO

-- SIDE-09/10 / WARD-17: two places of Cô Lan's household (business locations 1 and 2) each ask
-- to move next to the same slot (HD-01), so the ward has a conflict to settle. The second one
-- has already been queued (UNDER_REVIEW). One open request per location (Bước 2).
IF NOT EXISTS (SELECT 1 FROM AddressChangeRequests)
BEGIN
    SET IDENTITY_INSERT AddressChangeRequests ON;
    INSERT INTO AddressChangeRequests
        (address_change_id, registration_id, new_address, new_latitude, new_longitude,
         released_contract_id, requested_new_slot_id, change_status, conflict_resolution_note,
         reviewed_by, reviewed_at, created_at, location_id)
    VALUES
        (1, 1, N'200 Hoàng Diệu, Phường Hải Châu, Đà Nẵng', 16.059417, 108.217017,
            1, 21, 'PENDING', NULL, NULL, NULL, DATEADD(DAY, -2, SYSUTCDATETIME()), 1),
        (2, 1, N'204 Hoàng Diệu, Phường Hải Châu, Đà Nẵng', 16.059437, 108.217047,
            2, 21, 'UNDER_REVIEW', N'Xếp hàng chờ theo thứ tự nộp hồ sơ, ưu tiên hồ sơ nộp trước.',
            2, DATEADD(DAY, -1, SYSUTCDATETIME()), DATEADD(DAY, -1, SYSUTCDATETIME()), 2);
    SET IDENTITY_INSERT AddressChangeRequests OFF;
END;
GO


/* ============================================================
   9. WARD COMPLIANCE (WARD-11, 12, 13, FEE-04, FEE-05)
   Scans, violations and penalties in every state: awaiting sanction, unpaid,
   paid, recorded against an unidentified occupier, and raised from a customer
   report. Fictional data throughout.
   ============================================================ */

-- Customer and community reports (BUY-05, BUY-07, WARD-19): one of each kind the ward inbox
-- shows. Officer 2 (ward 10) handles them all.
--   1: PENDING, GENERAL, past its handling target (the "quá hạn" filter has a row)
--   2: REVIEWED / VIOLATION_RECORDED: violation 4 below was raised from it (source_report_id 2)
--   3: DISMISSED, with the reason the reporter reads
--   4: PENDING OVERCHARGE with full price evidence: 2 suất Bún chả Hà Nội posted at 45.000đ
--      (price history row 7, in force at purchase) = 90.000đ, charged 120.000đ
--   5: REVIEWED / MEDIATED OVERCHARGE: the vendor refunded the 20.000đ difference at the stall
--   6: REVIEWED / NOT_CONFIRMED: the officer went but the stall was already back inside its
--      slot, so nothing could be recorded; BD-01 stays on the unannounced follow-up inspection
--      list until follow_up_due_on (WARD-19, a citizen's report is a lead, not a record)
-- due_at is the end (UTC+7) of a Vietnamese day about 7 working days after the report: the API
-- computes it from BusinessCalendar; here it is written as calendar days so the seed has no
-- holiday table to consult. At most one PENDING report per reporter and vendor
-- (UQ_VendorReports_OnePendingPerReporter): 1 is customer 9's, 4 is customer 10's.
IF NOT EXISTS (SELECT 1 FROM VendorReports)
BEGIN
    DECLARE @todayVn DATE = CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE);
    SET IDENTITY_INSERT VendorReports ON;
    INSERT INTO VendorReports
        (report_id, reporter_user_id, vendor_id, slot_id, scanned_permit_id, report_reason,
         report_status, reviewed_by, reviewed_at, created_at,
         report_type, menu_item_id, price_history_id, quantity, posted_amount, charged_amount, purchased_at,
         due_at, resolution, resolution_note, refund_amount, follow_up_due_on)
    VALUES
        (1, 9,  1,  NULL, NULL, N'Ô bày hàng lấn ra lối đi bộ vào giờ cao điểm buổi sáng.',
            'PENDING', NULL, NULL, DATEADD(DAY, -12, SYSUTCDATETIME()),
            'GENERAL', NULL, NULL, NULL, NULL, NULL, NULL,
            DATEADD(HOUR, 17, CAST(DATEADD(DAY, -3, @todayVn) AS DATETIME2)), NULL, NULL, NULL, NULL),
        (2, 10, NULL, 9, NULL, N'Có người bày bán tại ô BD-09 nhưng không thấy giấy phép.',
            'REVIEWED', 2, DATEADD(DAY, -3, SYSUTCDATETIME()), DATEADD(DAY, -4, SYSUTCDATETIME()),
            'GENERAL', NULL, NULL, NULL, NULL, NULL, NULL,
            DATEADD(HOUR, 17, CAST(DATEADD(DAY, 5, @todayVn) AS DATETIME2)),
            'VIOLATION_RECORDED', N'Đã lập biên bản vi phạm số 4 tại ô BD-09.', NULL, NULL),
        (3, 9,  1,  NULL, 2, N'Nghi ngờ giấy phép giả.',
            'DISMISSED', 2, DATEADD(DAY, -6, SYSUTCDATETIME()), DATEADD(DAY, -7, SYSUTCDATETIME()),
            'GENERAL', NULL, NULL, NULL, NULL, NULL, NULL,
            DATEADD(HOUR, 17, CAST(DATEADD(DAY, 2, @todayVn) AS DATETIME2)),
            'DISMISSED', N'Cán bộ đã đối chiếu tại quầy: giấy phép còn hiệu lực và mã QR khớp với hệ thống, không có dấu hiệu giả mạo.', NULL, NULL),
        (4, 10, 1,  8, 2, N'Gọi 2 suất bún chả Hà Nội, bảng giá ghi 45.000đ một suất nhưng bị tính 120.000đ.',
            'PENDING', NULL, NULL, DATEADD(HOUR, -25, SYSUTCDATETIME()),
            'OVERCHARGE', 7, 7, 2, 90000, 120000, DATEADD(HOUR, -26, SYSUTCDATETIME()),
            DATEADD(HOUR, 17, CAST(DATEADD(DAY, 8, @todayVn) AS DATETIME2)), NULL, NULL, NULL, NULL),
        (5, 9,  1,  1, 1, N'Mua 2 ổ bánh mì thịt nướng, bảng giá 25.000đ một ổ nhưng bị lấy 70.000đ.',
            'REVIEWED', 2, DATEADD(DAY, -4, SYSUTCDATETIME()), DATEADD(DAY, -5, SYSUTCDATETIME()),
            'OVERCHARGE', 1, 1, 2, 50000, 70000, DATEADD(HOUR, -121, SYSUTCDATETIME()),
            DATEADD(HOUR, 17, CAST(DATEADD(DAY, 4, @todayVn) AS DATETIME2)),
            'MEDIATED', N'Người bán xác nhận tính nhầm, đã hoàn lại 20.000đ cho khách tại quầy và cam kết treo bảng giá rõ ràng.', 20000, NULL),
        (6, 9,  1,  1, NULL, N'Quầy bánh mì ô BD-01 kê thêm bàn ra sát lòng đường lúc 6 giờ sáng.',
            'REVIEWED', 2, DATEADD(DAY, -2, SYSUTCDATETIME()), DATEADD(DAY, -3, SYSUTCDATETIME()),
            'GENERAL', NULL, NULL, NULL, NULL, NULL, NULL,
            DATEADD(HOUR, 17, CAST(DATEADD(DAY, 6, @todayVn) AS DATETIME2)),
            'NOT_CONFIRMED', N'Cán bộ đến ô BD-01 lúc 7 giờ 40: bàn ghế đã thu vào trong ô, không xác lập được vi phạm. Đưa ô vào danh sách kiểm tra lại đột xuất 7 ngày.',
            NULL, DATEADD(DAY, 5, @todayVn));
    SET IDENTITY_INSERT VendorReports OFF;
END;
GO

-- WARD-11 / BUY-02 scan history. Scan 3 was taken about 95 m from the slot it belongs to,
-- the sort of drift AIC-06 is meant to flag. Scan 6 is a forged code that matched nothing.
-- Permit 1's scans 7-8 repeat that same ~95 m-north spot (AIC-06: 3 off-tolerance scans in
-- one direction reads as CONSISTENT_DIRECTION -- "may have moved"); permit 2's scans 9-11 sit
-- ~30 m off in three different directions that cancel out (SCATTERED -- GPS noise, not a move).
IF NOT EXISTS (SELECT 1 FROM PermitScanLogs)
    INSERT INTO PermitScanLogs (permit_id, qr_payload, scanned_by, scan_context, scan_result, latitude, longitude, scanned_at)
    VALUES
        (1, 'SEED-PERMIT-CONTRACT-1-DO-NOT-SCAN', 2,    'WARD_INSPECTION', 'VALID', 16.072629, 108.224770, DATEADD(DAY, -20, SYSUTCDATETIME())),
        (1, 'SEED-PERMIT-CONTRACT-1-DO-NOT-SCAN', 2,    'WARD_INSPECTION', 'VALID', 16.072624, 108.224772, DATEADD(DAY,  -9, SYSUTCDATETIME())),
        (1, 'SEED-PERMIT-CONTRACT-1-DO-NOT-SCAN', 2,    'WARD_INSPECTION', 'VALID', 16.072595, 108.224184, DATEADD(DAY,  -2, SYSUTCDATETIME())),
        (2, 'SEED-PERMIT-CONTRACT-2-DO-NOT-SCAN', 2,    'WARD_INSPECTION', 'VALID', 16.073558, 108.224582, DATEADD(DAY,  -5, SYSUTCDATETIME())),
        (2, 'SEED-PERMIT-CONTRACT-2-DO-NOT-SCAN', 9,    'PUBLIC_CHECK',    'VALID', NULL,      NULL,       DATEADD(DAY,  -1, SYSUTCDATETIME())),
        (NULL, 'FORGED-QR-DEMO-0001',             NULL, 'PUBLIC_CHECK',    'NOT_FOUND', NULL,  NULL,       DATEADD(DAY,  -1, SYSUTCDATETIME())),
        (1, 'SEED-PERMIT-CONTRACT-1-DO-NOT-SCAN', 2,    'WARD_INSPECTION', 'VALID', 16.072599, 108.224182, DATEADD(DAY,  -6, SYSUTCDATETIME())),
        (1, 'SEED-PERMIT-CONTRACT-1-DO-NOT-SCAN', 2,    'WARD_INSPECTION', 'VALID', 16.072590, 108.224188, DATEADD(DAY,  -1, SYSUTCDATETIME())),
        (2, 'SEED-PERMIT-CONTRACT-2-DO-NOT-SCAN', 2,    'WARD_INSPECTION', 'VALID', 16.073548, 108.224397, DATEADD(DAY,  -7, SYSUTCDATETIME())),
        (2, 'SEED-PERMIT-CONTRACT-2-DO-NOT-SCAN', 2,    'WARD_INSPECTION', 'VALID', 16.073799, 108.224644, DATEADD(DAY,  -4, SYSUTCDATETIME())),
        (2, 'SEED-PERMIT-CONTRACT-2-DO-NOT-SCAN', 9,    'PUBLIC_CHECK',    'VALID', 16.073334, 108.224709, DATEADD(DAY,  -2, SYSUTCDATETIME()));
GO

/* ============================================================
   9. WARD COMPLIANCE, CONTINUED: A CONTRACT WITHOUT A SCHEDULE, VIOLATIONS, PENALTIES
   (WARD-12, FEE-01/04/05, SYS-03)

   Violations 1 and 2 are on the contracts that exist; 3 is a customer report taken
   outside the app (no report row); 4 was raised from report 2 and names only a slot, so
   it has no penalty at all. Of the penalties, 1 is paid, 2 unpaid and 3 waived. Their
   payments are in section 12.

   Contracts 1 and 2 already carry a hand-written fee schedule, which makes them
   useful for reading screens but useless for exercising SYS-03: regenerating a
   schedule that has PAID instalments is refused on purpose. Contract 3 below is
   therefore created with no schedule at all, as the target for generation.
   ============================================================ */

-- Contract 3: vendor 1, slot BD-05, 60 days from today, deliberately WITHOUT a
-- fee schedule so SYS-03 can generate one. TR_RentalContracts_NoOverlap is happy:
-- slot 5 is let to nobody else.
IF NOT EXISTS (SELECT 1 FROM RentalApplications WHERE application_id = 4)
BEGIN
    SET IDENTITY_INSERT RentalApplications ON;
    INSERT INTO RentalApplications
        (application_id, registration_id, slot_id, application_method, requested_term_days,
         application_status, reviewed_by, review_decision_reason, reviewed_at,
         created_at, commitments_accepted_at)
    VALUES
        (4, 1, 5, 'MANUAL_SELECTED', 60, 'APPROVED', 2,
            N'Duyệt để minh hoạ sinh lịch phí (SYS-03).',
            SYSUTCDATETIME(), DATEADD(DAY, -1, SYSUTCDATETIME()), DATEADD(DAY, -1, SYSUTCDATETIME()));
    SET IDENTITY_INSERT RentalApplications OFF;
END;
GO

IF NOT EXISTS (SELECT 1 FROM RentalContracts WHERE contract_id = 3)
BEGIN
    SET IDENTITY_INSERT RentalContracts ON;
    INSERT INTO RentalContracts
        (contract_id, application_id, slot_id, vendor_id, start_date, end_date, contract_status, created_at,
         slot_latitude, slot_longitude, slot_width_meters, slot_length_meters, slot_bearing_degrees)
    SELECT v.*, s.latitude, s.longitude, s.width_meters, s.length_meters, s.bearing_degrees
    FROM (VALUES
        (3, 4, 5, 1, CAST(SYSUTCDATETIME() AS DATE),
                     DATEADD(DAY, 59, CAST(SYSUTCDATETIME() AS DATE)), 'ACTIVE', SYSUTCDATETIME())
    ) AS v (contract_id, application_id, slot_id, vendor_id, start_date, end_date, contract_status, created_at)
    JOIN SidewalkSlots s ON s.slot_id = v.slot_id;
    SET IDENTITY_INSERT RentalContracts OFF;
END;
GO

/* WARD-12 records. CK_Violations_HasTarget: each row must name a contract, a slot
   or a vendor. V4 names only a slot — the unlicensed-occupation case — and so
   deliberately has no penalty: TR_Penalties_RequireIdentifiedOffender refuses to
   bill someone the ward cannot identify. */
IF NOT EXISTS (SELECT 1 FROM Violations)
BEGIN
    SET IDENTITY_INSERT Violations ON;
    INSERT INTO Violations
        (violation_id, contract_id, slot_id, vendor_id, violation_type, description,
         evidence_url, recorded_by, source, source_report_id, recorded_at, verification_note)
    VALUES
        (1, 1, 1, 1, 'OUTSIDE_SLOT',
            N'Bày hàng lấn sang ô bên cạnh khoảng 0,8 m trong giờ cao điểm.',
            NULL, 2, 'ON_SITE', NULL, DATEADD(DAY, -20, SYSUTCDATETIME()), NULL),
        (2, 2, 8, 1, 'BLOCK_PEDESTRIAN',
            N'Kê bàn ghế chiếm hết lối đi bộ, không chừa đủ 1,5 m.',
            NULL, 2, 'ON_SITE', NULL, DATEADD(DAY, -5, SYSUTCDATETIME()), NULL),
        -- A citizen's report is a lead, not the basis of a record (Điều 58 Luật XLVPHC): 3 and 4
        -- rest on what the officer verified, written down as Điều 59 asks.
        (3, 1, 1, 1, 'WASTE_DISPOSAL',
            N'Người dân phản ánh đổ nước thải ra vỉa hè cuối buổi bán.',
            NULL, 2, 'CUSTOMER_REPORT', NULL, DATEADD(DAY, -12, SYSUTCDATETIME()),
            N'Cán bộ đến ô BD-01 cuối buổi bán, thấy vệt nước thải từ quầy chảy ra vỉa hè; chủ hộ thừa nhận đổ nước rửa ra vỉa hè và ký biên bản làm việc.'),
        -- Raised from report 2 (WARD-19), which it closed as VIOLATION_RECORDED. BD-09 has no
        -- permit to scan, so the officer's own finding at the slot is the verification note.
        (4, NULL, 9, NULL, 'NO_PERMIT',
            N'Xe đẩy bán hàng tại ô BD-09 không xuất trình được giấy phép; chưa xác định được chủ.',
            NULL, 2, 'CUSTOMER_REPORT', 2, DATEADD(DAY, -3, SYSUTCDATETIME()),
            N'Cán bộ có mặt tại ô BD-09 sau khi nhận phản ánh: xe đẩy đang bán hàng, người bán không xuất trình được giấy phép, ô không có hợp đồng thuê trên hệ thống.');
    SET IDENTITY_INSERT Violations OFF;

    -- Mẫu biên bản số 01: the number and place the recording workflow sets ("0001/BB-VPHC-2026",
    -- "BD-01 - Đường Bạch Đằng"), so the seeded records print complete.
    UPDATE v
    SET bien_ban_so = RIGHT(N'000' + CAST(v.violation_id AS NVARCHAR(10)), 4) + N'/BB-VPHC-'
                      + CAST(YEAR(DATEADD(HOUR, 7, v.recorded_at)) AS NVARCHAR(4)),
        prepared_location = s.slot_code + N' - ' + z.zone_name
    FROM Violations v
    JOIN SidewalkSlots s ON s.slot_id = v.slot_id
    JOIN PricingZones z ON z.zone_id = s.zone_id
    WHERE v.violation_id BETWEEN 1 AND 4;
END;
GO

-- The State Treasury account Phường Hải Châu's sanction decisions name (Điều 78 Luật XLVPHC). The
-- ward rows are reference data from the schema script, so the demo account is set here; a real
-- deployment enters the ward's own account in Thu phí → Kho bạc (sanction authority only).
IF EXISTS (SELECT 1 FROM AdministrativeUnits WHERE unit_id = 10 AND treasury_account_number IS NULL)
    UPDATE AdministrativeUnits
    SET treasury_account_number = N'3511.0.0000000',
        treasury_account_name = N'Kho bạc Nhà nước khu vực (dữ liệu demo)'
    WHERE unit_id = 10;
GO

-- WARD-13 penalties. The amount is the ward's rate at the time, frozen on the row (BR-33);
-- the signer comes from the officer's account, as the sanction workflow does.
/* BR-33: the amount is looked up from the ward's open rate and then frozen, so a
   later rate change never rewrites an issued penalty. */
IF NOT EXISTS (SELECT 1 FROM Penalties)
BEGIN
    SET IDENTITY_INSERT Penalties ON;
    INSERT INTO Penalties
        (penalty_id, violation_id, penalty_schedule_id, amount, penalty_status, created_at, paid_at,
         waived_by, waiver_reason, waived_at, payment_due_date, treasury_account_number, treasury_account_name,
         decision_number, signer_name, signer_title)
    SELECT
        source.penalty_id,
        source.violation_id,
        rate.penalty_schedule_id,
        rate.penalty_amount,
        source.penalty_status,
        source.created_at,
        source.paid_at,
        source.waived_by,
        source.waiver_reason,
        source.waived_at,
        -- Điều 73 Luật XLVPHC: 10 days to pay; the Treasury account as the ward's decisions name it.
        CAST(DATEADD(DAY, 10, DATEADD(HOUR, 7, source.created_at)) AS DATE),
        N'3511.0.0000000',
        N'Kho bạc Nhà nước khu vực (dữ liệu demo)',
        -- The Quyết định xử phạt behind each fine, signed by the ward's sanction authority (user 2).
        RIGHT(N'0' + CAST(source.penalty_id AS NVARCHAR(10)), 2) + N'/QĐ-XPHC',
        signer.full_name,
        signer.sanction_authority_title
    FROM (VALUES
        (CAST(1 AS BIGINT), CAST(1 AS BIGINT), 'OUTSIDE_SLOT', 'PAID',
            DATEADD(DAY, -20, SYSUTCDATETIME()), DATEADD(DAY, -18, SYSUTCDATETIME()),
            CAST(NULL AS BIGINT), CAST(NULL AS NVARCHAR(500)), CAST(NULL AS DATETIME2)),
        (CAST(2 AS BIGINT), CAST(2 AS BIGINT), 'BLOCK_PEDESTRIAN', 'UNPAID',
            DATEADD(DAY, -5, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        -- CK_Penalties_WaiverEvidence: a waived penalty must carry who, why and when.
        (CAST(3 AS BIGINT), CAST(3 AS BIGINT), 'WASTE_DISPOSAL', 'WAIVED',
            DATEADD(DAY, -12, SYSUTCDATETIME()), NULL,
            CAST(2 AS BIGINT), N'Hộ kinh doanh đã khắc phục ngay trong ngày, nhắc nhở lần đầu.',
            DATEADD(DAY, -11, SYSUTCDATETIME()))
    ) AS source(penalty_id, violation_id, violation_type, penalty_status,
                created_at, paid_at, waived_by, waiver_reason, waived_at)
    JOIN PenaltyFeeSchedules rate
        ON rate.ward_unit_id = 10
       AND rate.violation_type = source.violation_type
       AND rate.effective_to IS NULL
    JOIN UserAccounts signer ON signer.user_id = 2;
    SET IDENTITY_INSERT Penalties OFF;
END;
GO


/* ============================================================
   10. BUSINESS REGISTRATION: MAU SO 01 AND eKYC (REG-01/02, WARD-04/05)
   Registrations 1, 2, 4 and 10 carry the owner-identity fields. Approved ones
   (1, 10) were confirmed by an officer against the physical CCCD; 2 and 4 were
   not, so the ward still has to confirm identity before it can approve them.
   Registration 3 is left blank on purpose to show an incomplete form. The ID
   numbers are fictional, and each person is in one live registration only (BR-06,
   RegistrationIdentityClaims at the end of this section). Registration 4's card reads
   a different number than the one declared (KycVerificationResults below).
   ============================================================ */

UPDATE BusinessRegistrations SET
    id_type = 'CCCD', id_number = '048185000001', id_issued_date = '2021-05-20',
    id_issued_place = N'Cục Cảnh sát QLHC về TTXH', owner_date_of_birth = '1985-03-12',
    owner_gender = N'FEMALE', owner_ethnicity = N'Kinh',
    permanent_address = N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng',
    contact_address = N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng',
    business_line = N'Bán lẻ bánh mì, xôi ăn sáng', business_line_code = '5610',
    capital_amount = 20000000, labor_count = 2, planned_start_date = '2026-08-01',
    biometric_consent_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    food_safety_commitment_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    id_expiry_date = '2045-03-12', current_address = N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng',
    commit_data_sharing_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    commit_eligibility_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    commit_premises_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    commit_truthful_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    ethnicity_consent_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    id_image_consent_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    ocr_confirmed_at = DATEADD(DAY, -32, SYSUTCDATETIME()),
    registration_form = 'HOUSEHOLD',
    identity_verified_by = 2, identity_verified_at = DATEADD(DAY, -28, SYSUTCDATETIME()),
    identity_verification_note = N'Đã đối chiếu CCCD gắn chip với người đến làm việc.'
WHERE registration_id = 1 AND id_number IS NULL;

UPDATE BusinessRegistrations SET
    id_type = 'CCCD', id_number = '048078000021', id_issued_date = '2022-03-04',
    id_issued_place = N'Cục Cảnh sát QLHC về TTXH', owner_date_of_birth = '1978-04-16',
    owner_gender = N'MALE', owner_ethnicity = N'Kinh',
    permanent_address = N'31 Lê Duẩn, Phường Hải Châu, Đà Nẵng',
    contact_address = N'31 Lê Duẩn, Phường Hải Châu, Đà Nẵng',
    business_line = N'Bán nước mía, nước ép trái cây', business_line_code = '5630',
    capital_amount = 8000000, labor_count = 1, planned_start_date = '2026-10-01',
    biometric_consent_at = DATEADD(DAY, -3, SYSUTCDATETIME()),
    food_safety_commitment_at = DATEADD(DAY, -3, SYSUTCDATETIME()),
    id_expiry_date = '2038-04-16', current_address = N'31 Lê Duẩn, Phường Hải Châu, Đà Nẵng',
    commit_data_sharing_at = DATEADD(DAY, -3, SYSUTCDATETIME()),
    commit_eligibility_at = DATEADD(DAY, -3, SYSUTCDATETIME()),
    commit_truthful_at = DATEADD(DAY, -3, SYSUTCDATETIME()),
    ethnicity_consent_at = DATEADD(DAY, -3, SYSUTCDATETIME()),
    id_image_consent_at = DATEADD(DAY, -3, SYSUTCDATETIME()),
    ocr_confirmed_at = DATEADD(DAY, -3, SYSUTCDATETIME())
WHERE registration_id = 2 AND id_number IS NULL;

UPDATE BusinessRegistrations SET
    id_type = 'CCCD', id_number = '048079000002', id_issued_date = '2022-01-15',
    id_issued_place = N'Cục Cảnh sát QLHC về TTXH', owner_date_of_birth = '1979-11-02',
    owner_gender = N'MALE', owner_ethnicity = N'Kinh',
    permanent_address = N'56 Lê Duẩn, Phường Hải Châu, Đà Nẵng',
    contact_address = N'56 Lê Duẩn, Phường Hải Châu, Đà Nẵng',
    business_line = N'Bán nước ép trái cây lưu động', business_line_code = '5630',
    capital_amount = 6000000, labor_count = 1, planned_start_date = '2026-09-15',
    biometric_consent_at = DATEADD(DAY, -12, SYSUTCDATETIME()),
    food_safety_commitment_at = DATEADD(DAY, -12, SYSUTCDATETIME()),
    id_expiry_date = '2039-11-02', current_address = N'56 Lê Duẩn, Phường Hải Châu, Đà Nẵng',
    commit_data_sharing_at = DATEADD(DAY, -12, SYSUTCDATETIME()),
    commit_eligibility_at = DATEADD(DAY, -12, SYSUTCDATETIME()),
    commit_truthful_at = DATEADD(DAY, -12, SYSUTCDATETIME()),
    ethnicity_consent_at = DATEADD(DAY, -12, SYSUTCDATETIME()),
    id_image_consent_at = DATEADD(DAY, -12, SYSUTCDATETIME()),
    ocr_confirmed_at = DATEADD(DAY, -12, SYSUTCDATETIME()),
    identity_verified_by = 2, identity_verified_at = DATEADD(DAY, -8, SYSUTCDATETIME()),
    identity_verification_note = N'Đã đối chiếu CCCD với người đến làm việc.'
WHERE registration_id = 10 AND id_number IS NULL;

UPDATE BusinessRegistrations SET
    id_type = 'CCCD', id_number = '048090000025', id_issued_date = '2021-09-09',
    id_issued_place = N'Cục Cảnh sát QLHC về TTXH', owner_date_of_birth = '1990-07-25',
    owner_gender = N'MALE', owner_ethnicity = N'Kinh',
    permanent_address = N'9 Trần Phú, Phường Hải Châu, Đà Nẵng',
    contact_address = N'9 Trần Phú, Phường Hải Châu, Đà Nẵng',
    business_line = N'Bán bún, phở gánh', business_line_code = '5610',
    capital_amount = 5000000, labor_count = 1, planned_start_date = '2026-10-10',
    biometric_consent_at = DATEADD(DAY, -5, SYSUTCDATETIME()),
    food_safety_commitment_at = DATEADD(DAY, -5, SYSUTCDATETIME()),
    id_expiry_date = '2030-07-25', current_address = N'9 Trần Phú, Phường Hải Châu, Đà Nẵng',
    commit_data_sharing_at = DATEADD(DAY, -5, SYSUTCDATETIME()),
    commit_eligibility_at = DATEADD(DAY, -5, SYSUTCDATETIME()),
    commit_truthful_at = DATEADD(DAY, -5, SYSUTCDATETIME()),
    ethnicity_consent_at = DATEADD(DAY, -5, SYSUTCDATETIME()),
    id_image_consent_at = DATEADD(DAY, -5, SYSUTCDATETIME()),
    ocr_confirmed_at = DATEADD(DAY, -5, SYSUTCDATETIME())
WHERE registration_id = 4 AND id_number IS NULL;
GO

-- Mau so 01 "Thanh vien ho gia dinh": registration 1 is registered by the household together
-- (registration_form = HOUSEHOLD), so the table lists the household head too (ghi chú 5, is_owner = 1).
IF NOT EXISTS (SELECT 1 FROM BusinessRegistrationHouseholdMembers)
    INSERT INTO BusinessRegistrationHouseholdMembers
        (registration_id, full_name, date_of_birth, id_number, relationship_to_owner, capital_contribution,
         gender, nationality, ethnicity, permanent_address, current_address, is_owner)
    VALUES
        (1, N'Phạm Thị Lan',  '1985-03-12', '048185000001', N'Chủ hộ', 10000000,
            N'FEMALE', N'Việt Nam', N'Kinh', N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng',
            N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng', 1),
        (1, N'Phạm Văn Hùng', '1983-06-18', '048083000011', N'Chồng', 8000000,
            N'MALE', N'Việt Nam', N'Kinh', N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng',
            N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng', 0),
        (1, N'Phạm Thị Bích',  '2003-01-09', '048303000012', N'Con',    2000000,
            N'FEMALE', N'Việt Nam', N'Kinh', N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng',
            N'123 Bạch Đằng, Phường Hải Châu, Đà Nẵng', 0);
GO

-- Mau so 01 muc 4: each filled registration's business line is its main line, coded from
-- BusinessLineCatalog (reference data in the schema script). BusinessRegistrations.business_line
-- and business_line_code mirror the main line for older readers.
IF NOT EXISTS (SELECT 1 FROM RegistrationBusinessLines)
    INSERT INTO RegistrationBusinessLines (registration_id, line_code, line_name, is_main)
    VALUES
        (1,  '5610', N'Bán lẻ bánh mì, xôi ăn sáng',     1),
        (2,  '5630', N'Bán nước mía, nước ép trái cây',  1),
        (10, '5630', N'Bán nước ép trái cây lưu động',   1),
        (4,  '5610', N'Bán bún, phở gánh',               1);
GO

-- Recorded outcomes of the AI checks (decision support only, BR-41). Registration 2 passes;
-- registration 4 does not: the card reads a different number than the one declared and VNPT
-- did not accept the portrait as a live person (it suspects a photo of a photo). The ward
-- screen should flag it without deciding.
IF NOT EXISTS (SELECT 1 FROM KycVerificationResults)
    INSERT INTO KycVerificationResults
        (user_id, registration_id, check_type, provider, is_match, similarity_percent,
         confidence_percent, extracted_id_number, warnings, created_at)
    VALUES
        (53, 2, 'ID_CARD_OCR', N'VNPT eKYC', NULL, NULL, 92, '048078000021', NULL,
            DATEADD(DAY, -3, SYSUTCDATETIME())),
        (53, 2, 'LIVENESS',    N'VNPT eKYC', 1, 96.40, NULL, NULL, NULL,
            DATEADD(DAY, -3, SYSUTCDATETIME())),
        (8, 4, 'ID_CARD_OCR', N'VNPT eKYC', NULL, NULL, 78, '048090000004', N'Ảnh mặt sau hơi mờ.',
            DATEADD(DAY, -5, SYSUTCDATETIME())),
        (8, 4, 'LIVENESS',    N'VNPT eKYC', 0, 98.70, NULL, NULL, N'Ảnh khuôn mặt không hợp lệ — nghi chụp lại từ ảnh hoặc màn hình.',
            DATEADD(DAY, -5, SYSUTCDATETIME()));
GO


-- Every filed registration was filed on some day: the receipt, the notices and Mẫu số 1 print it
-- ("đã tiếp nhận hồ sơ ... ngày ..."). A seeded file reads as filed two hours after it was drafted.
UPDATE BusinessRegistrations
SET submitted_at = DATEADD(HOUR, 2, created_at)
WHERE submitted_at IS NULL AND registration_status <> 'DRAFT';
GO


/* ============================================================
   11. MODERATION, REVIEWS AND COMPLAINTS (BUY-04, REV-01/03/04, ADM-03..05)
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM VendorComments)
    INSERT INTO VendorComments (vendor_id, customer_user_id, rating, comment_text, created_at) VALUES
        (1, 9,  5, N'Bánh mì nóng giòn, chủ quán thân thiện.',                 DATEADD(DAY, -5, SYSUTCDATETIME())),
        (1, 10, 4, N'Xôi ngon nhưng hơi đông vào giờ cao điểm.',               DATEADD(DAY, -3, SYSUTCDATETIME()));
GO

-- REV-01: a review on the completed order 1 (only a COMPLETED order can be reviewed).
IF NOT EXISTS (SELECT 1 FROM Reviews)
    INSERT INTO Reviews (order_id, customer_user_id, rating, review_text, created_at)
    VALUES (1, 9, 5, N'Đồ ăn ngon, lấy hàng nhanh, đúng giờ hẹn.', DATEADD(DAY, -5, SYSUTCDATETIME()));
GO

-- REV-03 / ADM-03/04: two pending reports and one already dismissed.
IF NOT EXISTS (SELECT 1 FROM ReportedContent)
    INSERT INTO ReportedContent (content_type, content_id, reporter_user_id, reason, status, reviewed_by, reviewed_at, created_at)
    VALUES
        ('STOREFRONT', 2, 10, N'Mô tả gian hàng có nội dung quảng cáo không phù hợp.', 'PENDING',   NULL, NULL, DATEADD(DAY, -2, SYSUTCDATETIME())),
        ('MENU_ITEM',  6,  9, N'Món ghi còn hàng nhưng thực tế đã hết từ sáng.',        'PENDING',   NULL, NULL, DATEADD(DAY, -1, SYSUTCDATETIME())),
        ('REVIEW',     1, 10, N'Đánh giá có dấu hiệu spam.',                            'DISMISSED', 1, DATEADD(DAY, -3, SYSUTCDATETIME()), DATEADD(DAY, -4, SYSUTCDATETIME()));
GO

-- REV-04 / ADM-05: an open refund request, and a resolved complaint on the same order.
IF NOT EXISTS (SELECT 1 FROM Complaints)
    INSERT INTO Complaints
        (order_id, customer_user_id, complaint_type, description, requested_refund_amount,
         status, resolved_by, resolution_notes, created_at, resolved_at)
    VALUES
        (1, 9, 'REFUND_REQUEST', N'Đơn thiếu một ổ bánh mì so với hóa đơn, xin hoàn tiền phần thiếu.', 25000,
            'OPEN', NULL, NULL, DATEADD(DAY, -4, SYSUTCDATETIME()), NULL),
        (1, 9, 'COMPLAINT', N'Bánh mì hơi nguội khi nhận.', NULL,
            'RESOLVED', 1, N'Đã nhắc nhở cửa hàng giữ nóng đơn hàng.',
            DATEADD(DAY, -5, SYSUTCDATETIME()), DATEADD(DAY, -4, SYSUTCDATETIME()));
GO


/* ============================================================
   12. PAYMENTS AND REFUNDS (PAY-01..04, FEE-01, FEE-04, SYS-04)
   Every paid order, paid fee instalment and paid penalty has its successful
   transaction; order 4 still waits for payment; order 5 was rejected after
   payment, so it has an automatic refund. The overdue instalment has a FAILED
   attempt (the vendor can retry) and the next one a PENDING checkout whose
   callback has not come back. CK_PaymentTransactions_PurposeMatchesTarget ties
   each purpose to exactly one target column. Provider references are fictional.
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM PaymentTransactions)
BEGIN
    SET IDENTITY_INSERT PaymentTransactions ON;
    INSERT INTO PaymentTransactions
        (transaction_id, idempotency_key, payment_purpose, fee_item_id, penalty_id, order_id,
         provider, provider_reference, amount, transaction_status, callback_received_at, created_at)
    VALUES
        (1, N'seed-order-1',   'ORDER',      NULL, NULL, 1, 'MOMO',    N'MOMO-SEED-0001', 60000,   'SUCCESS', DATEADD(DAY,  -6, SYSUTCDATETIME()), DATEADD(DAY,  -6, SYSUTCDATETIME())),
        (2, N'seed-order-2',   'ORDER',      NULL, NULL, 2, 'ZALOPAY', N'ZP-SEED-0002',   75000,   'SUCCESS', DATEADD(HOUR, -2, SYSUTCDATETIME()), DATEADD(HOUR, -2, SYSUTCDATETIME())),
        (3, N'seed-order-3',   'ORDER',      NULL, NULL, 3, 'MOMO',    N'MOMO-SEED-0003', 45000,   'SUCCESS', DATEADD(MINUTE,-24, SYSUTCDATETIME()), DATEADD(MINUTE,-25, SYSUTCDATETIME())),
        (4, N'seed-order-4',   'ORDER',      NULL, NULL, 4, 'MOMO',    NULL,              50000,   'PENDING', NULL,                                DATEADD(MINUTE, -5, SYSUTCDATETIME())),
        (5, N'seed-order-5',   'ORDER',      NULL, NULL, 5, 'ZALOPAY', N'ZP-SEED-0005',   25000,   'SUCCESS', DATEADD(DAY,  -2, SYSUTCDATETIME()), DATEADD(DAY,  -2, SYSUTCDATETIME())),
        (6, N'seed-fee-1',     'RENTAL_FEE', 1,    NULL, NULL, 'MOMO',    N'MOMO-SEED-F001', 1400000, 'SUCCESS', DATEADD(DAY, -29, SYSUTCDATETIME()), DATEADD(DAY, -29, SYSUTCDATETIME())),
        (7, N'seed-fee-4',     'RENTAL_FEE', 4,    NULL, NULL, 'ZALOPAY', N'ZP-SEED-F004',   1400000, 'SUCCESS', DATEADD(DAY,  -9, SYSUTCDATETIME()), DATEADD(DAY,  -9, SYSUTCDATETIME())),
        (8, N'seed-penalty-1', 'PENALTY',    NULL, 1,    NULL, 'MOMO',    N'MOMO-SEED-P001',  500000, 'SUCCESS', DATEADD(DAY, -18, SYSUTCDATETIME()), DATEADD(DAY, -18, SYSUTCDATETIME())),
        -- A failed attempt on the OVERDUE instalment: the vendor must be able to retry.
        (9, N'seed-fee-2',     'RENTAL_FEE', 2,    NULL, NULL, 'MOMO',    N'MOMO-SEED-F002',   900000, 'FAILED',  DATEADD(DAY,  -1, SYSUTCDATETIME()), DATEADD(DAY,  -1, SYSUTCDATETIME())),
        -- Checkout started, callback not back yet.
        (10, N'seed-fee-3',    'RENTAL_FEE', 3,    NULL, NULL, 'ZALOPAY', NULL,                900000, 'PENDING', NULL,                                DATEADD(MINUTE, -20, SYSUTCDATETIME()));
    SET IDENTITY_INSERT PaymentTransactions OFF;
END;
GO

-- SYS-04: every callback is kept whether or not it matched and whether or not its signature
-- checked out -- months later the signed payload is the only evidence in a dispute. One is a
-- replay of an already-settled payment; the last carries a bad signature and matched nothing.
IF NOT EXISTS (SELECT 1 FROM PaymentCallbackEvents)
    INSERT INTO PaymentCallbackEvents
        (provider, provider_reference, transaction_id, raw_payload, signature_valid, processing_result, received_at)
    VALUES
        ('MOMO',    N'MOMO-SEED-0001', 1, N'{"seed":true,"resultCode":0,"amount":60000}',   1, 'APPLIED',   DATEADD(DAY,  -6, SYSUTCDATETIME())),
        ('MOMO',    N'MOMO-SEED-F001', 6, N'{"seed":true,"resultCode":0,"amount":1400000}', 1, 'APPLIED',   DATEADD(DAY, -29, SYSUTCDATETIME())),
        ('ZALOPAY', N'ZP-SEED-F004',   7, N'{"seed":true,"resultCode":0,"amount":1400000}', 1, 'APPLIED',   DATEADD(DAY,  -9, SYSUTCDATETIME())),
        ('MOMO',    N'MOMO-SEED-P001', 8, N'{"seed":true,"resultCode":0,"amount":500000}',  1, 'APPLIED',   DATEADD(DAY, -18, SYSUTCDATETIME())),
        ('MOMO',    N'MOMO-SEED-P001', 8, N'{"seed":true,"resultCode":0,"amount":500000}',  1, 'DUPLICATE', DATEADD(DAY, -18, SYSUTCDATETIME())),
        ('ZALOPAY', N'ZP-UNKNOWN-0001', NULL, N'{"seed":true,"note":"unsigned callback"}',  0, 'REJECTED',  DATEADD(DAY,  -1, SYSUTCDATETIME()));
GO

-- PAY-04: order 5 was rejected after payment, so its money went back automatically.
IF NOT EXISTS (SELECT 1 FROM RefundTransactions)
    INSERT INTO RefundTransactions
        (order_id, payment_transaction_id, complaint_id, idempotency_key, amount, refund_reason,
         provider, provider_refund_reference, refund_status, requested_at, completed_at)
    VALUES
        (5, 5, NULL, N'seed-refund-order-5', 25000, 'ORDER_REJECTED', 'ZALOPAY', N'ZP-REFUND-SEED-0005',
            'SUCCESS', DATEADD(DAY, -2, SYSUTCDATETIME()), DATEADD(DAY, -2, SYSUTCDATETIME()));
GO

-- FEE-03 / SYS-05: the invoice for the paid penalty (the fee invoices are in section 6).
-- CK_Invoices_ExactlyOneSource: a penalty invoice carries penalty_id and leaves fee_item_id null.
IF NOT EXISTS (SELECT 1 FROM Invoices WHERE invoice_number = N'HD-2026-000003')
    INSERT INTO Invoices (invoice_number, fee_item_id, penalty_id, vendor_id, amount, issued_at)
    VALUES (N'HD-2026-000003', NULL, 1, 1, 500000, DATEADD(DAY, -18, SYSUTCDATETIME()));
GO


/* ============================================================
   13. NOTIFICATIONS AND AI LOG (SYS-06, AIC-xx)
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM Notifications)
    INSERT INTO Notifications (user_id, notification_type, title, body, related_entity_type, related_entity_id, is_read, sent_at)
    VALUES
        (5,  'PERMIT_ISSUED',            N'Giấy phép số đã được cấp',
            N'Giấy phép cho ô BD-08 đã được cấp. Bạn có thể xem mã QR trong mục Ô thuê.', 'CONTRACT', 2, 1, DATEADD(DAY, -10, SYSUTCDATETIME())),
        (5,  'BUSINESS_LOCATION_DECIDED', N'Địa điểm kinh doanh đã được duyệt',
            N'Địa điểm 45 Bạch Đằng của hộ kinh doanh đã được Phường duyệt.',                'REGISTRATION', 1, 1, DATEADD(DAY, -11, SYSUTCDATETIME())),
        (5,  'PENALTY_SANCTION_ISSUED',  N'Quyết định xử phạt mới',
            N'Bạn có một quyết định xử phạt (ô BD-08, cản trở lối đi bộ) chưa thanh toán.', 'PENALTY', 2, 0, DATEADD(DAY, -5, SYSUTCDATETIME())),
        (5,  'ORDER',                    N'Có đơn hàng mới',
            N'Đơn DH-2026-0004 đang chờ khách thanh toán.',                                 'ORDER', 4, 0, DATEADD(MINUTE, -5, SYSUTCDATETIME())),
        (53, 'ENROLLMENT_STATUS_UPDATE', N'Hồ sơ đang chờ duyệt',
            N'Hồ sơ "Xe nước mía Chú Sáu" đã được gửi tới Phường Hải Châu.',                'REGISTRATION', 2, 0, DATEADD(DAY, -3, SYSUTCDATETIME())),
        (9,  'ORDER',                    N'Đơn hàng đã hoàn tất',
            N'Đơn DH-2026-0001 đã được nhận. Bạn có thể đánh giá cửa hàng.',                'ORDER', 1, 1, DATEADD(DAY, -6, SYSUTCDATETIME())),
        (10, 'ORDER',                    N'Đơn hàng sẵn sàng lấy',
            N'Đơn DH-2026-0002 đã sẵn sàng tại quầy Bún chả Hải Châu.',                     'ORDER', 2, 0, DATEADD(HOUR, -1, SYSUTCDATETIME())),
        (2,  'WARD_REVIEW',              N'Có hồ sơ mới cần duyệt',
            N'Hồ sơ "Xe nước mía Chú Sáu" đang chờ Phường xem xét.',                          'REGISTRATION', 2, 0, DATEADD(DAY, -3, SYSUTCDATETIME()));
GO

-- BR-41: AI output is only ever a suggestion; nothing here has been accepted or overridden yet.
-- The AIC-01 row predates the {"inputKey","output"} envelope (AiAssistanceLogs.cs) and is kept
-- that way on purpose: FindLatestAsync treats an unparseable legacy row as a cache miss, not a
-- crash. The AIC-04 row below HAS been rewritten into the envelope shape, but with an inputKey
-- that cannot match a freshly-computed one -- so GetProposalAssessmentAsync shows it as a stale
-- prior assessment on slot 28 (SidewalkSlots.proposal_review_status = PENDING there), letting the
-- "Chạy đánh giá AI" flow be demonstrated end-to-end against a real previous answer.
IF NOT EXISTS (SELECT 1 FROM AIAssistanceLogs)
    INSERT INTO AIAssistanceLogs (feature_code, entity_type, entity_id, ai_output, confidence, reviewed_by, accepted, created_at)
    VALUES
        ('AIC-01', 'BusinessRegistration', 2,
            N'{"seed":true,"idNumber":"048078000021","fullName":"Ngô Văn Sáu","dateOfBirth":"1978-04-16"}',
            92.00, NULL, NULL, DATEADD(DAY, -3, SYSUTCDATETIME())),
        ('AIC-04', 'SidewalkSlot', 28,
            N'{"inputKey":"SEED-LEGACY-KEY-DO-NOT-MATCH","output":{"estimatedSidewalkWidthMeters":2.4,"remainingPedestrianWidthMeters":0.4,"obstructionLevel":"HIGH","recommendation":"NEEDS_SURVEY","confidence":58,"reasons":["[Hệ thống] Ô cách trạm biến áp 12 m, trong ngưỡng cảnh báo.","[AI] Vỉa hè rộng khoảng 2,4 m, có xe máy đỗ một phần, lối đi còn lại hẹp."],"ruleChecks":[{"severity":"WARN","code":"NEAR_FEATURE","message":"Ô cách trạm biến áp 12 m, trong ngưỡng cảnh báo.","featureId":1,"slotId":null,"distanceMeters":12.0}],"usedSatelliteImage":true,"usedProposalPhoto":true,"isAiGenerated":true}}',
            58.00, NULL, NULL, DATEADD(DAY, -1, SYSUTCDATETIME()));
GO

-- FEE-02 reminders the vendor should already see in their notification list.
IF NOT EXISTS (SELECT 1 FROM Notifications WHERE notification_type = 'FEE')
BEGIN
    INSERT INTO Notifications
        (user_id, notification_type, title, body, related_entity_type, related_entity_id, is_read, sent_at)
    VALUES
        (5, 'FEE', N'Phí thuê ô đã quá hạn',
            N'Kỳ phí 900.000 đ của ô BD-01 đã quá hạn thanh toán.',
            'FeeScheduleItem', 2, 0, DATEADD(DAY, -2, SYSUTCDATETIME())),
        (5, 'FEE', N'Sắp đến hạn đóng phí',
            N'Kỳ phí 900.000 đ của ô BD-01 sẽ đến hạn trong 28 ngày.',
            'FeeScheduleItem', 3, 0, DATEADD(DAY, -1, SYSUTCDATETIME()));
END;
GO

-- BUY-07 / WARD-19: what the reports in section 9 sent, worded as VendorReportNotices words it.
-- The vendor (account 5) is told what was reported and how it ended, never who reported it and
-- never the officer's note (written for the reporter, it may name them).
IF NOT EXISTS (SELECT 1 FROM Notifications WHERE notification_type LIKE 'VENDOR_REPORT%')
BEGIN
    DECLARE @todayVn DATE = CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE);
    INSERT INTO Notifications
        (user_id, notification_type, title, body, related_entity_type, related_entity_id, is_read, sent_at)
    VALUES
        (2, 'VENDOR_REPORT_NEW', N'Có phản ánh mới cần xử lý',
            CONCAT(N'Bán cao hơn giá niêm yết: quầy "Bún chả Hải Châu" (ô BD-08). Hạn xử lý: hết ngày ',
                   FORMAT(DATEADD(DAY, 8, @todayVn), 'dd/MM/yyyy'), N'.'),
            'VendorReport', 4, 0, DATEADD(HOUR, -25, SYSUTCDATETIME())),
        (5, 'VENDOR_REPORT_AGAINST_YOU', N'Có khiếu nại về giá tại quầy của bạn',
            N'Một khách báo bị tính 120.000đ cho 2 suất Bún chả Hà Nội, trong khi giá niêm yết lúc mua là 90.000đ. Hãy kiểm tra và chủ động hoàn phần chênh lệch nếu tính sai; phường sẽ xem xét và báo kết quả.',
            'VendorReport', 4, 0, DATEADD(HOUR, -25, SYSUTCDATETIME())),
        (9, 'VENDOR_REPORT_RESOLVED', N'Phản ánh của bạn đã có kết quả',
            N'Phường đã hòa giải phản ánh về quầy "Bánh mì & Xôi Cô Lan", người bán hoàn lại 20.000đ. Người bán xác nhận tính nhầm, đã hoàn lại 20.000đ cho khách tại quầy và cam kết treo bảng giá rõ ràng.',
            'VendorReport', 5, 1, DATEADD(DAY, -4, SYSUTCDATETIME())),
        (5, 'VENDOR_REPORT_RESOLVED', N'Phản ánh về quầy của bạn đã được đóng',
            N'Phường ghi nhận đã hòa giải phản ánh về quầy "Bánh mì & Xôi Cô Lan", người bán hoàn lại 20.000đ.',
            'VendorReport', 5, 1, DATEADD(DAY, -4, SYSUTCDATETIME())),
        (9, 'VENDOR_REPORT_RESOLVED', N'Phản ánh của bạn đã có kết quả',
            N'Phường không chấp nhận phản ánh về quầy "Bún chả Hải Châu". Lý do: Cán bộ đã đối chiếu tại quầy: giấy phép còn hiệu lực và mã QR khớp với hệ thống, không có dấu hiệu giả mạo.',
            'VendorReport', 3, 1, DATEADD(DAY, -6, SYSUTCDATETIME())),
        (5, 'VENDOR_REPORT_RESOLVED', N'Phản ánh về quầy của bạn đã được đóng',
            N'Phường đã xem xét và không chấp nhận phản ánh về quầy "Bún chả Hải Châu".',
            'VendorReport', 3, 1, DATEADD(DAY, -6, SYSUTCDATETIME())),
        (10, 'VENDOR_REPORT_RESOLVED', N'Phản ánh của bạn đã có kết quả',
            N'Phường đã lập biên bản vi phạm đối với quầy tại ô BD-09 từ phản ánh của bạn. Đã lập biên bản vi phạm số 4 tại ô BD-09.',
            'VendorReport', 2, 0, DATEADD(DAY, -3, SYSUTCDATETIME()));
END;
GO


/* ============================================================
   14. HOUSEHOLD TAX (TAX)
   Tax year 2026 carries TWO policy versions on purpose: Nghị định 68/2026 set the no-tax
   threshold at 500 million đ, Nghị định 141/2026 raised it to 1 billion đ from 1/1/2026. The
   highest version is the one in force, so the screens show 1 billion and the admin's history
   shows how it got there.

   Revenue is generated relative to today so the demo works whenever it is built:
     - vendor 1 (0905000101) sells about 3.1 million đ a day from 1 January, which puts it near
       the threshold with a forecast that crosses it (the warning, the "when" and the e-invoice
       obligations all show). Its profile has a tax code and agrees to share revenue with the ward.
     - vendor 2 (0905000102) sells under 1 million đ a day for the last 80 days, has no tax code
       and shares nothing: the ward sees it only as a household without a tax code.
   Online sales are not seeded here: they are read from Orders (order 1 is COMPLETED).
   ============================================================ */
IF NOT EXISTS (SELECT 1 FROM TaxPolicies)
BEGIN
    SET IDENTITY_INSERT TaxPolicies ON;
    INSERT INTO TaxPolicies
        (policy_id, tax_year, version_no, legal_basis, revenue_threshold, einvoice_threshold,
         group2_ceiling, group3_ceiling, pit_deducts_threshold, pit_profit_rate_g2, pit_profit_rate_g3,
         pit_profit_rate_g4, annual_notice_month, annual_notice_day, midyear_notice_month, midyear_notice_day,
         pit_finalization_month, pit_finalization_day, warn_ratio, note, created_by, created_at)
    VALUES
        (1, 2026, 1,
            N'Nghị định 68/2026/NĐ-CP (05/3/2026): hộ kinh doanh có doanh thu đến 500 triệu đồng/năm không chịu thuế GTGT, không nộp thuế TNCN.',
            500000000, 1000000000, 3000000000, 50000000000, 1, 0.1500, 0.1700, 0.2000, 1, 31, 7, 31, 3, 31, 0.8000,
            N'Phiên bản đầu tiên, đã được phiên bản 2 thay thế.', 1, DATEADD(DAY, -170, SYSUTCDATETIME())),
        (2, 2026, 2,
            N'Nghị định 141/2026/NĐ-CP sửa đổi Nghị định 68/2026/NĐ-CP: nâng ngưỡng lên 1 tỷ đồng/năm, áp dụng từ 01/01/2026. Năm 2026 thông báo doanh thu 2 lần (31/7/2026, 31/01/2027); hồ sơ theo Thông tư 18/2026/TT-BTC.',
            1000000000, 1000000000, 3000000000, 50000000000, 1, 0.1500, 0.1700, 0.2000, 1, 31, 7, 31, 3, 31, 0.8000,
            N'Tham số tham khảo; đối chiếu văn bản gốc trước khi dùng cho báo cáo chính thức. Hạn quyết toán TNCN (31/3) theo tài liệu tập huấn của cơ quan thuế, cần đối chiếu.', 1,
            DATEADD(DAY, -140, SYSUTCDATETIME()));
    SET IDENTITY_INSERT TaxPolicies OFF;

    INSERT INTO TaxIndustryRates (policy_id, industry_code, industry_name, vat_rate, pit_rate, note)
    SELECT p.policy_id, r.industry_code, r.industry_name, r.vat_rate, r.pit_rate, r.note
    FROM TaxPolicies p
    CROSS JOIN (VALUES
        ('GOODS',              N'Bán hàng hoá (phân phối, cung cấp hàng hoá)',            0.0100, 0.0050, NULL),
        ('FOOD_SERVICE',       N'Ăn uống (quán, xe đẩy, bán rong)',                       0.0300, 0.0150,
            N'Xếp cùng nhóm "sản xuất, dịch vụ gắn với hàng hoá" theo hướng dẫn trước đây (TT 40/2021); cần đối chiếu văn bản hiện hành.'),
        ('PRODUCTION_SERVICE', N'Sản xuất, vận tải, dịch vụ gắn với hàng hoá',            0.0300, 0.0150, NULL),
        ('SERVICE',            N'Dịch vụ không gắn với hàng hoá',                         0.0500, 0.0200, NULL),
        ('OTHER',              N'Hoạt động kinh doanh khác',                              0.0200, 0.0100, NULL)
    ) AS r(industry_code, industry_name, vat_rate, pit_rate, note);
END;
GO

IF NOT EXISTS (SELECT 1 FROM VendorTaxProfiles)
BEGIN
    INSERT INTO VendorTaxProfiles
        (vendor_id, tax_code, industry_code, einvoice_registered, share_revenue_with_ward, consent_updated_at, created_at)
    VALUES
        (1, '048090001234', 'FOOD_SERVICE', 0, 1, DATEADD(DAY, -20, SYSUTCDATETIME()), DATEADD(DAY, -20, SYSUTCDATETIME())),
        (2, NULL,           'FOOD_SERVICE', 0, 0, NULL,                                  DATEADD(DAY, -3,  SYSUTCDATETIME()));
END;
GO

IF NOT EXISTS (SELECT 1 FROM RevenueEntries)
BEGIN
    DECLARE @today DATE = CAST(DATEADD(HOUR, 7, SYSUTCDATETIME()) AS DATE);   -- Vietnamese calendar day
    DECLARE @jan1  DATE = DATEFROMPARTS(YEAR(@today), 1, 1);

    -- Vendor 1: every day of the year so far, shaped like a week at a food stall
    -- (Mon-Thu 2.6M, Fri 3.2M, Sat 4.1M, Sun 4.4M; every fourth day paid to the shop's bank account).
    ;WITH days AS (
        SELECT @jan1 AS d WHERE @jan1 < @today
        UNION ALL
        SELECT DATEADD(DAY, 1, d) FROM days WHERE d < DATEADD(DAY, -1, @today)
    )
    INSERT INTO RevenueEntries (vendor_id, entry_date, amount, channel, note)
    SELECT 1, d,
           CASE DATEDIFF(DAY, '20000103', d) % 7      -- 2000-01-03 was a Monday: 0 = Mon
                WHEN 4 THEN 3200000 WHEN 5 THEN 4100000 WHEN 6 THEN 4400000 ELSE 2600000 END,
           CASE WHEN DATEDIFF(DAY, '20000103', d) % 4 = 0 THEN 'BANK_TRANSFER' ELSE 'CASH' END,
           N'Doanh thu bán trực tiếp tại ô'
    FROM days
    OPTION (MAXRECURSION 400);

    -- Vendor 2: the last 80 days, small.
    ;WITH days AS (
        SELECT (CASE WHEN DATEADD(DAY, -80, @today) > @jan1 THEN DATEADD(DAY, -80, @today) ELSE @jan1 END) AS d
        WHERE @jan1 < @today
        UNION ALL
        SELECT DATEADD(DAY, 1, d) FROM days WHERE d < DATEADD(DAY, -1, @today)
    )
    INSERT INTO RevenueEntries (vendor_id, entry_date, amount, channel, note)
    SELECT 2, d, 600000 + (DATEDIFF(DAY, '20000103', d) % 3) * 100000, 'CASH', N'Bán nước ép tại xe'
    FROM days
    OPTION (MAXRECURSION 400);
END;
GO


/* ============================================================
   15. DEMO ĐÀ NẴNG: FOUR MORE WARDS (the pilot demo on the VPS)
   36 food stalls that rent every slot of five surveyed streets, each with an approved
   registration, an ACTIVE contract and permit, a 90-day fee schedule whose first
   instalment was collected in cash at the ward office (receipt PT-<ward>-<contract>),
   business hours, five dishes with their price history, an APPROVED ATTP certificate
   and three customer ratings.
     Ward 14 Ngũ Hành Sơn (FPT City): NHS-NKKN Nam Kỳ Khởi Nghĩa (NKKN-01..16, monthly)
                                     and NHS-VTD Văn Tiến Dũng (VTD-01..10, daily),
                                     26 stalls; officer 0983000014 (new).
     Ward 10 Hải Châu: HC-TP Trần Phú, Lê Duẩn to Hùng Vương (TP-01..08), 4 stalls; officer 0983000001.
     Ward 11 Thanh Khê: TK-HN Hàm Nghi (HN-01..08), 3 stalls; officer 0983000002.
     Ward 107 Cẩm Lệ: CL-CMT8 Cách Mạng Tháng Tám (CMT8-01..08), 3 stalls; officer 0983000107 (new).
   Accounts (all Password123!, like every seeded account): vendors 0905140001..0905140026,
   0905100001..04, 0905110001..03, 0905107001..03; customers 0905140101..103 rate every stall.
   Slots stand where they were surveyed on satellite imagery (both sidewalks where they are
   wide enough). Generated from the rows the API itself wrote, so every derived row (fee
   schedule, invoice, price history, ATTP items) is what the API produces; dates are
   relative to the moment the seed runs. Dish and storefront photos are left empty: the web
   shows its illustrative photos. Permits are placeholders that setup-local-db.ps1 signs,
   and the ATTP certificate files are placeholders it writes too.
   ============================================================ */

SET XACT_ABORT ON;
GO
IF NOT EXISTS (SELECT 1 FROM UserAccounts WHERE phone_number = N'0983000014')
   AND EXISTS (SELECT 1 FROM UserAccounts WHERE user_id = 2 AND phone_number = N'0983000001')
   -- 53-56 are section 1's BR-06 accounts (Bước 2), seeded before this section.
   AND NOT EXISTS (SELECT 1 FROM UserAccounts WHERE user_id > 10 AND user_id NOT BETWEEN 53 AND 56)
BEGIN
    BEGIN TRAN;

    SET IDENTITY_INSERT UserAccounts ON;
    INSERT INTO UserAccounts (user_id, phone_number, password_hash, full_name, role_code, ward_unit_id, account_status, phone_verified_at, failed_login_count, lockout_until, created_at, updated_at, sanction_authority_title, avatar_url) VALUES
        (11, N'0983000014', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Võ Thị Kim Chi', N'WARD_AUTHORITY', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, N'Chủ tịch UBND Phường Ngũ Hành Sơn', NULL),
        (12, N'0905140101', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Nguyễn Minh Anh', N'CUSTOMER', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (13, N'0905140102', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Trần Gia Bảo', N'CUSTOMER', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (14, N'0905140103', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lê Hoàng Yến', N'CUSTOMER', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (15, N'0905140001', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Nguyễn Thị Hạnh', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (16, N'0905140002', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Trần Thị Lựu', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (17, N'0905140003', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lê Văn Phúc', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (18, N'0905140004', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Phạm Thị Ly', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (19, N'0905140005', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Võ Thị Tư', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (20, N'0905140006', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Hồ Thị Thương', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (21, N'0905140007', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Đặng Minh Quân', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (22, N'0905140008', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Nguyễn Hoàng Vy', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (23, N'0905140009', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lê Thị Na', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (24, N'0905140010', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Trương Văn Sáng', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL, NULL, NULL),
        (25, N'0983000107', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Phan Văn Hùng', N'WARD_AUTHORITY', 107, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, N'Chủ tịch UBND Phường Cẩm Lệ', NULL),
        (26, N'0905100001', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Đỗ Văn Hải', N'VENDOR', 10, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (27, N'0905100002', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Vũ Thị Thanh', N'VENDOR', 10, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (28, N'0905100003', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Huỳnh Thị Mai', N'VENDOR', 10, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (29, N'0905100004', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Ngô Thị Ba', N'VENDOR', 10, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (30, N'0905110001', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lâm Văn Tài', N'VENDOR', 11, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (31, N'0905110002', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Đặng Thị Hiền', N'VENDOR', 11, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (32, N'0905110003', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Trương Thị Tư', N'VENDOR', 11, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (33, N'0905107001', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lê Thị Mười', N'VENDOR', 107, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (34, N'0905107002', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Phan Thị Nga', N'VENDOR', 107, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (35, N'0905107003', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Nguyễn Văn Lộc', N'VENDOR', 107, N'ACTIVE', DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL, NULL, NULL),
        (36, N'0905140011', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Võ Thị Sáu', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (37, N'0905140012', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Trịnh Văn Sang', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (38, N'0905140013', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lý Thị Nhỏ', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (39, N'0905140014', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Đinh Thị Út', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (40, N'0905140015', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Nguyễn Thị Ba', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (41, N'0905140016', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Phạm Văn Toàn', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (42, N'0905140017', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Tôn Nữ Thu', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (43, N'0905140018', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Hồ Thị Nguyệt', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (44, N'0905140019', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lê Minh Khoa', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (45, N'0905140020', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Trần Quốc Huy', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (46, N'0905140021', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Nguyễn Thu Hà', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (47, N'0905140022', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Đoàn Thị Hoa', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (48, N'0905140023', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Nguyễn Đức Thắng', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (49, N'0905140024', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Phan Thị Mai', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (50, N'0905140025', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lê Thị Hồng', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL),
        (51, N'0905140026', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Huỳnh Văn Phát', N'VENDOR', 14, N'ACTIVE', DATEADD(SECOND, -238, SYSUTCDATETIME()), 0, NULL, DATEADD(SECOND, -238, SYSUTCDATETIME()), NULL, NULL, NULL);
    SET IDENTITY_INSERT UserAccounts OFF;

    SET IDENTITY_INSERT Vendors ON;
    INSERT INTO Vendors (vendor_id, user_id, created_at) VALUES
        (5, 15, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (6, 16, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (7, 17, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (8, 18, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (9, 19, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (10, 20, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (11, 21, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (12, 22, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (13, 23, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (14, 24, DATEADD(SECOND, -81658, SYSUTCDATETIME())),
        (15, 26, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (16, 27, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (17, 28, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (18, 29, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (19, 30, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (20, 31, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (21, 32, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (22, 33, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (23, 34, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (24, 35, DATEADD(SECOND, -73084, SYSUTCDATETIME())),
        (25, 36, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (26, 37, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (27, 38, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (28, 39, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (29, 40, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (30, 41, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (31, 42, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (32, 43, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (33, 44, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (34, 45, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (35, 46, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (36, 47, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (37, 48, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (38, 49, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (39, 50, DATEADD(SECOND, -238, SYSUTCDATETIME())),
        (40, 51, DATEADD(SECOND, -238, SYSUTCDATETIME()));
    SET IDENTITY_INSERT Vendors OFF;

    SET IDENTITY_INSERT PenaltyFeeSchedules ON;
    INSERT INTO PenaltyFeeSchedules (penalty_schedule_id, ward_unit_id, violation_type, penalty_amount, effective_from, effective_to, created_by, created_at, legal_basis) VALUES
        (52, 14, N'BLOCK_EMERGENCY', 3000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (53, 14, N'BLOCK_PEDESTRIAN', 1000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (54, 14, N'EXPIRED_OR_INVALID_PERMIT', 12500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời lòng đường, vỉa hè không phép hoặc giấy phép hết giá trị/sai nội dung (khung 10.000.000 - 15.000.000đ)'),
        (55, 14, N'HYGIENE_LITTERING', 1500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'Nghị định 45/2022/NĐ-CP: vứt, thải, để rác thải sinh hoạt trên vỉa hè, lòng đường (khung 1.000.000 - 2.000.000đ)'),
        (56, 14, N'HYGIENE_VIOLATION', 1500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (57, 14, N'NO_PERMIT', 2000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (58, 14, N'NOISE_VIOLATION', 400000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (59, 14, N'OBSTRUCT_PUBLIC_ORDER', 4000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'Nghị định 144/2021/NĐ-CP: đổ rác, vật cản gây mất an ninh trật tự công cộng (khung 3.000.000 - 5.000.000đ)'),
        (60, 14, N'OUTSIDE_HOURS', 500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (61, 14, N'OUTSIDE_SLOT', 500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (62, 14, N'PERMIT_TAMPERING', 5000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (63, 14, N'PRICE_ABOVE_POSTED', 7500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'Nghị định 87/2024/NĐ-CP, Điều 13, khoản 2: bán cao hơn giá niêm yết hàng hóa, dịch vụ do tổ chức, cá nhân định giá; buộc trả lại cho khách hàng số tiền đã thu cao hơn giá niêm yết (khoản 4 điểm b) (khung 5.000.000 - 10.000.000đ)'),
        (64, 14, N'PRICE_NOT_POSTED', 750000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'Nghị định 87/2024/NĐ-CP, Điều 13, khoản 1, điểm a: không niêm yết giá hàng hóa, dịch vụ bằng một trong các hình thức theo quy định của pháp luật; buộc niêm yết giá theo đúng quy định (khoản 4 điểm a) (khung 500.000 - 1.000.000đ)'),
        (65, 14, N'STREET_VENDING_RESTRICTED', 225000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'Nghị định 168/2024/NĐ-CP: bán hàng rong tại tuyến phố cấm (khung 200.000 - 250.000đ)'),
        (66, 14, N'UNAUTHORIZED_BUSINESS_USE', 2500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'Nghị định 168/2024/NĐ-CP: sử dụng trái phép lòng đường, vỉa hè để kinh doanh dịch vụ ăn uống, bày bán hàng hóa (khung 2.000.000 - 3.000.000đ)'),
        (67, 14, N'UNAUTHORIZED_TRANSFER', 2500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (68, 14, N'WASTE_DISPOSAL', 750000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), NULL),
        (69, 107, N'BLOCK_EMERGENCY', 3000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (70, 107, N'BLOCK_PEDESTRIAN', 1000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (71, 107, N'EXPIRED_OR_INVALID_PERMIT', 12500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời lòng đường, vỉa hè không phép hoặc giấy phép hết giá trị/sai nội dung (khung 10.000.000 - 15.000.000đ)'),
        (72, 107, N'HYGIENE_LITTERING', 1500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'Nghị định 45/2022/NĐ-CP: vứt, thải, để rác thải sinh hoạt trên vỉa hè, lòng đường (khung 1.000.000 - 2.000.000đ)'),
        (73, 107, N'HYGIENE_VIOLATION', 1500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (74, 107, N'NO_PERMIT', 2000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (75, 107, N'NOISE_VIOLATION', 400000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (76, 107, N'OBSTRUCT_PUBLIC_ORDER', 4000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'Nghị định 144/2021/NĐ-CP: đổ rác, vật cản gây mất an ninh trật tự công cộng (khung 3.000.000 - 5.000.000đ)'),
        (77, 107, N'OUTSIDE_HOURS', 500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (78, 107, N'OUTSIDE_SLOT', 500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (79, 107, N'PERMIT_TAMPERING', 5000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (80, 107, N'PRICE_ABOVE_POSTED', 7500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'Nghị định 87/2024/NĐ-CP, Điều 13, khoản 2: bán cao hơn giá niêm yết hàng hóa, dịch vụ do tổ chức, cá nhân định giá; buộc trả lại cho khách hàng số tiền đã thu cao hơn giá niêm yết (khoản 4 điểm b) (khung 5.000.000 - 10.000.000đ)'),
        (81, 107, N'PRICE_NOT_POSTED', 750000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'Nghị định 87/2024/NĐ-CP, Điều 13, khoản 1, điểm a: không niêm yết giá hàng hóa, dịch vụ bằng một trong các hình thức theo quy định của pháp luật; buộc niêm yết giá theo đúng quy định (khoản 4 điểm a) (khung 500.000 - 1.000.000đ)'),
        (82, 107, N'STREET_VENDING_RESTRICTED', 225000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'Nghị định 168/2024/NĐ-CP: bán hàng rong tại tuyến phố cấm (khung 200.000 - 250.000đ)'),
        (83, 107, N'UNAUTHORIZED_BUSINESS_USE', 2500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'Nghị định 168/2024/NĐ-CP: sử dụng trái phép lòng đường, vỉa hè để kinh doanh dịch vụ ăn uống, bày bán hàng hóa (khung 2.000.000 - 3.000.000đ)'),
        (84, 107, N'UNAUTHORIZED_TRANSFER', 2500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL),
        (85, 107, N'WASTE_DISPOSAL', 750000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), NULL);
    SET IDENTITY_INSERT PenaltyFeeSchedules OFF;

    SET IDENTITY_INSERT PricingZones ON;
    INSERT INTO PricingZones (zone_id, ward_unit_id, zone_name, price_per_day, available_from, available_to, created_by, created_at, zone_code, regulation_ref, segment_from, segment_to, application_deadline, price_display_unit, price_per_month, quarter_discount_percent, rental_mode, event_start_date, event_end_date, fee_legal_basis, area_half_width_meters) VALUES
        (6, 14, N'Đường Nam Kỳ Khởi Nghĩa (đoạn FPT Complex)', 25000, '05:30:00', '22:00:00', 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'NHS-NKKN', N'QĐ 2215/QĐ-UBND', N'Ngã ba Võ Chí Công', N'Cổng FPT Complex', CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'MONTH', 750000, 10.0, N'STANDARD', NULL, NULL, N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0),
        (7, 14, N'Đường Văn Tiến Dũng (cổng Đại học FPT)', 20000, '05:30:00', '22:30:00', 11, DATEADD(SECOND, -81658, SYSUTCDATETIME()), N'NHS-VTD', N'QĐ 2215/QĐ-UBND', N'Nam Kỳ Khởi Nghĩa', N'Cổng Đại học FPT Đà Nẵng', CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'STANDARD', NULL, NULL, N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 17.0),
        (8, 10, N'Đường Trần Phú', 30000, '05:30:00', '22:30:00', 2, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'HC-TP', N'QĐ 1870/QĐ-UBND', N'Lê Duẩn', N'Hướng Hùng Vương', CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'STANDARD', NULL, NULL, N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0),
        (9, 11, N'Đường Hàm Nghi', 23333, '05:30:00', '22:30:00', 3, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'TK-HN', N'QĐ 1871/QĐ-UBND', N'Lý Thái Tổ', N'Hùng Vương', CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'MONTH', 700000, 10.0, N'STANDARD', NULL, NULL, N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0),
        (10, 107, N'Đường Cách Mạng Tháng Tám', 20000, '05:00:00', '22:00:00', 25, DATEADD(SECOND, -73084, SYSUTCDATETIME()), N'CL-CMT8', N'QĐ 1872/QĐ-UBND', N'Đầu tuyến', N'Cuối tuyến', CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'STANDARD', NULL, NULL, N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0);
    SET IDENTITY_INSERT PricingZones OFF;

    SET IDENTITY_INSERT ZoneFeeComponents ON;
    INSERT INTO ZoneFeeComponents (component_id, zone_id, component_name, calc_basis, unit_amount, sort_order, legal_basis) VALUES
        (16, 6, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 3000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (18, 6, N'Tiền đặt cọc', N'DEPOSIT', 500000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)'),
        (19, 7, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 3000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (21, 7, N'Tiền đặt cọc', N'DEPOSIT', 500000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)'),
        (22, 8, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 3000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (24, 8, N'Tiền đặt cọc', N'DEPOSIT', 500000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)'),
        (25, 9, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 3000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (27, 9, N'Tiền đặt cọc', N'DEPOSIT', 500000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)'),
        (28, 10, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 3000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (30, 10, N'Tiền đặt cọc', N'DEPOSIT', 500000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)');
    SET IDENTITY_INSERT ZoneFeeComponents OFF;

    SET IDENTITY_INSERT StreetFeatures ON;
    INSERT INTO StreetFeatures (feature_id, zone_id, feature_type, label, latitude, longitude, blocks_business, note) VALUES
        (7, 6, N'BUS_STOP', N'Trạm xe buýt FPT Complex', 15.978129, 108.261569, 1, N'Phạm vi 10 m mỗi bên'),
        (8, 6, N'HYDRANT', N'Trụ nước chữa cháy', 15.978095, 108.259560, 1, N'Không được che chắn'),
        (9, 6, N'TREE', N'Cây xanh đô thị', 15.977876, 108.258700, 0, NULL);
    SET IDENTITY_INSERT StreetFeatures OFF;

    SET IDENTITY_INSERT SidewalkSlots ON;
    INSERT INTO SidewalkSlots (slot_id, slot_code, zone_id, latitude, longitude, width_meters, length_meters, slot_status, source, proposed_by_registration_id, proposal_review_status, proposal_photo_url, proposal_reviewed_by, proposal_review_reason, created_at, has_power, has_water, has_trash_bin, business_category, price_override) VALUES
        (34, N'NKKN-01', 6, 15.978078, 108.257904, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (35, N'NKKN-02', 6, 15.977851, 108.257974, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (36, N'NKKN-03', 6, 15.978078, 108.257932, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (37, N'NKKN-04', 6, 15.977851, 108.258002, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (38, N'NKKN-05', 6, 15.978079, 108.257960, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (39, N'NKKN-06', 6, 15.977852, 108.258030, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (40, N'NKKN-07', 6, 15.978079, 108.257988, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (41, N'NKKN-08', 6, 15.977852, 108.258058, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (42, N'NKKN-09', 6, 15.978080, 108.258016, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (43, N'NKKN-10', 6, 15.977853, 108.258086, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (44, N'NKKN-11', 6, 15.978147, 108.261997, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (45, N'NKKN-12', 6, 15.977933, 108.262137, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (46, N'NKKN-13', 6, 15.978147, 108.262025, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (47, N'NKKN-14', 6, 15.977933, 108.262165, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (48, N'NKKN-15', 6, 15.978148, 108.262053, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (49, N'NKKN-16', 6, 15.977934, 108.262193, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (50, N'VTD-01', 7, 15.965541, 108.259579, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (51, N'VTD-02', 7, 15.965481, 108.259814, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (52, N'VTD-03', 7, 15.965515, 108.259589, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (53, N'VTD-04', 7, 15.965455, 108.259824, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (54, N'VTD-05', 7, 15.965490, 108.259598, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (55, N'VTD-06', 7, 15.965430, 108.259833, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (56, N'VTD-07', 7, 15.965464, 108.259608, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (57, N'VTD-08', 7, 15.965404, 108.259843, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (58, N'VTD-09', 7, 15.964949, 108.259833, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (59, N'VTD-10', 7, 15.964889, 108.260079, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -81658, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (60, N'TP-01', 8, 16.071124, 108.224059, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (61, N'TP-02', 8, 16.071034, 108.223935, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (62, N'TP-03', 8, 16.071097, 108.224061, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (63, N'TP-04', 8, 16.071007, 108.223937, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (64, N'TP-05', 8, 16.071070, 108.224062, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (65, N'TP-06', 8, 16.070980, 108.223938, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (66, N'TP-07', 8, 16.071043, 108.224064, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (67, N'TP-08', 8, 16.070953, 108.223940, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (68, N'HN-01', 9, 16.061777, 108.210800, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (69, N'HN-02', 9, 16.061750, 108.210802, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (70, N'HN-03', 9, 16.061723, 108.210805, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (71, N'HN-04', 9, 16.061696, 108.210807, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (72, N'HN-05', 9, 16.061240, 108.210849, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (73, N'HN-06', 9, 16.061213, 108.210851, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (74, N'HN-07', 9, 16.061186, 108.210854, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (75, N'HN-08', 9, 16.061159, 108.210856, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (76, N'CMT8-01', 10, 16.019540, 108.210007, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (77, N'CMT8-02', 10, 16.019547, 108.210034, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (78, N'CMT8-03', 10, 16.019555, 108.210061, 2.0, 3.0, N'ACTIVE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (79, N'CMT8-04', 10, 16.019562, 108.210088, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL),
        (80, N'CMT8-05', 10, 16.019664, 108.210457, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 1, N'FOOD_BEVERAGE', NULL),
        (81, N'CMT8-06', 10, 16.019671, 108.210484, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 0, 1, N'FOOD_BEVERAGE', NULL),
        (82, N'CMT8-07', 10, 16.019679, 108.210511, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 0, 1, 1, N'FOOD_BEVERAGE', NULL),
        (83, N'CMT8-08', 10, 16.019686, 108.210538, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', NULL, NULL, NULL, NULL, NULL, DATEADD(SECOND, -73084, SYSUTCDATETIME()), 1, 1, 0, N'FOOD_BEVERAGE', NULL);
    SET IDENTITY_INSERT SidewalkSlots OFF;

    SET IDENTITY_INSERT BusinessRegistrations ON;
    INSERT INTO BusinessRegistrations (registration_id, vendor_id, vendor_type, display_name, declared_address, address_latitude, address_longitude, ward_unit_id, registration_status, fast_track_flag, reviewed_by, review_decision_reason, reviewed_at, created_at, updated_at, id_number, id_type, id_issued_date, id_issued_place, owner_date_of_birth, owner_gender, owner_ethnicity, owner_nationality, permanent_address, contact_address, business_line, business_line_code, capital_amount, labor_count, planned_start_date, biometric_consent_at, food_safety_commitment_at, identity_verified_by, identity_verified_at, identity_verification_note, ai_check_result, ai_checked_at, no_fixed_location) VALUES
        (11, 5, N'ITINERANT', N'Mì Quảng Cô Hạnh', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1809658, SYSUTCDATETIME()), DATEADD(SECOND, -2155258, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 1, CAST(DATEADD(DAY, -19, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2155258, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (12, 6, N'ITINERANT', N'Bún chả cá Bà Lựu', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1896058, SYSUTCDATETIME()), DATEADD(SECOND, -2241658, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 2, CAST(DATEADD(DAY, -20, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2241658, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (13, 7, N'ITINERANT', N'Bánh mì Phố Hội', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1982458, SYSUTCDATETIME()), DATEADD(SECOND, -2328058, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 25000000, 3, CAST(DATEADD(DAY, -21, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2328058, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (14, 8, N'ITINERANT', N'Cơm gà Út Ly', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2068858, SYSUTCDATETIME()), DATEADD(SECOND, -2414458, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 30000000, 1, CAST(DATEADD(DAY, -22, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2414458, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (15, 9, N'ITINERANT', N'Bánh xèo – Nem lụi Cô Tư', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2155258, SYSUTCDATETIME()), DATEADD(SECOND, -2500858, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 2, CAST(DATEADD(DAY, -23, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2500858, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (16, 10, N'ITINERANT', N'Bún bò Huế O Thương', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2241658, SYSUTCDATETIME()), DATEADD(SECOND, -2587258, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 3, CAST(DATEADD(DAY, -24, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2587258, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (17, 11, N'ITINERANT', N'Ăn vặt Sinh Viên FPT', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2328058, SYSUTCDATETIME()), DATEADD(SECOND, -2673658, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 25000000, 1, CAST(DATEADD(DAY, -25, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2673658, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (18, 12, N'ITINERANT', N'Trà sữa – Nước ép Mây', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2414458, SYSUTCDATETIME()), DATEADD(SECOND, -2760058, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 30000000, 2, CAST(DATEADD(DAY, -26, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2760058, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (19, 13, N'ITINERANT', N'Chè Bé Na', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2500858, SYSUTCDATETIME()), DATEADD(SECOND, -2846458, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 3, CAST(DATEADD(DAY, -27, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2846458, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (20, 14, N'ITINERANT', N'Xôi & Bánh bao Sáng', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2587258, SYSUTCDATETIME()), DATEADD(SECOND, -2932858, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 1, CAST(DATEADD(DAY, -28, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2932858, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (21, 15, N'ITINERANT', N'Phở Bắc Hải Châu', NULL, NULL, NULL, 10, N'APPROVED', 0, 2, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1801084, SYSUTCDATETIME()), DATEADD(SECOND, -2146684, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 1, CAST(DATEADD(DAY, -19, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2146684, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (22, 16, N'ITINERANT', N'Bún chả – Nem nướng Hà Thành', NULL, NULL, NULL, 10, N'APPROVED', 0, 2, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1887484, SYSUTCDATETIME()), DATEADD(SECOND, -2233084, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 2, CAST(DATEADD(DAY, -20, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2233084, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (23, 17, N'ITINERANT', N'Cháo – Bánh canh Trần Phú', NULL, NULL, NULL, 10, N'APPROVED', 0, 2, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1973884, SYSUTCDATETIME()), DATEADD(SECOND, -2319484, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 25000000, 3, CAST(DATEADD(DAY, -21, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2319484, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (24, 18, N'ITINERANT', N'Cà phê – Nước mía Cô Ba', NULL, NULL, NULL, 10, N'APPROVED', 0, 2, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2060284, SYSUTCDATETIME()), DATEADD(SECOND, -2405884, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 30000000, 1, CAST(DATEADD(DAY, -22, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2405884, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (25, 19, N'ITINERANT', N'Đồ nướng Thanh Khê', NULL, NULL, NULL, 11, N'APPROVED', 0, 3, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2146684, SYSUTCDATETIME()), DATEADD(SECOND, -2492284, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 2, CAST(DATEADD(DAY, -23, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2492284, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (26, 20, N'ITINERANT', N'Hải sản bình dân Út Hiền', NULL, NULL, NULL, 11, N'APPROVED', 0, 3, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2233084, SYSUTCDATETIME()), DATEADD(SECOND, -2578684, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 3, CAST(DATEADD(DAY, -24, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2578684, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (27, 21, N'ITINERANT', N'Bánh căn – Bánh xèo Mệ Tư', NULL, NULL, NULL, 11, N'APPROVED', 0, 3, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2319484, SYSUTCDATETIME()), DATEADD(SECOND, -2665084, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 25000000, 1, CAST(DATEADD(DAY, -25, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2665084, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (28, 22, N'ITINERANT', N'Bánh tráng cuốn thịt heo Bà Mười', NULL, NULL, NULL, 107, N'APPROVED', 0, 25, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2405884, SYSUTCDATETIME()), DATEADD(SECOND, -2751484, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 30000000, 2, CAST(DATEADD(DAY, -26, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2751484, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (29, 23, N'ITINERANT', N'Cơm bình dân Cẩm Lệ', NULL, NULL, NULL, 107, N'APPROVED', 0, 25, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2492284, SYSUTCDATETIME()), DATEADD(SECOND, -2837884, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 3, CAST(DATEADD(DAY, -27, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2837884, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (30, 24, N'ITINERANT', N'Kem – Nước dừa Cẩm Lệ', NULL, NULL, NULL, 107, N'APPROVED', 0, 25, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2578684, SYSUTCDATETIME()), DATEADD(SECOND, -2924284, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 1, CAST(DATEADD(DAY, -28, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2924284, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (31, 25, N'ITINERANT', N'Bún mắm nêm Dì Sáu', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1728238, SYSUTCDATETIME()), DATEADD(SECOND, -2073838, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 1, CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2073838, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (32, 26, N'ITINERANT', N'Phở – Hủ tiếu Sáng Sớm', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1814638, SYSUTCDATETIME()), DATEADD(SECOND, -2160238, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 2, CAST(DATEADD(DAY, -19, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2160238, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (33, 27, N'ITINERANT', N'Cơm tấm Út Nhỏ', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1901038, SYSUTCDATETIME()), DATEADD(SECOND, -2246638, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 25000000, 3, CAST(DATEADD(DAY, -20, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2246638, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (34, 28, N'ITINERANT', N'Bánh mì Sài Gòn Cô Út', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -1987438, SYSUTCDATETIME()), DATEADD(SECOND, -2333038, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 30000000, 1, CAST(DATEADD(DAY, -21, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2333038, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (35, 29, N'ITINERANT', N'Ốc – Hải sản Bé Ba', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2073838, SYSUTCDATETIME()), DATEADD(SECOND, -2419438, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 2, CAST(DATEADD(DAY, -22, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2419438, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (36, 30, N'ITINERANT', N'Đồ nướng Sân Trường', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2160238, SYSUTCDATETIME()), DATEADD(SECOND, -2505838, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 3, CAST(DATEADD(DAY, -23, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2505838, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (37, 31, N'ITINERANT', N'Bánh cuốn – Bánh bèo Huế', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2246638, SYSUTCDATETIME()), DATEADD(SECOND, -2592238, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 25000000, 1, CAST(DATEADD(DAY, -24, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2592238, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (38, 32, N'ITINERANT', N'Cháo – Bánh canh Cô Nguyệt', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2333038, SYSUTCDATETIME()), DATEADD(SECOND, -2678638, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 30000000, 2, CAST(DATEADD(DAY, -25, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2678638, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (39, 33, N'ITINERANT', N'Trà chanh – Nước ép Sinh Viên', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2419438, SYSUTCDATETIME()), DATEADD(SECOND, -2765038, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 3, CAST(DATEADD(DAY, -26, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2765038, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (40, 34, N'ITINERANT', N'Cà phê muối Góc Phố', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2505838, SYSUTCDATETIME()), DATEADD(SECOND, -2851438, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 1, CAST(DATEADD(DAY, -27, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2851438, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (41, 35, N'ITINERANT', N'Chè – Kem bơ Thu Hà', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2592238, SYSUTCDATETIME()), DATEADD(SECOND, -2937838, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 25000000, 2, CAST(DATEADD(DAY, -28, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -2937838, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (42, 36, N'ITINERANT', N'Cơm nhà Mẹ Nấu', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2678638, SYSUTCDATETIME()), DATEADD(SECOND, -3024238, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 30000000, 3, CAST(DATEADD(DAY, -29, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -3024238, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (43, 37, N'ITINERANT', N'Bún chả Hà Nội Sinh Viên', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2765038, SYSUTCDATETIME()), DATEADD(SECOND, -3110638, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 15000000, 1, CAST(DATEADD(DAY, -30, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -3110638, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (44, 38, N'ITINERANT', N'Xôi gà – Bánh bao Cô Mai', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2851438, SYSUTCDATETIME()), DATEADD(SECOND, -3197038, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 20000000, 2, CAST(DATEADD(DAY, -31, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -3197038, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (45, 39, N'ITINERANT', N'Ăn vặt Cổng Trường', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -2937838, SYSUTCDATETIME()), DATEADD(SECOND, -3283438, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 25000000, 3, CAST(DATEADD(DAY, -32, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -3283438, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1),
        (46, 40, N'ITINERANT', N'Mì Quảng – Bún bò Ôn Thi', NULL, NULL, NULL, 14, N'APPROVED', 0, 11, N'Hồ sơ đầy đủ, đủ điều kiện kinh doanh tại tuyến được quy hoạch.', DATEADD(SECOND, -3024238, SYSUTCDATETIME()), DATEADD(SECOND, -3369838, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, N'Việt Nam', NULL, NULL, N'Dịch vụ ăn uống đường phố', NULL, 30000000, 1, CAST(DATEADD(DAY, -33, SYSUTCDATETIME()) AS DATE), NULL, DATEADD(SECOND, -3369838, SYSUTCDATETIME()), NULL, NULL, NULL, NULL, NULL, 1);
    SET IDENTITY_INSERT BusinessRegistrations OFF;

    SET IDENTITY_INSERT RentalApplications ON;
    INSERT INTO RentalApplications (application_id, registration_id, slot_id, application_method, requested_term_days, application_status, reviewed_by, review_decision_reason, reviewed_at, created_at, commitments_accepted_at) VALUES
        (16, 11, 34, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81640, SYSUTCDATETIME()), DATEADD(SECOND, -81641, SYSUTCDATETIME()), DATEADD(SECOND, -81641, SYSUTCDATETIME())),
        (17, 12, 35, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81636, SYSUTCDATETIME()), DATEADD(SECOND, -81636, SYSUTCDATETIME()), DATEADD(SECOND, -81636, SYSUTCDATETIME())),
        (18, 13, 36, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81634, SYSUTCDATETIME()), DATEADD(SECOND, -81634, SYSUTCDATETIME()), DATEADD(SECOND, -81634, SYSUTCDATETIME())),
        (19, 14, 37, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81632, SYSUTCDATETIME()), DATEADD(SECOND, -81632, SYSUTCDATETIME()), DATEADD(SECOND, -81632, SYSUTCDATETIME())),
        (20, 15, 38, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81630, SYSUTCDATETIME()), DATEADD(SECOND, -81630, SYSUTCDATETIME()), DATEADD(SECOND, -81630, SYSUTCDATETIME())),
        (21, 16, 50, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81628, SYSUTCDATETIME()), DATEADD(SECOND, -81628, SYSUTCDATETIME()), DATEADD(SECOND, -81628, SYSUTCDATETIME())),
        (22, 17, 51, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81626, SYSUTCDATETIME()), DATEADD(SECOND, -81626, SYSUTCDATETIME()), DATEADD(SECOND, -81626, SYSUTCDATETIME())),
        (23, 18, 52, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81624, SYSUTCDATETIME()), DATEADD(SECOND, -81624, SYSUTCDATETIME()), DATEADD(SECOND, -81624, SYSUTCDATETIME())),
        (24, 19, 53, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81622, SYSUTCDATETIME()), DATEADD(SECOND, -81622, SYSUTCDATETIME()), DATEADD(SECOND, -81622, SYSUTCDATETIME())),
        (25, 20, 54, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -81620, SYSUTCDATETIME()), DATEADD(SECOND, -81620, SYSUTCDATETIME()), DATEADD(SECOND, -81620, SYSUTCDATETIME())),
        (26, 21, 60, N'MANUAL_SELECTED', 90, N'APPROVED', 2, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71489, SYSUTCDATETIME()), DATEADD(SECOND, -71490, SYSUTCDATETIME()), DATEADD(SECOND, -71491, SYSUTCDATETIME())),
        (27, 22, 61, N'MANUAL_SELECTED', 90, N'APPROVED', 2, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71477, SYSUTCDATETIME()), DATEADD(SECOND, -71477, SYSUTCDATETIME()), DATEADD(SECOND, -71477, SYSUTCDATETIME())),
        (28, 23, 62, N'MANUAL_SELECTED', 90, N'APPROVED', 2, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71471, SYSUTCDATETIME()), DATEADD(SECOND, -71471, SYSUTCDATETIME()), DATEADD(SECOND, -71471, SYSUTCDATETIME())),
        (29, 24, 63, N'MANUAL_SELECTED', 90, N'APPROVED', 2, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71461, SYSUTCDATETIME()), DATEADD(SECOND, -71462, SYSUTCDATETIME()), DATEADD(SECOND, -71462, SYSUTCDATETIME())),
        (30, 25, 68, N'MANUAL_SELECTED', 90, N'APPROVED', 3, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71457, SYSUTCDATETIME()), DATEADD(SECOND, -71457, SYSUTCDATETIME()), DATEADD(SECOND, -71457, SYSUTCDATETIME())),
        (31, 26, 69, N'MANUAL_SELECTED', 90, N'APPROVED', 3, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71452, SYSUTCDATETIME()), DATEADD(SECOND, -71452, SYSUTCDATETIME()), DATEADD(SECOND, -71452, SYSUTCDATETIME())),
        (32, 27, 70, N'MANUAL_SELECTED', 90, N'APPROVED', 3, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71447, SYSUTCDATETIME()), DATEADD(SECOND, -71447, SYSUTCDATETIME()), DATEADD(SECOND, -71447, SYSUTCDATETIME())),
        (33, 28, 76, N'MANUAL_SELECTED', 90, N'APPROVED', 25, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71442, SYSUTCDATETIME()), DATEADD(SECOND, -71442, SYSUTCDATETIME()), DATEADD(SECOND, -71442, SYSUTCDATETIME())),
        (34, 29, 77, N'MANUAL_SELECTED', 90, N'APPROVED', 25, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71437, SYSUTCDATETIME()), DATEADD(SECOND, -71437, SYSUTCDATETIME()), DATEADD(SECOND, -71437, SYSUTCDATETIME())),
        (35, 30, 78, N'MANUAL_SELECTED', 90, N'APPROVED', 25, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -71433, SYSUTCDATETIME()), DATEADD(SECOND, -71433, SYSUTCDATETIME()), DATEADD(SECOND, -71433, SYSUTCDATETIME())),
        (36, 31, 39, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -207, SYSUTCDATETIME()), DATEADD(SECOND, -208, SYSUTCDATETIME()), DATEADD(SECOND, -209, SYSUTCDATETIME())),
        (37, 32, 40, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -202, SYSUTCDATETIME()), DATEADD(SECOND, -202, SYSUTCDATETIME()), DATEADD(SECOND, -202, SYSUTCDATETIME())),
        (38, 33, 41, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -188, SYSUTCDATETIME()), DATEADD(SECOND, -189, SYSUTCDATETIME()), DATEADD(SECOND, -189, SYSUTCDATETIME())),
        (39, 34, 42, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -186, SYSUTCDATETIME()), DATEADD(SECOND, -186, SYSUTCDATETIME()), DATEADD(SECOND, -186, SYSUTCDATETIME())),
        (40, 35, 43, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (41, 36, 44, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (42, 37, 45, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (43, 38, 46, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -168, SYSUTCDATETIME()), DATEADD(SECOND, -168, SYSUTCDATETIME()), DATEADD(SECOND, -168, SYSUTCDATETIME())),
        (44, 39, 47, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -91, SYSUTCDATETIME()), DATEADD(SECOND, -91, SYSUTCDATETIME()), DATEADD(SECOND, -91, SYSUTCDATETIME())),
        (45, 40, 48, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -39, SYSUTCDATETIME()), DATEADD(SECOND, -39, SYSUTCDATETIME()), DATEADD(SECOND, -39, SYSUTCDATETIME())),
        (46, 41, 49, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -8, SYSUTCDATETIME()), DATEADD(SECOND, -8, SYSUTCDATETIME()), DATEADD(SECOND, -8, SYSUTCDATETIME())),
        (47, 42, 55, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -6, SYSUTCDATETIME()), DATEADD(SECOND, -6, SYSUTCDATETIME()), DATEADD(SECOND, -6, SYSUTCDATETIME())),
        (48, 43, 56, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (49, 44, 57, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -3, SYSUTCDATETIME()), DATEADD(SECOND, -3, SYSUTCDATETIME()), DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (50, 45, 58, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, -1, SYSUTCDATETIME()), DATEADD(SECOND, -1, SYSUTCDATETIME()), DATEADD(SECOND, -1, SYSUTCDATETIME())),
        (51, 46, 59, N'MANUAL_SELECTED', 90, N'APPROVED', 11, N'Vị trí phù hợp quy hoạch tuyến, hồ sơ đầy đủ.', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME()));
    SET IDENTITY_INSERT RentalApplications OFF;

    SET IDENTITY_INSERT RentalContracts ON;
    INSERT INTO RentalContracts
        (contract_id, application_id, slot_id, vendor_id, start_date, end_date, contract_status, created_at,
         slot_latitude, slot_longitude, slot_width_meters, slot_length_meters, slot_bearing_degrees)
    SELECT v.*, s.latitude, s.longitude, s.width_meters, s.length_meters, s.bearing_degrees
    FROM (VALUES
        (14, 16, 34, 5, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81640, SYSUTCDATETIME())),
        (15, 17, 35, 6, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81636, SYSUTCDATETIME())),
        (16, 18, 36, 7, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81634, SYSUTCDATETIME())),
        (17, 19, 37, 8, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81632, SYSUTCDATETIME())),
        (18, 20, 38, 9, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81630, SYSUTCDATETIME())),
        (19, 21, 50, 10, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81628, SYSUTCDATETIME())),
        (20, 22, 51, 11, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81626, SYSUTCDATETIME())),
        (21, 23, 52, 12, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81624, SYSUTCDATETIME())),
        (22, 24, 53, 13, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81622, SYSUTCDATETIME())),
        (23, 25, 54, 14, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -81620, SYSUTCDATETIME())),
        (24, 26, 60, 15, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71489, SYSUTCDATETIME())),
        (25, 27, 61, 16, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71477, SYSUTCDATETIME())),
        (26, 28, 62, 17, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71471, SYSUTCDATETIME())),
        (27, 29, 63, 18, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71461, SYSUTCDATETIME())),
        (28, 30, 68, 19, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71457, SYSUTCDATETIME())),
        (29, 31, 69, 20, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71452, SYSUTCDATETIME())),
        (30, 32, 70, 21, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71447, SYSUTCDATETIME())),
        (31, 33, 76, 22, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71442, SYSUTCDATETIME())),
        (32, 34, 77, 23, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71437, SYSUTCDATETIME())),
        (33, 35, 78, 24, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 88, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -71433, SYSUTCDATETIME())),
        (34, 36, 39, 25, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -207, SYSUTCDATETIME())),
        (35, 37, 40, 26, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -202, SYSUTCDATETIME())),
        (36, 38, 41, 27, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -188, SYSUTCDATETIME())),
        (37, 39, 42, 28, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -186, SYSUTCDATETIME())),
        (38, 40, 43, 29, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (39, 41, 44, 30, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (40, 42, 45, 31, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (41, 43, 46, 32, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -168, SYSUTCDATETIME())),
        (42, 44, 47, 33, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -91, SYSUTCDATETIME())),
        (43, 45, 48, 34, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -39, SYSUTCDATETIME())),
        (44, 46, 49, 35, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -8, SYSUTCDATETIME())),
        (45, 47, 55, 36, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -6, SYSUTCDATETIME())),
        (46, 48, 56, 37, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (47, 49, 57, 38, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (48, 50, 58, 39, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, -1, SYSUTCDATETIME())),
        (49, 51, 59, 40, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), N'ACTIVE', DATEADD(SECOND, 0, SYSUTCDATETIME()))
    ) AS v (contract_id, application_id, slot_id, vendor_id, start_date, end_date, contract_status, created_at)
    JOIN SidewalkSlots s ON s.slot_id = v.slot_id;
    SET IDENTITY_INSERT RentalContracts OFF;

    SET IDENTITY_INSERT DigitalPermits ON;
    INSERT INTO DigitalPermits (permit_id, contract_id, qr_payload, permit_status, issued_at, suspended_at, suspension_reason, revoked_at, revocation_reason) VALUES
        (3, 14, N'SEED-PERMIT-CONTRACT-14-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81640, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (4, 15, N'SEED-PERMIT-CONTRACT-15-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81636, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (5, 16, N'SEED-PERMIT-CONTRACT-16-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81634, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (6, 17, N'SEED-PERMIT-CONTRACT-17-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81632, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (7, 18, N'SEED-PERMIT-CONTRACT-18-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81630, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (8, 19, N'SEED-PERMIT-CONTRACT-19-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81628, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (9, 20, N'SEED-PERMIT-CONTRACT-20-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81626, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (10, 21, N'SEED-PERMIT-CONTRACT-21-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81624, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (11, 22, N'SEED-PERMIT-CONTRACT-22-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81622, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (12, 23, N'SEED-PERMIT-CONTRACT-23-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -81620, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (13, 24, N'SEED-PERMIT-CONTRACT-24-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71489, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (14, 25, N'SEED-PERMIT-CONTRACT-25-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71477, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (15, 26, N'SEED-PERMIT-CONTRACT-26-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71471, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (16, 27, N'SEED-PERMIT-CONTRACT-27-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71461, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (17, 28, N'SEED-PERMIT-CONTRACT-28-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71457, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (18, 29, N'SEED-PERMIT-CONTRACT-29-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71452, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (19, 30, N'SEED-PERMIT-CONTRACT-30-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71447, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (20, 31, N'SEED-PERMIT-CONTRACT-31-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71442, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (21, 32, N'SEED-PERMIT-CONTRACT-32-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71437, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (22, 33, N'SEED-PERMIT-CONTRACT-33-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -71433, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (23, 34, N'SEED-PERMIT-CONTRACT-34-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -207, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (24, 35, N'SEED-PERMIT-CONTRACT-35-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -202, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (25, 36, N'SEED-PERMIT-CONTRACT-36-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -188, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (26, 37, N'SEED-PERMIT-CONTRACT-37-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -186, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (27, 38, N'SEED-PERMIT-CONTRACT-38-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -184, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (28, 39, N'SEED-PERMIT-CONTRACT-39-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -182, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (29, 40, N'SEED-PERMIT-CONTRACT-40-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -180, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (30, 41, N'SEED-PERMIT-CONTRACT-41-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -168, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (31, 42, N'SEED-PERMIT-CONTRACT-42-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -91, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (32, 43, N'SEED-PERMIT-CONTRACT-43-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -39, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (33, 44, N'SEED-PERMIT-CONTRACT-44-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -8, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (34, 45, N'SEED-PERMIT-CONTRACT-45-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -6, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (35, 46, N'SEED-PERMIT-CONTRACT-46-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -5, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (36, 47, N'SEED-PERMIT-CONTRACT-47-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -3, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (37, 48, N'SEED-PERMIT-CONTRACT-48-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, -1, SYSUTCDATETIME()), NULL, NULL, NULL, NULL),
        (38, 49, N'SEED-PERMIT-CONTRACT-49-DO-NOT-SCAN', N'ACTIVE', DATEADD(SECOND, 0, SYSUTCDATETIME()), NULL, NULL, NULL, NULL);
    SET IDENTITY_INSERT DigitalPermits OFF;

    SET IDENTITY_INSERT FeeSchedules ON;
    INSERT INTO FeeSchedules (fee_schedule_id, contract_id, revision, total_amount, generated_at, superseded_at) VALUES
        (3, 3, 1, 2630000, DATEADD(SECOND, -81642, SYSUTCDATETIME()), NULL),
        (4, 10, 1, 12695000, DATEADD(SECOND, -81642, SYSUTCDATETIME()), NULL),
        (5, 13, 1, 5690000, DATEADD(SECOND, -81642, SYSUTCDATETIME()), NULL),
        (6, 14, 1, 2945000, DATEADD(SECOND, -81640, SYSUTCDATETIME()), NULL),
        (7, 15, 1, 2945000, DATEADD(SECOND, -81636, SYSUTCDATETIME()), NULL),
        (8, 16, 1, 2945000, DATEADD(SECOND, -81634, SYSUTCDATETIME()), NULL),
        (9, 17, 1, 2945000, DATEADD(SECOND, -81632, SYSUTCDATETIME()), NULL),
        (10, 18, 1, 2945000, DATEADD(SECOND, -81630, SYSUTCDATETIME()), NULL),
        (11, 19, 1, 2720000, DATEADD(SECOND, -81628, SYSUTCDATETIME()), NULL),
        (12, 20, 1, 2720000, DATEADD(SECOND, -81626, SYSUTCDATETIME()), NULL),
        (13, 21, 1, 2720000, DATEADD(SECOND, -81624, SYSUTCDATETIME()), NULL),
        (14, 22, 1, 2720000, DATEADD(SECOND, -81622, SYSUTCDATETIME()), NULL),
        (15, 23, 1, 2720000, DATEADD(SECOND, -81620, SYSUTCDATETIME()), NULL),
        (16, 24, 1, 3620000, DATEADD(SECOND, -71489, SYSUTCDATETIME()), NULL),
        (17, 25, 1, 3620000, DATEADD(SECOND, -71477, SYSUTCDATETIME()), NULL),
        (18, 26, 1, 3620000, DATEADD(SECOND, -71471, SYSUTCDATETIME()), NULL),
        (19, 27, 1, 3620000, DATEADD(SECOND, -71461, SYSUTCDATETIME()), NULL),
        (20, 28, 1, 2810000, DATEADD(SECOND, -71457, SYSUTCDATETIME()), NULL),
        (21, 29, 1, 2810000, DATEADD(SECOND, -71452, SYSUTCDATETIME()), NULL),
        (22, 30, 1, 2810000, DATEADD(SECOND, -71447, SYSUTCDATETIME()), NULL),
        (23, 31, 1, 2720000, DATEADD(SECOND, -71442, SYSUTCDATETIME()), NULL),
        (24, 32, 1, 2720000, DATEADD(SECOND, -71437, SYSUTCDATETIME()), NULL),
        (25, 33, 1, 2720000, DATEADD(SECOND, -71433, SYSUTCDATETIME()), NULL),
        (26, 34, 1, 2945000, DATEADD(SECOND, -207, SYSUTCDATETIME()), NULL),
        (27, 35, 1, 2945000, DATEADD(SECOND, -202, SYSUTCDATETIME()), NULL),
        (28, 36, 1, 2945000, DATEADD(SECOND, -188, SYSUTCDATETIME()), NULL),
        (29, 37, 1, 2945000, DATEADD(SECOND, -186, SYSUTCDATETIME()), NULL),
        (30, 38, 1, 2945000, DATEADD(SECOND, -184, SYSUTCDATETIME()), NULL),
        (31, 39, 1, 2945000, DATEADD(SECOND, -182, SYSUTCDATETIME()), NULL),
        (32, 40, 1, 2945000, DATEADD(SECOND, -180, SYSUTCDATETIME()), NULL),
        (33, 41, 1, 2945000, DATEADD(SECOND, -168, SYSUTCDATETIME()), NULL),
        (34, 42, 1, 2945000, DATEADD(SECOND, -91, SYSUTCDATETIME()), NULL),
        (35, 43, 1, 2945000, DATEADD(SECOND, -39, SYSUTCDATETIME()), NULL),
        (36, 44, 1, 2945000, DATEADD(SECOND, -8, SYSUTCDATETIME()), NULL),
        (37, 45, 1, 2720000, DATEADD(SECOND, -6, SYSUTCDATETIME()), NULL),
        (38, 46, 1, 2720000, DATEADD(SECOND, -5, SYSUTCDATETIME()), NULL),
        (39, 47, 1, 2720000, DATEADD(SECOND, -3, SYSUTCDATETIME()), NULL),
        (40, 48, 1, 2720000, DATEADD(SECOND, -1, SYSUTCDATETIME()), NULL),
        (41, 49, 1, 2720000, DATEADD(SECOND, 0, SYSUTCDATETIME()), NULL);
    SET IDENTITY_INSERT FeeSchedules OFF;

    SET IDENTITY_INSERT FeeScheduleItems ON;
    INSERT INTO FeeScheduleItems (fee_item_id, fee_schedule_id, due_date, amount, item_status, paid_at, deposit_amount, original_amount, adjusted_by, adjusted_at, adjustment_reason) VALUES
        (10, 3, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 1640000, N'PENDING', NULL, 500000, NULL, NULL, NULL, NULL),
        (11, 3, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (12, 4, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 1640000, N'PENDING', NULL, 500000, NULL, NULL, NULL, NULL),
        (13, 4, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (14, 4, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (15, 4, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (16, 4, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (17, 4, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (18, 4, CAST(DATEADD(DAY, 89, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (19, 4, CAST(DATEADD(DAY, 119, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (20, 4, CAST(DATEADD(DAY, 149, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (21, 4, CAST(DATEADD(DAY, 179, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (22, 4, CAST(DATEADD(DAY, 209, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (23, 4, CAST(DATEADD(DAY, 239, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (24, 4, CAST(DATEADD(DAY, 269, SYSUTCDATETIME()) AS DATE), 165000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (25, 5, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 1490000, N'PENDING', NULL, 500000, NULL, NULL, NULL, NULL),
        (26, 5, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 840000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (27, 5, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 840000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (28, 5, CAST(DATEADD(DAY, 6, SYSUTCDATETIME()) AS DATE), 840000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (29, 5, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 840000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (30, 5, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 840000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (31, 6, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -81639, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (32, 6, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (33, 6, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (34, 7, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -81635, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (35, 7, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (36, 7, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (37, 8, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -81633, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (38, 8, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (39, 8, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (40, 9, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -81631, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (41, 9, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (42, 9, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (43, 10, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -81629, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (44, 10, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (45, 10, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (46, 11, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -81627, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (47, 11, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (48, 11, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (49, 12, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -81625, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (50, 12, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (51, 12, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (52, 13, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -81623, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (53, 13, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (54, 13, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (55, 14, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -81621, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (56, 14, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (57, 14, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (58, 15, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -81619, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (59, 15, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (60, 15, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (61, 16, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1640000, N'PAID', DATEADD(SECOND, -71487, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (62, 16, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (63, 16, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (64, 17, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1640000, N'PAID', DATEADD(SECOND, -71475, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (65, 17, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (66, 17, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (67, 18, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1640000, N'PAID', DATEADD(SECOND, -71469, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (68, 18, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (69, 18, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (70, 19, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1640000, N'PAID', DATEADD(SECOND, -71460, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (71, 19, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (72, 19, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 990000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (73, 20, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1370000, N'PAID', DATEADD(SECOND, -71455, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (74, 20, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 720000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (75, 20, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 720000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (76, 21, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1370000, N'PAID', DATEADD(SECOND, -71450, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (77, 21, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 720000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (78, 21, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 720000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (79, 22, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1370000, N'PAID', DATEADD(SECOND, -71445, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (80, 22, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 720000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (81, 22, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 720000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (82, 23, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -71441, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (83, 23, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (84, 23, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (85, 24, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -71436, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (86, 24, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (87, 24, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (88, 25, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -71432, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (89, 25, CAST(DATEADD(DAY, 29, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (90, 25, CAST(DATEADD(DAY, 59, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (91, 26, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -206, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (92, 26, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (93, 26, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (94, 27, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -201, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (95, 27, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (96, 27, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (97, 28, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -187, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (98, 28, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (99, 28, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (100, 29, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -185, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (101, 29, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (102, 29, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (103, 30, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -183, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (104, 30, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (105, 30, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (106, 31, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -181, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (107, 31, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (108, 31, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (109, 32, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -178, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (110, 32, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (111, 32, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (112, 33, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -167, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (113, 33, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (114, 33, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (115, 34, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -90, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (116, 34, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (117, 34, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (118, 35, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -38, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (119, 35, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (120, 35, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (121, 36, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1415000, N'PAID', DATEADD(SECOND, -7, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (122, 36, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (123, 36, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 765000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (124, 37, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -5, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (125, 37, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (126, 37, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (127, 38, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -4, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (128, 38, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (129, 38, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (130, 39, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, -2, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (131, 39, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (132, 39, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (133, 40, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, 0, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (134, 40, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (135, 40, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (136, 41, CAST(DATEADD(DAY, 0, SYSUTCDATETIME()) AS DATE), 1340000, N'PAID', DATEADD(SECOND, 1, SYSUTCDATETIME()), 500000, NULL, NULL, NULL, NULL),
        (137, 41, CAST(DATEADD(DAY, 30, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL),
        (138, 41, CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), 690000, N'PENDING', NULL, 0, NULL, NULL, NULL, NULL);
    SET IDENTITY_INSERT FeeScheduleItems OFF;

    SET IDENTITY_INSERT PaymentTransactions ON;
    INSERT INTO PaymentTransactions (transaction_id, idempotency_key, payment_purpose, fee_item_id, penalty_id, order_id, provider, provider_reference, amount, transaction_status, callback_received_at, created_at, payee_account_id, checkout_payload) VALUES
        (11, N'OFFLINE-ef8e13af06704c02b2a99c26e5a9f423', N'RENTAL_FEE', 31, NULL, NULL, N'CASH', N'PT-NHS-0014', 1415000, N'SUCCESS', DATEADD(SECOND, -81639, SYSUTCDATETIME()), DATEADD(SECOND, -81639, SYSUTCDATETIME()), NULL, NULL),
        (12, N'OFFLINE-75d7a63f3c4b43f293c2a8b446941450', N'RENTAL_FEE', 34, NULL, NULL, N'CASH', N'PT-NHS-0015', 1415000, N'SUCCESS', DATEADD(SECOND, -81635, SYSUTCDATETIME()), DATEADD(SECOND, -81635, SYSUTCDATETIME()), NULL, NULL),
        (13, N'OFFLINE-5bc9524622ca416bbf7ba34362acd166', N'RENTAL_FEE', 37, NULL, NULL, N'CASH', N'PT-NHS-0016', 1415000, N'SUCCESS', DATEADD(SECOND, -81633, SYSUTCDATETIME()), DATEADD(SECOND, -81633, SYSUTCDATETIME()), NULL, NULL),
        (14, N'OFFLINE-71112829b6b348c8a8367c62803fd58b', N'RENTAL_FEE', 40, NULL, NULL, N'CASH', N'PT-NHS-0017', 1415000, N'SUCCESS', DATEADD(SECOND, -81631, SYSUTCDATETIME()), DATEADD(SECOND, -81631, SYSUTCDATETIME()), NULL, NULL),
        (15, N'OFFLINE-0053ea93aa6a45a3b118cfbd1f8c245a', N'RENTAL_FEE', 43, NULL, NULL, N'CASH', N'PT-NHS-0018', 1415000, N'SUCCESS', DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME()), NULL, NULL),
        (16, N'OFFLINE-157f62a1036b492f9567f3fceaed1ad9', N'RENTAL_FEE', 46, NULL, NULL, N'CASH', N'PT-NHS-0019', 1340000, N'SUCCESS', DATEADD(SECOND, -81627, SYSUTCDATETIME()), DATEADD(SECOND, -81627, SYSUTCDATETIME()), NULL, NULL),
        (17, N'OFFLINE-73b1b088c29e48748521f1ea73bc019b', N'RENTAL_FEE', 49, NULL, NULL, N'CASH', N'PT-NHS-0020', 1340000, N'SUCCESS', DATEADD(SECOND, -81625, SYSUTCDATETIME()), DATEADD(SECOND, -81625, SYSUTCDATETIME()), NULL, NULL),
        (18, N'OFFLINE-bc3cdbaef810463180c8d6a06b6ecc80', N'RENTAL_FEE', 52, NULL, NULL, N'CASH', N'PT-NHS-0021', 1340000, N'SUCCESS', DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME()), NULL, NULL),
        (19, N'OFFLINE-d84d0fa71f10494fb32e9d60fd4d27fd', N'RENTAL_FEE', 55, NULL, NULL, N'CASH', N'PT-NHS-0022', 1340000, N'SUCCESS', DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME()), NULL, NULL),
        (20, N'OFFLINE-a72bf537bc434d49a97a28728a8d564e', N'RENTAL_FEE', 58, NULL, NULL, N'CASH', N'PT-NHS-0023', 1340000, N'SUCCESS', DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME()), NULL, NULL),
        (21, N'OFFLINE-ac314ab80f2d48f1ac42bb3531c4411d', N'RENTAL_FEE', 61, NULL, NULL, N'CASH', N'PT-10-0024', 1640000, N'SUCCESS', DATEADD(SECOND, -71487, SYSUTCDATETIME()), DATEADD(SECOND, -71487, SYSUTCDATETIME()), NULL, NULL),
        (22, N'OFFLINE-88513d4b3de04be8aed7b1e84c0dc939', N'RENTAL_FEE', 64, NULL, NULL, N'CASH', N'PT-10-0025', 1640000, N'SUCCESS', DATEADD(SECOND, -71475, SYSUTCDATETIME()), DATEADD(SECOND, -71475, SYSUTCDATETIME()), NULL, NULL),
        (23, N'OFFLINE-a2ae70e90331480a89e7501958644f0a', N'RENTAL_FEE', 67, NULL, NULL, N'CASH', N'PT-10-0026', 1640000, N'SUCCESS', DATEADD(SECOND, -71469, SYSUTCDATETIME()), DATEADD(SECOND, -71469, SYSUTCDATETIME()), NULL, NULL),
        (24, N'OFFLINE-bb902f787d3b47a0933c8735ea53c26c', N'RENTAL_FEE', 70, NULL, NULL, N'CASH', N'PT-10-0027', 1640000, N'SUCCESS', DATEADD(SECOND, -71460, SYSUTCDATETIME()), DATEADD(SECOND, -71460, SYSUTCDATETIME()), NULL, NULL),
        (25, N'OFFLINE-f7ac37b8617e428c87dbdd9b526cd0b8', N'RENTAL_FEE', 73, NULL, NULL, N'CASH', N'PT-11-0028', 1370000, N'SUCCESS', DATEADD(SECOND, -71455, SYSUTCDATETIME()), DATEADD(SECOND, -71455, SYSUTCDATETIME()), NULL, NULL),
        (26, N'OFFLINE-ce9a8eec711445a4bb125d69c818bb1b', N'RENTAL_FEE', 76, NULL, NULL, N'CASH', N'PT-11-0029', 1370000, N'SUCCESS', DATEADD(SECOND, -71450, SYSUTCDATETIME()), DATEADD(SECOND, -71450, SYSUTCDATETIME()), NULL, NULL),
        (27, N'OFFLINE-7234d929bdf14173a7448f9c3d67357f', N'RENTAL_FEE', 79, NULL, NULL, N'CASH', N'PT-11-0030', 1370000, N'SUCCESS', DATEADD(SECOND, -71445, SYSUTCDATETIME()), DATEADD(SECOND, -71445, SYSUTCDATETIME()), NULL, NULL),
        (28, N'OFFLINE-a013ba19c561445b9389a7b93ef59b32', N'RENTAL_FEE', 82, NULL, NULL, N'CASH', N'PT-107-0031', 1340000, N'SUCCESS', DATEADD(SECOND, -71441, SYSUTCDATETIME()), DATEADD(SECOND, -71441, SYSUTCDATETIME()), NULL, NULL),
        (29, N'OFFLINE-5d938e010389471a9a6867fc97fa2a0a', N'RENTAL_FEE', 85, NULL, NULL, N'CASH', N'PT-107-0032', 1340000, N'SUCCESS', DATEADD(SECOND, -71436, SYSUTCDATETIME()), DATEADD(SECOND, -71436, SYSUTCDATETIME()), NULL, NULL),
        (30, N'OFFLINE-8a02292b2d704fc4b6fd55c679fde44d', N'RENTAL_FEE', 88, NULL, NULL, N'CASH', N'PT-107-0033', 1340000, N'SUCCESS', DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME()), NULL, NULL),
        (31, N'OFFLINE-b5c8e70659724becb68221b77d0adbd5', N'RENTAL_FEE', 91, NULL, NULL, N'CASH', N'PT-14-0034', 1415000, N'SUCCESS', DATEADD(SECOND, -206, SYSUTCDATETIME()), DATEADD(SECOND, -206, SYSUTCDATETIME()), NULL, NULL),
        (32, N'OFFLINE-23ea646c983e454abe7ec2cbed285bd3', N'RENTAL_FEE', 94, NULL, NULL, N'CASH', N'PT-14-0035', 1415000, N'SUCCESS', DATEADD(SECOND, -201, SYSUTCDATETIME()), DATEADD(SECOND, -201, SYSUTCDATETIME()), NULL, NULL),
        (33, N'OFFLINE-a731e14318f84a03abd6310c30df6d18', N'RENTAL_FEE', 97, NULL, NULL, N'CASH', N'PT-14-0036', 1415000, N'SUCCESS', DATEADD(SECOND, -187, SYSUTCDATETIME()), DATEADD(SECOND, -187, SYSUTCDATETIME()), NULL, NULL),
        (34, N'OFFLINE-3117a17591494fb19298fd618f7b9e5c', N'RENTAL_FEE', 100, NULL, NULL, N'CASH', N'PT-14-0037', 1415000, N'SUCCESS', DATEADD(SECOND, -185, SYSUTCDATETIME()), DATEADD(SECOND, -185, SYSUTCDATETIME()), NULL, NULL),
        (35, N'OFFLINE-7a7b566109cf4b8eab3a5be3a80a8961', N'RENTAL_FEE', 103, NULL, NULL, N'CASH', N'PT-14-0038', 1415000, N'SUCCESS', DATEADD(SECOND, -183, SYSUTCDATETIME()), DATEADD(SECOND, -183, SYSUTCDATETIME()), NULL, NULL),
        (36, N'OFFLINE-cdd4679864d94d1092f563ae711f0b5a', N'RENTAL_FEE', 106, NULL, NULL, N'CASH', N'PT-14-0039', 1415000, N'SUCCESS', DATEADD(SECOND, -181, SYSUTCDATETIME()), DATEADD(SECOND, -181, SYSUTCDATETIME()), NULL, NULL),
        (37, N'OFFLINE-9a1cba296e24458fb288d818ae9c5918', N'RENTAL_FEE', 109, NULL, NULL, N'CASH', N'PT-14-0040', 1415000, N'SUCCESS', DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME()), NULL, NULL),
        (38, N'OFFLINE-aab0bf1309824b1aa0539a61a9cd0360', N'RENTAL_FEE', 112, NULL, NULL, N'CASH', N'PT-14-0041', 1415000, N'SUCCESS', DATEADD(SECOND, -167, SYSUTCDATETIME()), DATEADD(SECOND, -167, SYSUTCDATETIME()), NULL, NULL),
        (39, N'OFFLINE-1c7ef798ba514e259e71b2a4f2ba2670', N'RENTAL_FEE', 115, NULL, NULL, N'CASH', N'PT-14-0042', 1415000, N'SUCCESS', DATEADD(SECOND, -90, SYSUTCDATETIME()), DATEADD(SECOND, -90, SYSUTCDATETIME()), NULL, NULL),
        (40, N'OFFLINE-b134da6191774a4fb968c96def567965', N'RENTAL_FEE', 118, NULL, NULL, N'CASH', N'PT-14-0043', 1415000, N'SUCCESS', DATEADD(SECOND, -38, SYSUTCDATETIME()), DATEADD(SECOND, -38, SYSUTCDATETIME()), NULL, NULL),
        (41, N'OFFLINE-2b4c60787bc643c4905da19a9483bdd4', N'RENTAL_FEE', 121, NULL, NULL, N'CASH', N'PT-14-0044', 1415000, N'SUCCESS', DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME()), NULL, NULL),
        (42, N'OFFLINE-f9e0778b0d72475ab92a0630aa900443', N'RENTAL_FEE', 124, NULL, NULL, N'CASH', N'PT-14-0045', 1340000, N'SUCCESS', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME()), NULL, NULL),
        (43, N'OFFLINE-b496c9aea82145cbbcac8455ba20b893', N'RENTAL_FEE', 127, NULL, NULL, N'CASH', N'PT-14-0046', 1340000, N'SUCCESS', DATEADD(SECOND, -4, SYSUTCDATETIME()), DATEADD(SECOND, -4, SYSUTCDATETIME()), NULL, NULL),
        (44, N'OFFLINE-e8f4535960ce4394b49ea1551192c1d3', N'RENTAL_FEE', 130, NULL, NULL, N'CASH', N'PT-14-0047', 1340000, N'SUCCESS', DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME()), NULL, NULL),
        (45, N'OFFLINE-7bddac42192c40ed9353abf0e1285862', N'RENTAL_FEE', 133, NULL, NULL, N'CASH', N'PT-14-0048', 1340000, N'SUCCESS', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME()), NULL, NULL),
        (46, N'OFFLINE-ed47fb7e232b4b26b50c49fa9fc07ff9', N'RENTAL_FEE', 136, NULL, NULL, N'CASH', N'PT-14-0049', 1340000, N'SUCCESS', DATEADD(SECOND, 1, SYSUTCDATETIME()), DATEADD(SECOND, 1, SYSUTCDATETIME()), NULL, NULL);
    SET IDENTITY_INSERT PaymentTransactions OFF;

    SET IDENTITY_INSERT Invoices ON;
    INSERT INTO Invoices (invoice_id, invoice_number, fee_item_id, penalty_id, vendor_id, amount, issued_at) VALUES
        (4, N'HD-2026-000004', 31, NULL, 5, 1415000, DATEADD(SECOND, -81639, SYSUTCDATETIME())),
        (5, N'HD-2026-000005', 34, NULL, 6, 1415000, DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (6, N'HD-2026-000006', 37, NULL, 7, 1415000, DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (7, N'HD-2026-000007', 40, NULL, 8, 1415000, DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (8, N'HD-2026-000008', 43, NULL, 9, 1415000, DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (9, N'HD-2026-000009', 46, NULL, 10, 1340000, DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (10, N'HD-2026-000010', 49, NULL, 11, 1340000, DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (11, N'HD-2026-000011', 52, NULL, 12, 1340000, DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (12, N'HD-2026-000012', 55, NULL, 13, 1340000, DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (13, N'HD-2026-000013', 58, NULL, 14, 1340000, DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (14, N'HD-2026-000014', 61, NULL, 15, 1640000, DATEADD(SECOND, -71487, SYSUTCDATETIME())),
        (15, N'HD-2026-000015', 64, NULL, 16, 1640000, DATEADD(SECOND, -71475, SYSUTCDATETIME())),
        (16, N'HD-2026-000016', 67, NULL, 17, 1640000, DATEADD(SECOND, -71469, SYSUTCDATETIME())),
        (17, N'HD-2026-000017', 70, NULL, 18, 1640000, DATEADD(SECOND, -71460, SYSUTCDATETIME())),
        (18, N'HD-2026-000018', 73, NULL, 19, 1370000, DATEADD(SECOND, -71455, SYSUTCDATETIME())),
        (19, N'HD-2026-000019', 76, NULL, 20, 1370000, DATEADD(SECOND, -71450, SYSUTCDATETIME())),
        (20, N'HD-2026-000020', 79, NULL, 21, 1370000, DATEADD(SECOND, -71445, SYSUTCDATETIME())),
        (21, N'HD-2026-000021', 82, NULL, 22, 1340000, DATEADD(SECOND, -71441, SYSUTCDATETIME())),
        (22, N'HD-2026-000022', 85, NULL, 23, 1340000, DATEADD(SECOND, -71436, SYSUTCDATETIME())),
        (23, N'HD-2026-000023', 88, NULL, 24, 1340000, DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (24, N'HD-2026-000024', 91, NULL, 25, 1415000, DATEADD(SECOND, -206, SYSUTCDATETIME())),
        (25, N'HD-2026-000025', 94, NULL, 26, 1415000, DATEADD(SECOND, -201, SYSUTCDATETIME())),
        (26, N'HD-2026-000026', 97, NULL, 27, 1415000, DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (27, N'HD-2026-000027', 100, NULL, 28, 1415000, DATEADD(SECOND, -185, SYSUTCDATETIME())),
        (28, N'HD-2026-000028', 103, NULL, 29, 1415000, DATEADD(SECOND, -183, SYSUTCDATETIME())),
        (29, N'HD-2026-000029', 106, NULL, 30, 1415000, DATEADD(SECOND, -181, SYSUTCDATETIME())),
        (30, N'HD-2026-000030', 109, NULL, 31, 1415000, DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (31, N'HD-2026-000031', 112, NULL, 32, 1415000, DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (32, N'HD-2026-000032', 115, NULL, 33, 1415000, DATEADD(SECOND, -90, SYSUTCDATETIME())),
        (33, N'HD-2026-000033', 118, NULL, 34, 1415000, DATEADD(SECOND, -38, SYSUTCDATETIME())),
        (34, N'HD-2026-000034', 121, NULL, 35, 1415000, DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (35, N'HD-2026-000035', 124, NULL, 36, 1340000, DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (36, N'HD-2026-000036', 127, NULL, 37, 1340000, DATEADD(SECOND, -4, SYSUTCDATETIME())),
        (37, N'HD-2026-000037', 130, NULL, 38, 1340000, DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (38, N'HD-2026-000038', 133, NULL, 39, 1340000, DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (39, N'HD-2026-000039', 136, NULL, 40, 1340000, DATEADD(SECOND, 1, SYSUTCDATETIME()));
    SET IDENTITY_INSERT Invoices OFF;

    SET IDENTITY_INSERT Storefronts ON;
    INSERT INTO Storefronts (storefront_id, registration_id, contract_id, storefront_name, description, image_url, availability_status, created_at, updated_at) VALUES
        (3, 11, 14, N'Mì Quảng Cô Hạnh', N'Mì Quảng nấu theo kiểu Quảng Nam, nước nhưn đậm, bánh tráng mè nướng giòn. Gần cổng FPT Complex.', NULL, N'OPEN', DATEADD(SECOND, -81639, SYSUTCDATETIME()), DATEADD(SECOND, -81610, SYSUTCDATETIME())),
        (4, 12, 15, N'Bún chả cá Bà Lựu', N'Bún chả cá Đà Nẵng nước dùng ngọt từ xương cá, chả cá nhà làm.', NULL, N'OPEN', DATEADD(SECOND, -81635, SYSUTCDATETIME()), DATEADD(SECOND, -81609, SYSUTCDATETIME())),
        (5, 13, 16, N'Bánh mì Phố Hội', N'Bánh mì nướng giòn, pa tê nhà làm, bán từ sáng sớm cho sinh viên FPT.', NULL, N'OPEN', DATEADD(SECOND, -81633, SYSUTCDATETIME()), DATEADD(SECOND, -81609, SYSUTCDATETIME())),
        (6, 14, 17, N'Cơm gà Út Ly', N'Cơm gà Hội An cơm vàng nghệ, gà ta xé phay. Có cơm phần cho dân văn phòng FPT Complex.', NULL, N'OPEN', DATEADD(SECOND, -81631, SYSUTCDATETIME()), DATEADD(SECOND, -81608, SYSUTCDATETIME())),
        (7, 15, 18, N'Bánh xèo – Nem lụi Cô Tư', N'Bánh xèo miền Trung đổ khuôn nhỏ, nem lụi nướng sả, nước chấm gan heo.', NULL, N'OPEN', DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81608, SYSUTCDATETIME())),
        (8, 16, 19, N'Bún bò Huế O Thương', N'Bún bò Huế nước dùng sả, mắm ruốc; bánh bèo, bánh nậm Huế. Đối diện cổng Đại học FPT.', NULL, N'OPEN', DATEADD(SECOND, -81627, SYSUTCDATETIME()), DATEADD(SECOND, -81607, SYSUTCDATETIME())),
        (9, 17, 20, N'Ăn vặt Sinh Viên FPT', N'Ốc, bánh tráng trộn, đồ chiên cho sinh viên sau giờ học.', NULL, N'OPEN', DATEADD(SECOND, -81625, SYSUTCDATETIME()), DATEADD(SECOND, -81607, SYSUTCDATETIME())),
        (10, 18, 21, N'Trà sữa – Nước ép Mây', N'Trà sữa, trà trái cây, cà phê muối cho sinh viên. Có đá riêng.', NULL, N'OPEN', DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81607, SYSUTCDATETIME())),
        (11, 19, 22, N'Chè Bé Na', N'Chè Đà Nẵng, tàu hũ nước đường, rau câu dừa mát lạnh.', NULL, N'OPEN', DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81606, SYSUTCDATETIME())),
        (12, 20, 23, N'Xôi & Bánh bao Sáng', N'Xôi, bánh bao, cháo cho bữa sáng nhanh trước giờ học.', NULL, N'OPEN', DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81606, SYSUTCDATETIME())),
        (13, 21, 24, N'Phở Bắc Hải Châu', N'Phở bò nấu kiểu Hà Nội, nước dùng hầm xương 12 tiếng. Ngay đầu chợ Cồn.', NULL, N'OPEN', DATEADD(SECOND, -71486, SYSUTCDATETIME()), DATEADD(SECOND, -71486, SYSUTCDATETIME())),
        (14, 22, 25, N'Bún chả – Nem nướng Hà Thành', N'Bún chả than hoa, nem nướng và nem cua bể đúng vị Hà Nội.', NULL, N'OPEN', DATEADD(SECOND, -71475, SYSUTCDATETIME()), DATEADD(SECOND, -71475, SYSUTCDATETIME())),
        (15, 23, 26, N'Cháo – Bánh canh Trần Phú', N'Cháo và bánh canh nóng buổi chiều, phục vụ khách phố Trần Phú.', NULL, N'OPEN', DATEADD(SECOND, -71468, SYSUTCDATETIME()), DATEADD(SECOND, -71468, SYSUTCDATETIME())),
        (16, 24, 27, N'Cà phê – Nước mía Cô Ba', N'Cà phê phin pha tay, nước mía ép tại chỗ.', NULL, N'OPEN', DATEADD(SECOND, -71460, SYSUTCDATETIME()), DATEADD(SECOND, -71460, SYSUTCDATETIME())),
        (17, 25, 28, N'Đồ nướng Thanh Khê', N'Đồ nướng than hoa buổi tối trên đường Hàm Nghi.', NULL, N'OPEN', DATEADD(SECOND, -71455, SYSUTCDATETIME()), DATEADD(SECOND, -71455, SYSUTCDATETIME())),
        (18, 26, 29, N'Hải sản bình dân Út Hiền', N'Hải sản tươi lấy tại cảng cá Thọ Quang mỗi chiều.', NULL, N'OPEN', DATEADD(SECOND, -71450, SYSUTCDATETIME()), DATEADD(SECOND, -71450, SYSUTCDATETIME())),
        (19, 27, 30, N'Bánh căn – Bánh xèo Mệ Tư', N'Bánh căn khuôn đất, bánh xèo miền Trung, nước chấm mắm nêm.', NULL, N'OPEN', DATEADD(SECOND, -71445, SYSUTCDATETIME()), DATEADD(SECOND, -71445, SYSUTCDATETIME())),
        (20, 28, 31, N'Bánh tráng cuốn thịt heo Bà Mười', N'Đặc sản Đà Nẵng: bánh tráng cuốn thịt heo hai đầu da, mắm nêm pha.', NULL, N'OPEN', DATEADD(SECOND, -71441, SYSUTCDATETIME()), DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (21, 29, 32, N'Cơm bình dân Cẩm Lệ', N'Cơm trưa bình dân cho công nhân và sinh viên, món thay đổi mỗi ngày.', NULL, N'OPEN', DATEADD(SECOND, -71435, SYSUTCDATETIME()), DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (22, 30, 33, N'Kem – Nước dừa Cẩm Lệ', N'Kem bơ, nước dừa xiêm và sinh tố trái cây tươi.', NULL, N'OPEN', DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (23, 31, 34, N'Bún mắm nêm Dì Sáu', N'Bún mắm nêm, bánh tráng cuốn thịt heo kiểu Đà Nẵng.', NULL, N'OPEN', DATEADD(SECOND, -205, SYSUTCDATETIME()), DATEADD(SECOND, -192, SYSUTCDATETIME())),
        (24, 32, 35, N'Phở – Hủ tiếu Sáng Sớm', N'Phở và hủ tiếu bán từ 5 giờ sáng cho dân văn phòng FPT Complex.', NULL, N'OPEN', DATEADD(SECOND, -200, SYSUTCDATETIME()), DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (25, 33, 36, N'Cơm tấm Út Nhỏ', N'Cơm tấm sườn nướng than, chả trứng hấp, mỡ hành.', NULL, N'OPEN', DATEADD(SECOND, -187, SYSUTCDATETIME()), DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (26, 34, 37, N'Bánh mì Sài Gòn Cô Út', N'Bánh mì kẹp nóng, pa tê gan nhà làm.', NULL, N'OPEN', DATEADD(SECOND, -185, SYSUTCDATETIME()), DATEADD(SECOND, -185, SYSUTCDATETIME())),
        (27, 35, 38, N'Ốc – Hải sản Bé Ba', N'Ốc và hải sản nướng buổi tối, nguyên liệu lấy từ chợ Bắc Mỹ An.', NULL, N'OPEN', DATEADD(SECOND, -183, SYSUTCDATETIME()), DATEADD(SECOND, -183, SYSUTCDATETIME())),
        (28, 36, 39, N'Đồ nướng Sân Trường', N'Đồ nướng than hoa giá sinh viên, mở đến khuya.', NULL, N'OPEN', DATEADD(SECOND, -181, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (29, 37, 40, N'Bánh cuốn – Bánh bèo Huế', N'Bánh cuốn tráng tay, bánh bèo, bánh nậm, bánh lọc kiểu Huế.', NULL, N'OPEN', DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (30, 38, 41, N'Cháo – Bánh canh Cô Nguyệt', N'Cháo nóng và bánh canh cho buổi chiều mưa.', NULL, N'OPEN', DATEADD(SECOND, -167, SYSUTCDATETIME()), DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (31, 39, 42, N'Trà chanh – Nước ép Sinh Viên', N'Trà chanh giã tay, nước ép và sinh tố trái cây tươi.', NULL, N'OPEN', DATEADD(SECOND, -90, SYSUTCDATETIME()), DATEADD(SECOND, -90, SYSUTCDATETIME())),
        (32, 40, 43, N'Cà phê muối Góc Phố', N'Cà phê muối kiểu Huế, bạc xỉu, bánh flan.', NULL, N'OPEN', DATEADD(SECOND, -38, SYSUTCDATETIME()), DATEADD(SECOND, -38, SYSUTCDATETIME())),
        (33, 41, 44, N'Chè – Kem bơ Thu Hà', N'Chè, kem bơ và tàu hũ cho buổi tối mát.', NULL, N'OPEN', DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (34, 42, 45, N'Cơm nhà Mẹ Nấu', N'Cơm trưa như cơm nhà cho sinh viên Đại học FPT, món đổi mỗi ngày.', NULL, N'OPEN', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (35, 43, 46, N'Bún chả Hà Nội Sinh Viên', N'Bún chả than hoa, nem cua bể, giá sinh viên.', NULL, N'OPEN', DATEADD(SECOND, -4, SYSUTCDATETIME()), DATEADD(SECOND, -4, SYSUTCDATETIME())),
        (36, 44, 47, N'Xôi gà – Bánh bao Cô Mai', N'Xôi nóng và bánh bao hấp cho bữa sáng trước giờ học.', NULL, N'OPEN', DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (37, 45, 48, N'Ăn vặt Cổng Trường', N'Bánh tráng trộn, bánh tráng nướng, bánh khọt cho giờ tan học.', NULL, N'OPEN', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (38, 46, 49, N'Mì Quảng – Bún bò Ôn Thi', N'Mì Quảng, bún bò Huế phục vụ sinh viên ôn thi đến tối muộn.', NULL, N'OPEN', DATEADD(SECOND, 1, SYSUTCDATETIME()), DATEADD(SECOND, 1, SYSUTCDATETIME()));
    SET IDENTITY_INSERT Storefronts OFF;

    SET IDENTITY_INSERT StorefrontBusinessHours ON;
    INSERT INTO StorefrontBusinessHours (hour_id, storefront_id, day_of_week, opens_at, closes_at) VALUES
        (85, 3, 1, '06:00:00', '13:30:00'),
        (86, 3, 2, '06:00:00', '13:30:00'),
        (87, 3, 3, '06:00:00', '13:30:00'),
        (88, 3, 4, '06:00:00', '13:30:00'),
        (89, 3, 5, '06:00:00', '13:30:00'),
        (90, 3, 6, '06:00:00', '13:30:00'),
        (91, 3, 7, '06:00:00', '13:30:00'),
        (92, 4, 1, '06:00:00', '14:00:00'),
        (93, 4, 2, '06:00:00', '14:00:00'),
        (94, 4, 3, '06:00:00', '14:00:00'),
        (95, 4, 4, '06:00:00', '14:00:00'),
        (96, 4, 5, '06:00:00', '14:00:00'),
        (97, 4, 6, '06:00:00', '14:00:00'),
        (98, 4, 7, '06:00:00', '14:00:00'),
        (99, 5, 1, '05:30:00', '10:30:00'),
        (100, 5, 2, '05:30:00', '10:30:00'),
        (101, 5, 3, '05:30:00', '10:30:00'),
        (102, 5, 4, '05:30:00', '10:30:00'),
        (103, 5, 5, '05:30:00', '10:30:00'),
        (104, 5, 6, '05:30:00', '10:30:00'),
        (105, 5, 7, '05:30:00', '10:30:00'),
        (106, 6, 1, '10:00:00', '20:30:00'),
        (107, 6, 2, '10:00:00', '20:30:00'),
        (108, 6, 3, '10:00:00', '20:30:00'),
        (109, 6, 4, '10:00:00', '20:30:00'),
        (110, 6, 5, '10:00:00', '20:30:00'),
        (111, 6, 6, '10:00:00', '20:30:00'),
        (112, 6, 7, '10:00:00', '20:30:00'),
        (113, 7, 1, '15:00:00', '21:30:00'),
        (114, 7, 2, '15:00:00', '21:30:00'),
        (115, 7, 3, '15:00:00', '21:30:00'),
        (116, 7, 4, '15:00:00', '21:30:00'),
        (117, 7, 5, '15:00:00', '21:30:00'),
        (118, 7, 6, '15:00:00', '21:30:00'),
        (119, 7, 7, '15:00:00', '21:30:00'),
        (120, 8, 1, '06:00:00', '13:00:00'),
        (121, 8, 2, '06:00:00', '13:00:00'),
        (122, 8, 3, '06:00:00', '13:00:00'),
        (123, 8, 4, '06:00:00', '13:00:00'),
        (124, 8, 5, '06:00:00', '13:00:00'),
        (125, 8, 6, '06:00:00', '13:00:00'),
        (126, 8, 7, '06:00:00', '13:00:00'),
        (127, 9, 1, '14:00:00', '22:00:00'),
        (128, 9, 2, '14:00:00', '22:00:00'),
        (129, 9, 3, '14:00:00', '22:00:00'),
        (130, 9, 4, '14:00:00', '22:00:00'),
        (131, 9, 5, '14:00:00', '22:00:00'),
        (132, 9, 6, '14:00:00', '22:00:00'),
        (133, 9, 7, '14:00:00', '22:00:00'),
        (134, 10, 1, '07:00:00', '22:30:00'),
        (135, 10, 2, '07:00:00', '22:30:00'),
        (136, 10, 3, '07:00:00', '22:30:00'),
        (137, 10, 4, '07:00:00', '22:30:00'),
        (138, 10, 5, '07:00:00', '22:30:00'),
        (139, 10, 6, '07:00:00', '22:30:00'),
        (140, 10, 7, '07:00:00', '22:30:00'),
        (141, 11, 1, '13:00:00', '22:00:00'),
        (142, 11, 2, '13:00:00', '22:00:00'),
        (143, 11, 3, '13:00:00', '22:00:00'),
        (144, 11, 4, '13:00:00', '22:00:00'),
        (145, 11, 5, '13:00:00', '22:00:00'),
        (146, 11, 6, '13:00:00', '22:00:00'),
        (147, 11, 7, '13:00:00', '22:00:00'),
        (148, 12, 1, '05:30:00', '10:00:00'),
        (149, 12, 2, '05:30:00', '10:00:00'),
        (150, 12, 3, '05:30:00', '10:00:00'),
        (151, 12, 4, '05:30:00', '10:00:00'),
        (152, 12, 5, '05:30:00', '10:00:00'),
        (153, 12, 6, '05:30:00', '10:00:00'),
        (154, 12, 7, '05:30:00', '10:00:00'),
        (155, 13, 1, '06:00:00', '11:00:00'),
        (156, 13, 2, '06:00:00', '11:00:00'),
        (157, 13, 3, '06:00:00', '11:00:00'),
        (158, 13, 4, '06:00:00', '11:00:00'),
        (159, 13, 5, '06:00:00', '11:00:00'),
        (160, 13, 6, '06:00:00', '11:00:00'),
        (161, 13, 7, '06:00:00', '11:00:00'),
        (162, 14, 1, '10:00:00', '20:00:00'),
        (163, 14, 2, '10:00:00', '20:00:00'),
        (164, 14, 3, '10:00:00', '20:00:00'),
        (165, 14, 4, '10:00:00', '20:00:00'),
        (166, 14, 5, '10:00:00', '20:00:00'),
        (167, 14, 6, '10:00:00', '20:00:00'),
        (168, 14, 7, '10:00:00', '20:00:00'),
        (169, 15, 1, '15:00:00', '22:00:00'),
        (170, 15, 2, '15:00:00', '22:00:00'),
        (171, 15, 3, '15:00:00', '22:00:00'),
        (172, 15, 4, '15:00:00', '22:00:00'),
        (173, 15, 5, '15:00:00', '22:00:00'),
        (174, 15, 6, '15:00:00', '22:00:00'),
        (175, 15, 7, '15:00:00', '22:00:00'),
        (176, 16, 1, '05:30:00', '21:00:00'),
        (177, 16, 2, '05:30:00', '21:00:00'),
        (178, 16, 3, '05:30:00', '21:00:00'),
        (179, 16, 4, '05:30:00', '21:00:00'),
        (180, 16, 5, '05:30:00', '21:00:00'),
        (181, 16, 6, '05:30:00', '21:00:00'),
        (182, 16, 7, '05:30:00', '21:00:00'),
        (183, 17, 1, '16:00:00', '22:30:00'),
        (184, 17, 2, '16:00:00', '22:30:00'),
        (185, 17, 3, '16:00:00', '22:30:00'),
        (186, 17, 4, '16:00:00', '22:30:00'),
        (187, 17, 5, '16:00:00', '22:30:00'),
        (188, 17, 6, '16:00:00', '22:30:00'),
        (189, 17, 7, '16:00:00', '22:30:00'),
        (190, 18, 1, '15:00:00', '22:00:00'),
        (191, 18, 2, '15:00:00', '22:00:00'),
        (192, 18, 3, '15:00:00', '22:00:00'),
        (193, 18, 4, '15:00:00', '22:00:00'),
        (194, 18, 5, '15:00:00', '22:00:00'),
        (195, 18, 6, '15:00:00', '22:00:00'),
        (196, 18, 7, '15:00:00', '22:00:00'),
        (197, 19, 1, '15:30:00', '21:30:00'),
        (198, 19, 2, '15:30:00', '21:30:00'),
        (199, 19, 3, '15:30:00', '21:30:00'),
        (200, 19, 4, '15:30:00', '21:30:00'),
        (201, 19, 5, '15:30:00', '21:30:00'),
        (202, 19, 6, '15:30:00', '21:30:00'),
        (203, 19, 7, '15:30:00', '21:30:00'),
        (204, 20, 1, '10:00:00', '21:00:00'),
        (205, 20, 2, '10:00:00', '21:00:00'),
        (206, 20, 3, '10:00:00', '21:00:00'),
        (207, 20, 4, '10:00:00', '21:00:00'),
        (208, 20, 5, '10:00:00', '21:00:00'),
        (209, 20, 6, '10:00:00', '21:00:00'),
        (210, 20, 7, '10:00:00', '21:00:00'),
        (211, 21, 1, '10:00:00', '14:00:00'),
        (212, 21, 2, '10:00:00', '14:00:00'),
        (213, 21, 3, '10:00:00', '14:00:00'),
        (214, 21, 4, '10:00:00', '14:00:00'),
        (215, 21, 5, '10:00:00', '14:00:00'),
        (216, 21, 6, '10:00:00', '14:00:00'),
        (217, 21, 7, '10:00:00', '14:00:00'),
        (218, 22, 1, '09:00:00', '22:00:00'),
        (219, 22, 2, '09:00:00', '22:00:00'),
        (220, 22, 3, '09:00:00', '22:00:00'),
        (221, 22, 4, '09:00:00', '22:00:00'),
        (222, 22, 5, '09:00:00', '22:00:00'),
        (223, 22, 6, '09:00:00', '22:00:00'),
        (224, 22, 7, '09:00:00', '22:00:00'),
        (232, 23, 1, '09:30:00', '20:30:00'),
        (233, 23, 2, '09:30:00', '20:30:00'),
        (234, 23, 3, '09:30:00', '20:30:00'),
        (235, 23, 4, '09:30:00', '20:30:00'),
        (236, 23, 5, '09:30:00', '20:30:00'),
        (237, 23, 6, '09:30:00', '20:30:00'),
        (238, 23, 7, '09:30:00', '20:30:00'),
        (239, 24, 1, '05:30:00', '10:30:00'),
        (240, 24, 2, '05:30:00', '10:30:00'),
        (241, 24, 3, '05:30:00', '10:30:00'),
        (242, 24, 4, '05:30:00', '10:30:00'),
        (243, 24, 5, '05:30:00', '10:30:00'),
        (244, 24, 6, '05:30:00', '10:30:00'),
        (245, 24, 7, '05:30:00', '10:30:00'),
        (246, 25, 1, '06:00:00', '14:00:00'),
        (247, 25, 2, '06:00:00', '14:00:00'),
        (248, 25, 3, '06:00:00', '14:00:00'),
        (249, 25, 4, '06:00:00', '14:00:00'),
        (250, 25, 5, '06:00:00', '14:00:00'),
        (251, 25, 6, '06:00:00', '14:00:00'),
        (252, 25, 7, '06:00:00', '14:00:00'),
        (253, 26, 1, '05:30:00', '11:00:00'),
        (254, 26, 2, '05:30:00', '11:00:00'),
        (255, 26, 3, '05:30:00', '11:00:00'),
        (256, 26, 4, '05:30:00', '11:00:00'),
        (257, 26, 5, '05:30:00', '11:00:00'),
        (258, 26, 6, '05:30:00', '11:00:00'),
        (259, 26, 7, '05:30:00', '11:00:00'),
        (260, 27, 1, '16:00:00', '22:00:00'),
        (261, 27, 2, '16:00:00', '22:00:00'),
        (262, 27, 3, '16:00:00', '22:00:00'),
        (263, 27, 4, '16:00:00', '22:00:00'),
        (264, 27, 5, '16:00:00', '22:00:00'),
        (265, 27, 6, '16:00:00', '22:00:00'),
        (266, 27, 7, '16:00:00', '22:00:00'),
        (267, 28, 1, '16:30:00', '22:00:00'),
        (268, 28, 2, '16:30:00', '22:00:00'),
        (269, 28, 3, '16:30:00', '22:00:00'),
        (270, 28, 4, '16:30:00', '22:00:00'),
        (271, 28, 5, '16:30:00', '22:00:00'),
        (272, 28, 6, '16:30:00', '22:00:00'),
        (273, 28, 7, '16:30:00', '22:00:00'),
        (274, 29, 1, '06:00:00', '13:00:00'),
        (275, 29, 2, '06:00:00', '13:00:00'),
        (276, 29, 3, '06:00:00', '13:00:00'),
        (277, 29, 4, '06:00:00', '13:00:00'),
        (278, 29, 5, '06:00:00', '13:00:00'),
        (279, 29, 6, '06:00:00', '13:00:00'),
        (280, 29, 7, '06:00:00', '13:00:00'),
        (281, 30, 1, '14:30:00', '21:30:00'),
        (282, 30, 2, '14:30:00', '21:30:00'),
        (283, 30, 3, '14:30:00', '21:30:00'),
        (284, 30, 4, '14:30:00', '21:30:00'),
        (285, 30, 5, '14:30:00', '21:30:00'),
        (286, 30, 6, '14:30:00', '21:30:00'),
        (287, 30, 7, '14:30:00', '21:30:00'),
        (288, 31, 1, '08:00:00', '22:00:00'),
        (289, 31, 2, '08:00:00', '22:00:00'),
        (290, 31, 3, '08:00:00', '22:00:00'),
        (291, 31, 4, '08:00:00', '22:00:00'),
        (292, 31, 5, '08:00:00', '22:00:00'),
        (293, 31, 6, '08:00:00', '22:00:00'),
        (294, 31, 7, '08:00:00', '22:00:00'),
        (295, 32, 1, '06:00:00', '22:00:00'),
        (296, 32, 2, '06:00:00', '22:00:00'),
        (297, 32, 3, '06:00:00', '22:00:00'),
        (298, 32, 4, '06:00:00', '22:00:00'),
        (299, 32, 5, '06:00:00', '22:00:00'),
        (300, 32, 6, '06:00:00', '22:00:00'),
        (301, 32, 7, '06:00:00', '22:00:00'),
        (302, 33, 1, '13:00:00', '22:00:00'),
        (303, 33, 2, '13:00:00', '22:00:00'),
        (304, 33, 3, '13:00:00', '22:00:00'),
        (305, 33, 4, '13:00:00', '22:00:00'),
        (306, 33, 5, '13:00:00', '22:00:00'),
        (307, 33, 6, '13:00:00', '22:00:00'),
        (308, 33, 7, '13:00:00', '22:00:00'),
        (309, 34, 1, '10:00:00', '13:30:00'),
        (310, 34, 2, '10:00:00', '13:30:00'),
        (311, 34, 3, '10:00:00', '13:30:00'),
        (312, 34, 4, '10:00:00', '13:30:00'),
        (313, 34, 5, '10:00:00', '13:30:00'),
        (314, 34, 6, '10:00:00', '13:30:00'),
        (315, 34, 7, '10:00:00', '13:30:00'),
        (316, 35, 1, '10:00:00', '20:00:00'),
        (317, 35, 2, '10:00:00', '20:00:00'),
        (318, 35, 3, '10:00:00', '20:00:00'),
        (319, 35, 4, '10:00:00', '20:00:00'),
        (320, 35, 5, '10:00:00', '20:00:00'),
        (321, 35, 6, '10:00:00', '20:00:00'),
        (322, 35, 7, '10:00:00', '20:00:00'),
        (323, 36, 1, '05:30:00', '10:00:00'),
        (324, 36, 2, '05:30:00', '10:00:00'),
        (325, 36, 3, '05:30:00', '10:00:00'),
        (326, 36, 4, '05:30:00', '10:00:00'),
        (327, 36, 5, '05:30:00', '10:00:00'),
        (328, 36, 6, '05:30:00', '10:00:00'),
        (329, 36, 7, '05:30:00', '10:00:00'),
        (330, 37, 1, '14:00:00', '21:30:00'),
        (331, 37, 2, '14:00:00', '21:30:00'),
        (332, 37, 3, '14:00:00', '21:30:00'),
        (333, 37, 4, '14:00:00', '21:30:00'),
        (334, 37, 5, '14:00:00', '21:30:00'),
        (335, 37, 6, '14:00:00', '21:30:00'),
        (336, 37, 7, '14:00:00', '21:30:00'),
        (337, 38, 1, '06:00:00', '21:00:00'),
        (338, 38, 2, '06:00:00', '21:00:00'),
        (339, 38, 3, '06:00:00', '21:00:00'),
        (340, 38, 4, '06:00:00', '21:00:00'),
        (341, 38, 5, '06:00:00', '21:00:00'),
        (342, 38, 6, '06:00:00', '21:00:00'),
        (343, 38, 7, '06:00:00', '21:00:00');
    SET IDENTITY_INSERT StorefrontBusinessHours OFF;

    SET IDENTITY_INSERT MenuItems ON;
    INSERT INTO MenuItems (menu_item_id, storefront_id, category_id, item_name, item_name_en, description, image_url, unit_price, price_unit, availability_status, created_at, updated_at) VALUES
        (13, 3, 1, N'Mì Quảng gà', NULL, N'Gà ta xé, trứng cút, đậu phộng rang, bánh tráng mè.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81639, SYSUTCDATETIME()), DATEADD(SECOND, -81639, SYSUTCDATETIME())),
        (14, 3, 1, N'Mì Quảng tôm thịt', NULL, N'Tôm đất, thịt ba chỉ, nước nhưn nghệ.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81638, SYSUTCDATETIME()), DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (15, 3, 1, N'Mì Quảng ếch', NULL, N'Ếch đồng xào sả ớt, rau sống Trà Quế.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81638, SYSUTCDATETIME()), DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (16, 3, 1, N'Mì Quảng cá lóc', NULL, N'Cá lóc đồng chiên, nước nhưn nghệ.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81638, SYSUTCDATETIME()), DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (17, 3, 5, N'Bánh tráng mè nướng', NULL, N'Bánh tráng mè Quảng Nam nướng than.', NULL, 5000, N'cái', N'AVAILABLE', DATEADD(SECOND, -81638, SYSUTCDATETIME()), DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (18, 4, 2, N'Bún chả cá', NULL, N'Chả cá chiên, chả hấp, bí đỏ, nước dùng cá.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81635, SYSUTCDATETIME()), DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (19, 4, 2, N'Bún cá ngừ', NULL, N'Cá ngừ đại dương kho nghệ.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81635, SYSUTCDATETIME()), DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (20, 4, 2, N'Bún sứa', NULL, N'Sứa Nha Trang, chả cá, nước dùng thanh.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81635, SYSUTCDATETIME()), DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (21, 4, 1, N'Bánh canh chả cá', NULL, N'Sợi bánh canh bột gạo, chả cá.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81635, SYSUTCDATETIME()), DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (22, 4, 7, N'Chả cá chiên', NULL, N'Chả cá thu chiên giòn, chấm tương ớt.', NULL, 20000, N'phần', N'AVAILABLE', DATEADD(SECOND, -81635, SYSUTCDATETIME()), DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (23, 5, 3, N'Bánh mì thịt nguội', NULL, N'Thịt nguội, pa tê, đồ chua, rau thơm.', NULL, 20000, N'ổ', N'AVAILABLE', DATEADD(SECOND, -81633, SYSUTCDATETIME()), DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (24, 5, 3, N'Bánh mì chả cá', NULL, N'Chả cá Đà Nẵng, hành phi, ớt.', NULL, 20000, N'ổ', N'AVAILABLE', DATEADD(SECOND, -81633, SYSUTCDATETIME()), DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (25, 5, 3, N'Bánh mì ốp la', NULL, N'Hai trứng ốp la, xì dầu, dưa leo.', NULL, 18000, N'ổ', N'AVAILABLE', DATEADD(SECOND, -81633, SYSUTCDATETIME()), DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (26, 5, 3, N'Bánh mì heo quay', NULL, N'Heo quay da giòn, sốt nhà làm.', NULL, 25000, N'ổ', N'AVAILABLE', DATEADD(SECOND, -81633, SYSUTCDATETIME()), DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (27, 5, 3, N'Bánh mì xíu mại', NULL, N'Xíu mại sốt cà, chấm bánh mì.', NULL, 22000, N'ổ', N'AVAILABLE', DATEADD(SECOND, -81633, SYSUTCDATETIME()), DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (28, 6, 2, N'Cơm gà xé', NULL, N'Gà ta xé phay, cơm nghệ, hành tây trộn.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -81631, SYSUTCDATETIME()), DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (29, 6, 2, N'Cơm gà quay', NULL, N'Đùi gà quay mật ong.', NULL, 40000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -81631, SYSUTCDATETIME()), DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (30, 6, 2, N'Cơm sườn nướng', NULL, N'Sườn cốt lết nướng than.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -81631, SYSUTCDATETIME()), DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (31, 6, 2, N'Cơm tấm bì chả', NULL, N'Sườn, bì, chả trứng, mỡ hành.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -81631, SYSUTCDATETIME()), DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (32, 6, 1, N'Canh rau ngót', NULL, N'Canh rau ngót nấu tôm khô.', NULL, 10000, N'chén', N'AVAILABLE', DATEADD(SECOND, -81631, SYSUTCDATETIME()), DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (33, 7, 5, N'Bánh xèo tôm thịt', NULL, N'5 cái bánh xèo nhỏ, rau sống, bánh tráng.', NULL, 30000, N'phần', N'AVAILABLE', DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (34, 7, 5, N'Nem lụi', NULL, N'5 xiên nem lụi nướng sả.', NULL, 30000, N'phần', N'AVAILABLE', DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (35, 7, 5, N'Bánh khọt', NULL, N'Bánh khọt tôm, nước cốt dừa.', NULL, 30000, N'phần', N'AVAILABLE', DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (36, 7, 5, N'Ram cuốn cải', NULL, N'Ram chiên cuốn cải bẹ xanh.', NULL, 25000, N'phần', N'AVAILABLE', DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (37, 7, 5, N'Gỏi cuốn', NULL, N'3 cuốn tôm thịt, tương đậu.', NULL, 25000, N'phần', N'AVAILABLE', DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (38, 8, 1, N'Bún bò giò heo', NULL, N'Giò heo, chả cua, huyết.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81627, SYSUTCDATETIME()), DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (39, 8, 1, N'Bún bò tái', NULL, N'Thịt bò tái chín.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81627, SYSUTCDATETIME()), DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (40, 8, 1, N'Bún riêu cua', NULL, N'Riêu cua đồng, đậu hũ chiên.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81627, SYSUTCDATETIME()), DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (41, 8, 1, N'Bánh canh Nam Phổ', NULL, N'Bánh canh bột gạo, tôm thịt.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -81627, SYSUTCDATETIME()), DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (42, 8, 5, N'Bánh bèo chén', NULL, N'10 chén bánh bèo tôm chấy.', NULL, 25000, N'phần', N'AVAILABLE', DATEADD(SECOND, -81627, SYSUTCDATETIME()), DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (43, 9, 7, N'Ốc hút xào sả', NULL, N'Ốc hút xào sả ớt.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -81625, SYSUTCDATETIME()), DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (44, 9, 7, N'Ốc móng tay xào bơ', NULL, N'Ốc móng tay xào bơ tỏi.', NULL, 45000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -81625, SYSUTCDATETIME()), DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (45, 9, 5, N'Bánh tráng trộn', NULL, N'Bánh tráng, xoài, khô bò, trứng cút.', NULL, 20000, N'bịch', N'AVAILABLE', DATEADD(SECOND, -81625, SYSUTCDATETIME()), DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (46, 9, 5, N'Bánh tráng nướng', NULL, N'Bánh tráng nướng trứng, hành, xúc xích.', NULL, 15000, N'cái', N'AVAILABLE', DATEADD(SECOND, -81625, SYSUTCDATETIME()), DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (47, 9, 5, N'Khoai tây chiên lắc phô mai', NULL, N'Khoai tây chiên, bột phô mai.', NULL, 20000, N'phần', N'AVAILABLE', DATEADD(SECOND, -81625, SYSUTCDATETIME()), DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (48, 10, 4, N'Trà sữa trân châu', NULL, N'Trà đen, sữa, trân châu đường đen.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (49, 10, 4, N'Trà đào cam sả', NULL, N'Trà đào, cam vàng, sả.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (50, 10, 4, N'Nước ép cam', NULL, N'Cam vắt nguyên chất.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (51, 10, 4, N'Sinh tố bơ', NULL, N'Bơ sáp, sữa đặc.', NULL, 30000, N'ly', N'AVAILABLE', DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (52, 10, 4, N'Cà phê muối', NULL, N'Cà phê phin, kem muối.', NULL, 22000, N'ly', N'AVAILABLE', DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (53, 11, 6, N'Chè thập cẩm', NULL, N'Đậu, thạch, nước cốt dừa.', NULL, 18000, N'ly', N'AVAILABLE', DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (54, 11, 6, N'Chè bưởi', NULL, N'Cùi bưởi, đậu xanh, nước cốt dừa.', NULL, 18000, N'ly', N'AVAILABLE', DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (55, 11, 6, N'Tàu hũ nước đường', NULL, N'Tàu hũ non, nước đường gừng.', NULL, 12000, N'chén', N'AVAILABLE', DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (56, 11, 6, N'Chè khúc bạch', NULL, N'Khúc bạch sữa, nhãn, hạnh nhân.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (57, 11, 6, N'Rau câu dừa', NULL, N'Rau câu trong trái dừa.', NULL, 15000, N'cái', N'AVAILABLE', DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (58, 12, 3, N'Xôi gà', NULL, N'Xôi nếp, gà xé, hành phi.', NULL, 25000, N'gói', N'AVAILABLE', DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (59, 12, 3, N'Xôi xéo', NULL, N'Xôi nghệ, đậu xanh, hành phi.', NULL, 15000, N'gói', N'AVAILABLE', DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (60, 12, 3, N'Xôi mặn', NULL, N'Lạp xưởng, chà bông, trứng cút.', NULL, 20000, N'gói', N'AVAILABLE', DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (61, 12, 3, N'Bánh bao nhân thịt', NULL, N'Nhân thịt, trứng cút, lạp xưởng.', NULL, 15000, N'cái', N'AVAILABLE', DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (62, 12, 3, N'Bánh giò', NULL, N'Bánh giò nhân thịt mộc nhĩ.', NULL, 15000, N'cái', N'AVAILABLE', DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (63, 13, 2, N'Phở bò tái', NULL, N'Bò tái thăn, hành lá, quẩy.', NULL, 45000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71485, SYSUTCDATETIME()), DATEADD(SECOND, -71485, SYSUTCDATETIME())),
        (64, 13, 2, N'Phở bò chín', NULL, N'Nạm, gầu chín mềm.', NULL, 45000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71485, SYSUTCDATETIME()), DATEADD(SECOND, -71485, SYSUTCDATETIME())),
        (65, 13, 2, N'Phở gà', NULL, N'Gà ta luộc xé, lá chanh.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71485, SYSUTCDATETIME()), DATEADD(SECOND, -71485, SYSUTCDATETIME())),
        (66, 13, 1, N'Hủ tiếu Nam Vang', NULL, N'Tôm, gan, thịt bằm, trứng cút.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71484, SYSUTCDATETIME()), DATEADD(SECOND, -71484, SYSUTCDATETIME())),
        (67, 13, 5, N'Quẩy giòn', NULL, N'Quẩy chiên giòn chấm phở.', NULL, 5000, N'cái', N'AVAILABLE', DATEADD(SECOND, -71484, SYSUTCDATETIME()), DATEADD(SECOND, -71484, SYSUTCDATETIME())),
        (68, 14, 2, N'Bún chả Hà Nội', NULL, N'Chả miếng, chả viên nướng than hoa, nước chấm chua ngọt.', NULL, 40000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71475, SYSUTCDATETIME()), DATEADD(SECOND, -71475, SYSUTCDATETIME())),
        (69, 14, 5, N'Nem nướng', NULL, N'Nem nướng cuốn bánh tráng, rau sống.', NULL, 35000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71474, SYSUTCDATETIME()), DATEADD(SECOND, -71474, SYSUTCDATETIME())),
        (70, 14, 7, N'Nem cua bể', NULL, N'Nem vuông nhân cua biển chiên giòn.', NULL, 45000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71474, SYSUTCDATETIME()), DATEADD(SECOND, -71474, SYSUTCDATETIME())),
        (71, 14, 2, N'Bún thịt nướng', NULL, N'Thịt heo nướng sả, đậu phộng, mỡ hành.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71474, SYSUTCDATETIME()), DATEADD(SECOND, -71474, SYSUTCDATETIME())),
        (72, 14, 5, N'Chả giò', NULL, N'Chả giò nhân thịt, miến, mộc nhĩ.', NULL, 30000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71473, SYSUTCDATETIME()), DATEADD(SECOND, -71473, SYSUTCDATETIME())),
        (73, 15, 1, N'Cháo lòng', NULL, N'Lòng heo, dồi, huyết, quẩy.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71467, SYSUTCDATETIME()), DATEADD(SECOND, -71467, SYSUTCDATETIME())),
        (74, 15, 1, N'Cháo gà', NULL, N'Gà xé, gừng, hành phi.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71466, SYSUTCDATETIME()), DATEADD(SECOND, -71466, SYSUTCDATETIME())),
        (75, 15, 1, N'Bánh canh cua', NULL, N'Thịt cua, chả cua, nước dùng sệt.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71466, SYSUTCDATETIME()), DATEADD(SECOND, -71466, SYSUTCDATETIME())),
        (76, 15, 5, N'Bánh bột lọc', NULL, N'Bánh bột lọc nhân tôm thịt gói lá chuối.', NULL, 25000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71465, SYSUTCDATETIME()), DATEADD(SECOND, -71465, SYSUTCDATETIME())),
        (77, 15, 5, N'Bánh nậm', NULL, N'Bánh nậm Huế nhân tôm chấy.', NULL, 25000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71465, SYSUTCDATETIME()), DATEADD(SECOND, -71465, SYSUTCDATETIME())),
        (78, 16, 4, N'Cà phê sữa đá', NULL, N'Cà phê phin Robusta, sữa đặc.', NULL, 18000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71460, SYSUTCDATETIME()), DATEADD(SECOND, -71460, SYSUTCDATETIME())),
        (79, 16, 4, N'Cà phê đen đá', NULL, N'Cà phê phin đậm, đá viên.', NULL, 15000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71460, SYSUTCDATETIME()), DATEADD(SECOND, -71460, SYSUTCDATETIME())),
        (80, 16, 4, N'Nước mía', NULL, N'Mía ép với tắc.', NULL, 12000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71460, SYSUTCDATETIME()), DATEADD(SECOND, -71460, SYSUTCDATETIME())),
        (81, 16, 4, N'Trà tắc', NULL, N'Trà xanh, tắc, mật ong.', NULL, 10000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71459, SYSUTCDATETIME()), DATEADD(SECOND, -71459, SYSUTCDATETIME())),
        (82, 16, 4, N'Bạc xỉu', NULL, N'Sữa tươi, sữa đặc, chút cà phê.', NULL, 20000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71459, SYSUTCDATETIME()), DATEADD(SECOND, -71459, SYSUTCDATETIME())),
        (83, 17, 5, N'Thịt xiên nướng', NULL, N'Thịt heo ướp sả nướng than.', NULL, 10000, N'xiên', N'AVAILABLE', DATEADD(SECOND, -71455, SYSUTCDATETIME()), DATEADD(SECOND, -71455, SYSUTCDATETIME())),
        (84, 17, 5, N'Bò lá lốt', NULL, N'Bò cuốn lá lốt nướng, mỡ hành.', NULL, 40000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71455, SYSUTCDATETIME()), DATEADD(SECOND, -71455, SYSUTCDATETIME())),
        (85, 17, 5, N'Gà nướng muối ớt', NULL, N'Gà ta nướng muối ớt.', NULL, 90000, N'nửa con', N'AVAILABLE', DATEADD(SECOND, -71454, SYSUTCDATETIME()), DATEADD(SECOND, -71454, SYSUTCDATETIME())),
        (86, 17, 7, N'Mực nướng', NULL, N'Mực lá nướng, chấm tương ớt.', NULL, 80000, N'con', N'AVAILABLE', DATEADD(SECOND, -71454, SYSUTCDATETIME()), DATEADD(SECOND, -71454, SYSUTCDATETIME())),
        (87, 17, 5, N'Bắp nướng mỡ hành', NULL, N'Bắp nếp nướng phết mỡ hành.', NULL, 15000, N'trái', N'AVAILABLE', DATEADD(SECOND, -71454, SYSUTCDATETIME()), DATEADD(SECOND, -71454, SYSUTCDATETIME())),
        (88, 18, 7, N'Ốc len xào dừa', NULL, N'Ốc len xào nước cốt dừa, rau răm.', NULL, 50000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -71450, SYSUTCDATETIME()), DATEADD(SECOND, -71450, SYSUTCDATETIME())),
        (89, 18, 7, N'Nghêu hấp sả', NULL, N'Nghêu hấp sả ớt, chanh.', NULL, 50000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -71450, SYSUTCDATETIME()), DATEADD(SECOND, -71450, SYSUTCDATETIME())),
        (90, 18, 7, N'Ghẹ hấp', NULL, N'Ghẹ xanh hấp bia, muối tiêu chanh.', NULL, 280000, N'kg', N'AVAILABLE', DATEADD(SECOND, -71449, SYSUTCDATETIME()), DATEADD(SECOND, -71449, SYSUTCDATETIME())),
        (91, 18, 7, N'Sò điệp nướng mỡ hành', NULL, N'Sò điệp nướng, đậu phộng, mỡ hành.', NULL, 60000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -71449, SYSUTCDATETIME()), DATEADD(SECOND, -71449, SYSUTCDATETIME())),
        (92, 18, 7, N'Cháo hàu', NULL, N'Hàu sữa, gừng, tiêu.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71449, SYSUTCDATETIME()), DATEADD(SECOND, -71449, SYSUTCDATETIME())),
        (93, 19, 5, N'Bánh căn trứng', NULL, N'10 cái bánh căn trứng cút, chấm nước mắm.', NULL, 25000, N'đĩa', N'AVAILABLE', DATEADD(SECOND, -71445, SYSUTCDATETIME()), DATEADD(SECOND, -71445, SYSUTCDATETIME())),
        (94, 19, 5, N'Bánh căn tôm mực', NULL, N'Bánh căn nhân tôm, mực.', NULL, 35000, N'đĩa', N'AVAILABLE', DATEADD(SECOND, -71445, SYSUTCDATETIME()), DATEADD(SECOND, -71445, SYSUTCDATETIME())),
        (95, 19, 5, N'Bánh xèo miền Trung', NULL, N'Bánh xèo nhỏ giòn, tôm thịt, giá.', NULL, 30000, N'đĩa', N'AVAILABLE', DATEADD(SECOND, -71444, SYSUTCDATETIME()), DATEADD(SECOND, -71444, SYSUTCDATETIME())),
        (96, 19, 6, N'Bánh flan', NULL, N'Bánh flan caramel, cà phê.', NULL, 10000, N'cái', N'AVAILABLE', DATEADD(SECOND, -71444, SYSUTCDATETIME()), DATEADD(SECOND, -71444, SYSUTCDATETIME())),
        (97, 19, 6, N'Sữa chua nếp cẩm', NULL, N'Sữa chua nhà làm, nếp cẩm.', NULL, 15000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71444, SYSUTCDATETIME()), DATEADD(SECOND, -71444, SYSUTCDATETIME())),
        (98, 20, 5, N'Bánh tráng cuốn thịt heo', NULL, N'Thịt heo hai đầu da, rau rừng, mắm nêm.', NULL, 60000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71440, SYSUTCDATETIME()), DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (99, 20, 2, N'Bún mắm nêm', NULL, N'Thịt heo luộc, chả, mắm nêm.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71440, SYSUTCDATETIME()), DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (100, 20, 5, N'Bê thui', NULL, N'Bê thui Cầu Mống chấm mắm cái.', NULL, 80000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71440, SYSUTCDATETIME()), DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (101, 20, 5, N'Bánh ướt thịt nướng', NULL, N'Bánh ướt cuốn thịt nướng, rau.', NULL, 35000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71440, SYSUTCDATETIME()), DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (102, 20, 5, N'Chả bò Đà Nẵng', NULL, N'Chả bò tiêu xanh, chấm tương ớt.', NULL, 40000, N'phần', N'AVAILABLE', DATEADD(SECOND, -71440, SYSUTCDATETIME()), DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (103, 21, 2, N'Cơm thịt kho trứng', NULL, N'Thịt ba chỉ kho trứng vịt.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -71435, SYSUTCDATETIME()), DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (104, 21, 2, N'Cơm cá kho tộ', NULL, N'Cá kho tộ tiêu, cơm trắng.', NULL, 40000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -71435, SYSUTCDATETIME()), DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (105, 21, 1, N'Canh chua cá', NULL, N'Cá lóc, thơm, bạc hà, me.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -71435, SYSUTCDATETIME()), DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (106, 21, 2, N'Cơm chiên dương châu', NULL, N'Cơm chiên trứng, lạp xưởng, tôm.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -71435, SYSUTCDATETIME()), DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (107, 21, 2, N'Đậu hũ sốt cà', NULL, N'Đậu hũ chiên sốt cà chua.', NULL, 25000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -71435, SYSUTCDATETIME()), DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (108, 22, 6, N'Kem bơ', NULL, N'Bơ sáp dầm, kem dừa.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (109, 22, 4, N'Nước dừa tươi', NULL, N'Dừa xiêm Bến Tre.', NULL, 20000, N'trái', N'AVAILABLE', DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (110, 22, 4, N'Sinh tố xoài', NULL, N'Xoài cát, sữa đặc.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (111, 22, 6, N'Chè Thái', NULL, N'Sầu riêng, mít, thạch, nước cốt dừa.', NULL, 20000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (112, 22, 4, N'Rau má đậu xanh', NULL, N'Rau má xay, đậu xanh, nước cốt dừa.', NULL, 15000, N'ly', N'AVAILABLE', DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (113, 23, 2, N'Bún mắm nêm thịt heo', NULL, N'Thịt heo luộc, chả, mắm nêm pha thơm.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -205, SYSUTCDATETIME()), DATEADD(SECOND, -205, SYSUTCDATETIME())),
        (114, 23, 5, N'Bánh tráng cuốn thịt heo', NULL, N'Thịt heo hai đầu da, rau rừng, mắm nêm.', NULL, 55000, N'phần', N'AVAILABLE', DATEADD(SECOND, -205, SYSUTCDATETIME()), DATEADD(SECOND, -205, SYSUTCDATETIME())),
        (115, 23, 2, N'Bún thịt nướng', NULL, N'Thịt nướng sả, đậu phộng, mỡ hành.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -205, SYSUTCDATETIME()), DATEADD(SECOND, -205, SYSUTCDATETIME())),
        (116, 23, 5, N'Ram cuốn cải', NULL, N'Ram chiên giòn cuốn cải xanh.', NULL, 30000, N'phần', N'AVAILABLE', DATEADD(SECOND, -205, SYSUTCDATETIME()), DATEADD(SECOND, -205, SYSUTCDATETIME())),
        (117, 23, 4, N'Trà đá', NULL, N'Trà xanh pha đá.', NULL, 3000, N'ly', N'AVAILABLE', DATEADD(SECOND, -204, SYSUTCDATETIME()), DATEADD(SECOND, -204, SYSUTCDATETIME())),
        (118, 24, 2, N'Phở bò tái', NULL, N'Bò tái thăn, hành lá.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -190, SYSUTCDATETIME()), DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (119, 24, 2, N'Phở gà', NULL, N'Gà ta xé, lá chanh.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -190, SYSUTCDATETIME()), DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (120, 24, 1, N'Hủ tiếu Nam Vang', NULL, N'Tôm, mực, thịt bằm, trứng cút.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -190, SYSUTCDATETIME()), DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (121, 24, 1, N'Hủ tiếu khô', NULL, N'Hủ tiếu trộn xốt, chén nước dùng riêng.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -190, SYSUTCDATETIME()), DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (122, 24, 5, N'Quẩy giòn', NULL, N'Quẩy chiên giòn.', NULL, 5000, N'cái', N'AVAILABLE', DATEADD(SECOND, -190, SYSUTCDATETIME()), DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (123, 25, 2, N'Cơm tấm sườn bì chả', NULL, N'Sườn nướng, bì, chả trứng.', NULL, 40000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -187, SYSUTCDATETIME()), DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (124, 25, 2, N'Cơm sườn nướng', NULL, N'Sườn cốt lết nướng than.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -187, SYSUTCDATETIME()), DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (125, 25, 2, N'Cơm gà chiên mắm', NULL, N'Đùi gà chiên nước mắm.', NULL, 40000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -187, SYSUTCDATETIME()), DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (126, 25, 1, N'Canh chua cá', NULL, N'Cá lóc, thơm, bạc hà.', NULL, 25000, N'tô', N'AVAILABLE', DATEADD(SECOND, -187, SYSUTCDATETIME()), DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (127, 25, 4, N'Nước chanh muối', NULL, N'Chanh muối pha đá.', NULL, 12000, N'ly', N'AVAILABLE', DATEADD(SECOND, -187, SYSUTCDATETIME()), DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (128, 26, 3, N'Bánh mì thịt nướng', NULL, N'Thịt heo nướng sả, đồ chua.', NULL, 22000, N'ổ', N'AVAILABLE', DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (129, 26, 3, N'Bánh mì pa tê trứng', NULL, N'Pa tê gan, trứng ốp la.', NULL, 18000, N'ổ', N'AVAILABLE', DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (130, 26, 3, N'Bánh mì chả lụa', NULL, N'Chả lụa, dưa leo, rau mùi.', NULL, 18000, N'ổ', N'AVAILABLE', DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (131, 26, 4, N'Sữa đậu nành', NULL, N'Sữa đậu nành nấu mỗi sáng.', NULL, 10000, N'chai', N'AVAILABLE', DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (132, 26, 4, N'Cà phê sữa đá', NULL, N'Cà phê phin, sữa đặc.', NULL, 15000, N'ly', N'AVAILABLE', DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (133, 27, 7, N'Ốc len xào dừa', NULL, N'Ốc len xào nước cốt dừa.', NULL, 45000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (134, 27, 7, N'Sò điệp nướng mỡ hành', NULL, N'Sò điệp nướng, đậu phộng.', NULL, 55000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (135, 27, 7, N'Nghêu hấp sả', NULL, N'Nghêu hấp sả ớt.', NULL, 45000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (136, 27, 7, N'Ốc hút xào sả', NULL, N'Ốc hút xào sả ớt.', NULL, 40000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (137, 27, 7, N'Mực nướng', NULL, N'Mực lá nướng, tương ớt.', NULL, 70000, N'con', N'AVAILABLE', DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (138, 28, 5, N'Gà nướng muối ớt', NULL, N'Gà ta nướng muối ớt.', NULL, 85000, N'nửa con', N'AVAILABLE', DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (139, 28, 5, N'Thịt xiên nướng', NULL, N'Thịt heo ướp sả.', NULL, 10000, N'xiên', N'AVAILABLE', DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (140, 28, 5, N'Bò lá lốt', NULL, N'Bò cuốn lá lốt nướng.', NULL, 40000, N'phần', N'AVAILABLE', DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (141, 28, 5, N'Bắp nướng mỡ hành', NULL, N'Bắp nếp nướng, mỡ hành.', NULL, 15000, N'trái', N'AVAILABLE', DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (142, 28, 5, N'Đồ nướng thập cẩm', NULL, N'Thịt, xúc xích, rau củ nướng.', NULL, 120000, N'mẹt', N'AVAILABLE', DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (143, 29, 5, N'Bánh cuốn nóng', NULL, N'Bánh cuốn nhân thịt, mộc nhĩ, chả lụa.', NULL, 30000, N'đĩa', N'AVAILABLE', DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (144, 29, 5, N'Bánh ướt thịt nướng', NULL, N'Bánh ướt, thịt nướng, rau sống.', NULL, 35000, N'đĩa', N'AVAILABLE', DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (145, 29, 5, N'Bánh bèo chén', NULL, N'Bánh bèo tôm chấy, mỡ hành.', NULL, 25000, N'mâm', N'AVAILABLE', DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (146, 29, 5, N'Bánh bột lọc', NULL, N'Bánh lọc nhân tôm thịt.', NULL, 25000, N'phần', N'AVAILABLE', DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (147, 29, 5, N'Bánh nậm', NULL, N'Bánh nậm gói lá dong.', NULL, 25000, N'phần', N'AVAILABLE', DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (148, 30, 1, N'Cháo sườn', NULL, N'Cháo sườn non, ruốc, quẩy.', NULL, 25000, N'tô', N'AVAILABLE', DATEADD(SECOND, -167, SYSUTCDATETIME()), DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (149, 30, 1, N'Cháo gà', NULL, N'Gà xé, gừng, hành phi.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -167, SYSUTCDATETIME()), DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (150, 30, 1, N'Cháo lòng', NULL, N'Lòng heo, dồi, huyết.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, -167, SYSUTCDATETIME()), DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (151, 30, 7, N'Cháo hàu', NULL, N'Hàu sữa, gừng, tiêu.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, -167, SYSUTCDATETIME()), DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (152, 30, 1, N'Bánh canh cua', NULL, N'Thịt cua, chả cua.', NULL, 40000, N'tô', N'AVAILABLE', DATEADD(SECOND, -167, SYSUTCDATETIME()), DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (153, 31, 4, N'Trà chanh giã tay', NULL, N'Chanh giã, trà xanh, mật ong.', NULL, 15000, N'ly', N'AVAILABLE', DATEADD(SECOND, -90, SYSUTCDATETIME()), DATEADD(SECOND, -90, SYSUTCDATETIME())),
        (154, 31, 4, N'Trà tắc', NULL, N'Trà xanh, tắc.', NULL, 10000, N'ly', N'AVAILABLE', DATEADD(SECOND, -90, SYSUTCDATETIME()), DATEADD(SECOND, -90, SYSUTCDATETIME())),
        (155, 31, 4, N'Nước mía', NULL, N'Mía ép với tắc.', NULL, 12000, N'ly', N'AVAILABLE', DATEADD(SECOND, -90, SYSUTCDATETIME()), DATEADD(SECOND, -90, SYSUTCDATETIME())),
        (156, 31, 4, N'Sinh tố xoài', NULL, N'Xoài cát, sữa đặc.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -89, SYSUTCDATETIME()), DATEADD(SECOND, -89, SYSUTCDATETIME())),
        (157, 31, 4, N'Rau má đậu xanh', NULL, N'Rau má xay, đậu xanh.', NULL, 15000, N'ly', N'AVAILABLE', DATEADD(SECOND, -89, SYSUTCDATETIME()), DATEADD(SECOND, -89, SYSUTCDATETIME())),
        (158, 32, 4, N'Cà phê muối', NULL, N'Cà phê phin, kem muối.', NULL, 22000, N'ly', N'AVAILABLE', DATEADD(SECOND, -38, SYSUTCDATETIME()), DATEADD(SECOND, -38, SYSUTCDATETIME())),
        (159, 32, 4, N'Bạc xỉu', NULL, N'Sữa tươi, sữa đặc, chút cà phê.', NULL, 20000, N'ly', N'AVAILABLE', DATEADD(SECOND, -38, SYSUTCDATETIME()), DATEADD(SECOND, -38, SYSUTCDATETIME())),
        (160, 32, 4, N'Cà phê đen đá', NULL, N'Cà phê phin đậm.', NULL, 15000, N'ly', N'AVAILABLE', DATEADD(SECOND, -38, SYSUTCDATETIME()), DATEADD(SECOND, -38, SYSUTCDATETIME())),
        (161, 32, 4, N'Trà đào', NULL, N'Trà đen, đào ngâm.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -37, SYSUTCDATETIME()), DATEADD(SECOND, -37, SYSUTCDATETIME())),
        (162, 32, 6, N'Bánh flan', NULL, N'Bánh flan caramel.', NULL, 10000, N'cái', N'AVAILABLE', DATEADD(SECOND, -37, SYSUTCDATETIME()), DATEADD(SECOND, -37, SYSUTCDATETIME())),
        (163, 33, 6, N'Kem bơ', NULL, N'Bơ sáp dầm, kem dừa.', NULL, 25000, N'ly', N'AVAILABLE', DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (164, 33, 6, N'Chè Thái', NULL, N'Sầu riêng, mít, thạch.', NULL, 20000, N'ly', N'AVAILABLE', DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (165, 33, 6, N'Chè khúc bạch', NULL, N'Khúc bạch, nhãn, hạnh nhân.', NULL, 22000, N'ly', N'AVAILABLE', DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (166, 33, 6, N'Sữa chua nếp cẩm', NULL, N'Sữa chua nhà làm, nếp cẩm.', NULL, 15000, N'ly', N'AVAILABLE', DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (167, 33, 6, N'Tàu hũ nước đường', NULL, N'Tàu hũ non, nước đường gừng.', NULL, 12000, N'chén', N'AVAILABLE', DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (168, 34, 2, N'Cơm thịt kho trứng', NULL, N'Thịt ba chỉ kho trứng vịt.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (169, 34, 2, N'Cơm cá kho tộ', NULL, N'Cá kho tộ tiêu.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (170, 34, 2, N'Đậu hũ sốt cà', NULL, N'Đậu hũ chiên sốt cà chua.', NULL, 25000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (171, 34, 1, N'Canh rau ngót', NULL, N'Rau ngót nấu thịt bằm.', NULL, 10000, N'tô', N'AVAILABLE', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (172, 34, 2, N'Cơm chiên dương châu', NULL, N'Cơm chiên trứng, lạp xưởng.', NULL, 35000, N'dĩa', N'AVAILABLE', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (173, 35, 2, N'Bún chả Hà Nội', NULL, N'Chả miếng, chả viên nướng than.', NULL, 35000, N'phần', N'AVAILABLE', DATEADD(SECOND, -4, SYSUTCDATETIME()), DATEADD(SECOND, -4, SYSUTCDATETIME())),
        (174, 35, 2, N'Bún chả que tre', NULL, N'Chả kẹp que tre nướng.', NULL, 35000, N'phần', N'AVAILABLE', DATEADD(SECOND, -4, SYSUTCDATETIME()), DATEADD(SECOND, -4, SYSUTCDATETIME())),
        (175, 35, 7, N'Nem cua bể', NULL, N'Nem vuông nhân cua biển.', NULL, 40000, N'phần', N'AVAILABLE', DATEADD(SECOND, -4, SYSUTCDATETIME()), DATEADD(SECOND, -4, SYSUTCDATETIME())),
        (176, 35, 5, N'Chả giò', NULL, N'Chả giò nhân thịt, miến.', NULL, 25000, N'phần', N'AVAILABLE', DATEADD(SECOND, -3, SYSUTCDATETIME()), DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (177, 35, 5, N'Nem nướng', NULL, N'Nem nướng cuốn bánh tráng.', NULL, 35000, N'phần', N'AVAILABLE', DATEADD(SECOND, -3, SYSUTCDATETIME()), DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (178, 36, 3, N'Xôi gà xé', NULL, N'Xôi nếp, gà xé, hành phi.', NULL, 25000, N'gói', N'AVAILABLE', DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (179, 36, 3, N'Xôi xéo', NULL, N'Xôi đậu xanh, hành phi.', NULL, 15000, N'gói', N'AVAILABLE', DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (180, 36, 3, N'Xôi mặn', NULL, N'Lạp xưởng, chả lụa, trứng cút.', NULL, 20000, N'gói', N'AVAILABLE', DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (181, 36, 3, N'Bánh bao nhân thịt', NULL, N'Nhân thịt, trứng cút, lạp xưởng.', NULL, 15000, N'cái', N'AVAILABLE', DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (182, 36, 3, N'Bánh giò', NULL, N'Bánh giò nhân thịt, mộc nhĩ.', NULL, 15000, N'cái', N'AVAILABLE', DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (183, 37, 5, N'Bánh tráng trộn', NULL, N'Bánh tráng, xoài, khô bò, trứng cút.', NULL, 20000, N'phần', N'AVAILABLE', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (184, 37, 5, N'Bánh tráng nướng', NULL, N'Trứng, hành, xúc xích.', NULL, 15000, N'cái', N'AVAILABLE', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (185, 37, 5, N'Khoai tây chiên', NULL, N'Khoai tây chiên lắc phô mai.', NULL, 20000, N'phần', N'AVAILABLE', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (186, 37, 5, N'Bánh căn trứng', NULL, N'Bánh căn trứng cút, nước mắm.', NULL, 25000, N'đĩa', N'AVAILABLE', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (187, 37, 5, N'Bánh khọt', NULL, N'Bánh khọt tôm, rau sống.', NULL, 30000, N'đĩa', N'AVAILABLE', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (188, 38, 1, N'Mì Quảng gà', NULL, N'Gà ta, trứng cút, bánh tráng mè.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, 1, SYSUTCDATETIME()), DATEADD(SECOND, 1, SYSUTCDATETIME())),
        (189, 38, 1, N'Mì Quảng tôm thịt', NULL, N'Tôm đất, thịt ba chỉ.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, 1, SYSUTCDATETIME()), DATEADD(SECOND, 1, SYSUTCDATETIME())),
        (190, 38, 1, N'Bún bò Huế', NULL, N'Giò heo, chả cua, sả ớt.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, 1, SYSUTCDATETIME()), DATEADD(SECOND, 1, SYSUTCDATETIME())),
        (191, 38, 1, N'Bún riêu cua', NULL, N'Riêu cua đồng, đậu phụ.', NULL, 30000, N'tô', N'AVAILABLE', DATEADD(SECOND, 1, SYSUTCDATETIME()), DATEADD(SECOND, 1, SYSUTCDATETIME())),
        (192, 38, 2, N'Phở bò', NULL, N'Phở bò tái chín.', NULL, 35000, N'tô', N'AVAILABLE', DATEADD(SECOND, 2, SYSUTCDATETIME()), DATEADD(SECOND, 2, SYSUTCDATETIME()));
    SET IDENTITY_INSERT MenuItems OFF;

    SET IDENTITY_INSERT MenuItemPriceHistory ON;
    INSERT INTO MenuItemPriceHistory (price_history_id, menu_item_id, storefront_id, item_name, item_name_en, price_unit, unit_price, is_listed, change_kind, changed_by, changed_at) VALUES
        (15, 13, 3, N'Mì Quảng gà', NULL, N'tô', 35000, 1, N'CREATED', 15, DATEADD(SECOND, -81639, SYSUTCDATETIME())),
        (16, 14, 3, N'Mì Quảng tôm thịt', NULL, N'tô', 35000, 1, N'CREATED', 15, DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (17, 15, 3, N'Mì Quảng ếch', NULL, N'tô', 40000, 1, N'CREATED', 15, DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (18, 16, 3, N'Mì Quảng cá lóc', NULL, N'tô', 40000, 1, N'CREATED', 15, DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (19, 17, 3, N'Bánh tráng mè nướng', NULL, N'cái', 5000, 1, N'CREATED', 15, DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (20, 18, 4, N'Bún chả cá', NULL, N'tô', 30000, 1, N'CREATED', 16, DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (21, 19, 4, N'Bún cá ngừ', NULL, N'tô', 35000, 1, N'CREATED', 16, DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (22, 20, 4, N'Bún sứa', NULL, N'tô', 35000, 1, N'CREATED', 16, DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (23, 21, 4, N'Bánh canh chả cá', NULL, N'tô', 30000, 1, N'CREATED', 16, DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (24, 22, 4, N'Chả cá chiên', NULL, N'phần', 20000, 1, N'CREATED', 16, DATEADD(SECOND, -81635, SYSUTCDATETIME())),
        (25, 23, 5, N'Bánh mì thịt nguội', NULL, N'ổ', 20000, 1, N'CREATED', 17, DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (26, 24, 5, N'Bánh mì chả cá', NULL, N'ổ', 20000, 1, N'CREATED', 17, DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (27, 25, 5, N'Bánh mì ốp la', NULL, N'ổ', 18000, 1, N'CREATED', 17, DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (28, 26, 5, N'Bánh mì heo quay', NULL, N'ổ', 25000, 1, N'CREATED', 17, DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (29, 27, 5, N'Bánh mì xíu mại', NULL, N'ổ', 22000, 1, N'CREATED', 17, DATEADD(SECOND, -81633, SYSUTCDATETIME())),
        (30, 28, 6, N'Cơm gà xé', NULL, N'dĩa', 35000, 1, N'CREATED', 18, DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (31, 29, 6, N'Cơm gà quay', NULL, N'dĩa', 40000, 1, N'CREATED', 18, DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (32, 30, 6, N'Cơm sườn nướng', NULL, N'dĩa', 35000, 1, N'CREATED', 18, DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (33, 31, 6, N'Cơm tấm bì chả', NULL, N'dĩa', 35000, 1, N'CREATED', 18, DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (34, 32, 6, N'Canh rau ngót', NULL, N'chén', 10000, 1, N'CREATED', 18, DATEADD(SECOND, -81631, SYSUTCDATETIME())),
        (35, 33, 7, N'Bánh xèo tôm thịt', NULL, N'phần', 30000, 1, N'CREATED', 19, DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (36, 34, 7, N'Nem lụi', NULL, N'phần', 30000, 1, N'CREATED', 19, DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (37, 35, 7, N'Bánh khọt', NULL, N'phần', 30000, 1, N'CREATED', 19, DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (38, 36, 7, N'Ram cuốn cải', NULL, N'phần', 25000, 1, N'CREATED', 19, DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (39, 37, 7, N'Gỏi cuốn', NULL, N'phần', 25000, 1, N'CREATED', 19, DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (40, 38, 8, N'Bún bò giò heo', NULL, N'tô', 40000, 1, N'CREATED', 20, DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (41, 39, 8, N'Bún bò tái', NULL, N'tô', 40000, 1, N'CREATED', 20, DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (42, 40, 8, N'Bún riêu cua', NULL, N'tô', 35000, 1, N'CREATED', 20, DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (43, 41, 8, N'Bánh canh Nam Phổ', NULL, N'tô', 30000, 1, N'CREATED', 20, DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (44, 42, 8, N'Bánh bèo chén', NULL, N'phần', 25000, 1, N'CREATED', 20, DATEADD(SECOND, -81627, SYSUTCDATETIME())),
        (45, 43, 9, N'Ốc hút xào sả', NULL, N'dĩa', 35000, 1, N'CREATED', 21, DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (46, 44, 9, N'Ốc móng tay xào bơ', NULL, N'dĩa', 45000, 1, N'CREATED', 21, DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (47, 45, 9, N'Bánh tráng trộn', NULL, N'bịch', 20000, 1, N'CREATED', 21, DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (48, 46, 9, N'Bánh tráng nướng', NULL, N'cái', 15000, 1, N'CREATED', 21, DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (49, 47, 9, N'Khoai tây chiên lắc phô mai', NULL, N'phần', 20000, 1, N'CREATED', 21, DATEADD(SECOND, -81625, SYSUTCDATETIME())),
        (50, 48, 10, N'Trà sữa trân châu', NULL, N'ly', 25000, 1, N'CREATED', 22, DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (51, 49, 10, N'Trà đào cam sả', NULL, N'ly', 25000, 1, N'CREATED', 22, DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (52, 50, 10, N'Nước ép cam', NULL, N'ly', 25000, 1, N'CREATED', 22, DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (53, 51, 10, N'Sinh tố bơ', NULL, N'ly', 30000, 1, N'CREATED', 22, DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (54, 52, 10, N'Cà phê muối', NULL, N'ly', 22000, 1, N'CREATED', 22, DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (55, 53, 11, N'Chè thập cẩm', NULL, N'ly', 18000, 1, N'CREATED', 23, DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (56, 54, 11, N'Chè bưởi', NULL, N'ly', 18000, 1, N'CREATED', 23, DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (57, 55, 11, N'Tàu hũ nước đường', NULL, N'chén', 12000, 1, N'CREATED', 23, DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (58, 56, 11, N'Chè khúc bạch', NULL, N'ly', 25000, 1, N'CREATED', 23, DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (59, 57, 11, N'Rau câu dừa', NULL, N'cái', 15000, 1, N'CREATED', 23, DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (60, 58, 12, N'Xôi gà', NULL, N'gói', 25000, 1, N'CREATED', 24, DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (61, 59, 12, N'Xôi xéo', NULL, N'gói', 15000, 1, N'CREATED', 24, DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (62, 60, 12, N'Xôi mặn', NULL, N'gói', 20000, 1, N'CREATED', 24, DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (63, 61, 12, N'Bánh bao nhân thịt', NULL, N'cái', 15000, 1, N'CREATED', 24, DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (64, 62, 12, N'Bánh giò', NULL, N'cái', 15000, 1, N'CREATED', 24, DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (65, 63, 13, N'Phở bò tái', NULL, N'tô', 45000, 1, N'CREATED', 26, DATEADD(SECOND, -71485, SYSUTCDATETIME())),
        (66, 64, 13, N'Phở bò chín', NULL, N'tô', 45000, 1, N'CREATED', 26, DATEADD(SECOND, -71485, SYSUTCDATETIME())),
        (67, 65, 13, N'Phở gà', NULL, N'tô', 40000, 1, N'CREATED', 26, DATEADD(SECOND, -71485, SYSUTCDATETIME())),
        (68, 66, 13, N'Hủ tiếu Nam Vang', NULL, N'tô', 40000, 1, N'CREATED', 26, DATEADD(SECOND, -71484, SYSUTCDATETIME())),
        (69, 67, 13, N'Quẩy giòn', NULL, N'cái', 5000, 1, N'CREATED', 26, DATEADD(SECOND, -71484, SYSUTCDATETIME())),
        (70, 68, 14, N'Bún chả Hà Nội', NULL, N'phần', 40000, 1, N'CREATED', 27, DATEADD(SECOND, -71475, SYSUTCDATETIME())),
        (71, 69, 14, N'Nem nướng', NULL, N'phần', 35000, 1, N'CREATED', 27, DATEADD(SECOND, -71474, SYSUTCDATETIME())),
        (72, 70, 14, N'Nem cua bể', NULL, N'phần', 45000, 1, N'CREATED', 27, DATEADD(SECOND, -71474, SYSUTCDATETIME())),
        (73, 71, 14, N'Bún thịt nướng', NULL, N'tô', 35000, 1, N'CREATED', 27, DATEADD(SECOND, -71474, SYSUTCDATETIME())),
        (74, 72, 14, N'Chả giò', NULL, N'phần', 30000, 1, N'CREATED', 27, DATEADD(SECOND, -71473, SYSUTCDATETIME())),
        (75, 73, 15, N'Cháo lòng', NULL, N'tô', 30000, 1, N'CREATED', 28, DATEADD(SECOND, -71467, SYSUTCDATETIME())),
        (76, 74, 15, N'Cháo gà', NULL, N'tô', 30000, 1, N'CREATED', 28, DATEADD(SECOND, -71466, SYSUTCDATETIME())),
        (77, 75, 15, N'Bánh canh cua', NULL, N'tô', 40000, 1, N'CREATED', 28, DATEADD(SECOND, -71466, SYSUTCDATETIME())),
        (78, 76, 15, N'Bánh bột lọc', NULL, N'phần', 25000, 1, N'CREATED', 28, DATEADD(SECOND, -71465, SYSUTCDATETIME())),
        (79, 77, 15, N'Bánh nậm', NULL, N'phần', 25000, 1, N'CREATED', 28, DATEADD(SECOND, -71465, SYSUTCDATETIME())),
        (80, 78, 16, N'Cà phê sữa đá', NULL, N'ly', 18000, 1, N'CREATED', 29, DATEADD(SECOND, -71460, SYSUTCDATETIME())),
        (81, 79, 16, N'Cà phê đen đá', NULL, N'ly', 15000, 1, N'CREATED', 29, DATEADD(SECOND, -71460, SYSUTCDATETIME())),
        (82, 80, 16, N'Nước mía', NULL, N'ly', 12000, 1, N'CREATED', 29, DATEADD(SECOND, -71460, SYSUTCDATETIME())),
        (83, 81, 16, N'Trà tắc', NULL, N'ly', 10000, 1, N'CREATED', 29, DATEADD(SECOND, -71459, SYSUTCDATETIME())),
        (84, 82, 16, N'Bạc xỉu', NULL, N'ly', 20000, 1, N'CREATED', 29, DATEADD(SECOND, -71459, SYSUTCDATETIME())),
        (85, 83, 17, N'Thịt xiên nướng', NULL, N'xiên', 10000, 1, N'CREATED', 30, DATEADD(SECOND, -71455, SYSUTCDATETIME())),
        (86, 84, 17, N'Bò lá lốt', NULL, N'phần', 40000, 1, N'CREATED', 30, DATEADD(SECOND, -71455, SYSUTCDATETIME())),
        (87, 85, 17, N'Gà nướng muối ớt', NULL, N'nửa con', 90000, 1, N'CREATED', 30, DATEADD(SECOND, -71454, SYSUTCDATETIME())),
        (88, 86, 17, N'Mực nướng', NULL, N'con', 80000, 1, N'CREATED', 30, DATEADD(SECOND, -71454, SYSUTCDATETIME())),
        (89, 87, 17, N'Bắp nướng mỡ hành', NULL, N'trái', 15000, 1, N'CREATED', 30, DATEADD(SECOND, -71454, SYSUTCDATETIME())),
        (90, 88, 18, N'Ốc len xào dừa', NULL, N'dĩa', 50000, 1, N'CREATED', 31, DATEADD(SECOND, -71450, SYSUTCDATETIME())),
        (91, 89, 18, N'Nghêu hấp sả', NULL, N'dĩa', 50000, 1, N'CREATED', 31, DATEADD(SECOND, -71450, SYSUTCDATETIME())),
        (92, 90, 18, N'Ghẹ hấp', NULL, N'kg', 280000, 1, N'CREATED', 31, DATEADD(SECOND, -71449, SYSUTCDATETIME())),
        (93, 91, 18, N'Sò điệp nướng mỡ hành', NULL, N'dĩa', 60000, 1, N'CREATED', 31, DATEADD(SECOND, -71449, SYSUTCDATETIME())),
        (94, 92, 18, N'Cháo hàu', NULL, N'tô', 35000, 1, N'CREATED', 31, DATEADD(SECOND, -71449, SYSUTCDATETIME())),
        (95, 93, 19, N'Bánh căn trứng', NULL, N'đĩa', 25000, 1, N'CREATED', 32, DATEADD(SECOND, -71445, SYSUTCDATETIME())),
        (96, 94, 19, N'Bánh căn tôm mực', NULL, N'đĩa', 35000, 1, N'CREATED', 32, DATEADD(SECOND, -71445, SYSUTCDATETIME())),
        (97, 95, 19, N'Bánh xèo miền Trung', NULL, N'đĩa', 30000, 1, N'CREATED', 32, DATEADD(SECOND, -71444, SYSUTCDATETIME())),
        (98, 96, 19, N'Bánh flan', NULL, N'cái', 10000, 1, N'CREATED', 32, DATEADD(SECOND, -71444, SYSUTCDATETIME())),
        (99, 97, 19, N'Sữa chua nếp cẩm', NULL, N'ly', 15000, 1, N'CREATED', 32, DATEADD(SECOND, -71444, SYSUTCDATETIME())),
        (100, 98, 20, N'Bánh tráng cuốn thịt heo', NULL, N'phần', 60000, 1, N'CREATED', 33, DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (101, 99, 20, N'Bún mắm nêm', NULL, N'tô', 30000, 1, N'CREATED', 33, DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (102, 100, 20, N'Bê thui', NULL, N'phần', 80000, 1, N'CREATED', 33, DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (103, 101, 20, N'Bánh ướt thịt nướng', NULL, N'phần', 35000, 1, N'CREATED', 33, DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (104, 102, 20, N'Chả bò Đà Nẵng', NULL, N'phần', 40000, 1, N'CREATED', 33, DATEADD(SECOND, -71440, SYSUTCDATETIME())),
        (105, 103, 21, N'Cơm thịt kho trứng', NULL, N'dĩa', 35000, 1, N'CREATED', 34, DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (106, 104, 21, N'Cơm cá kho tộ', NULL, N'dĩa', 40000, 1, N'CREATED', 34, DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (107, 105, 21, N'Canh chua cá', NULL, N'tô', 30000, 1, N'CREATED', 34, DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (108, 106, 21, N'Cơm chiên dương châu', NULL, N'dĩa', 35000, 1, N'CREATED', 34, DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (109, 107, 21, N'Đậu hũ sốt cà', NULL, N'dĩa', 25000, 1, N'CREATED', 34, DATEADD(SECOND, -71435, SYSUTCDATETIME())),
        (110, 108, 22, N'Kem bơ', NULL, N'ly', 25000, 1, N'CREATED', 35, DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (111, 109, 22, N'Nước dừa tươi', NULL, N'trái', 20000, 1, N'CREATED', 35, DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (112, 110, 22, N'Sinh tố xoài', NULL, N'ly', 25000, 1, N'CREATED', 35, DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (113, 111, 22, N'Chè Thái', NULL, N'ly', 20000, 1, N'CREATED', 35, DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (114, 112, 22, N'Rau má đậu xanh', NULL, N'ly', 15000, 1, N'CREATED', 35, DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (115, 113, 23, N'Bún mắm nêm thịt heo', NULL, N'tô', 30000, 1, N'CREATED', 36, DATEADD(SECOND, -205, SYSUTCDATETIME())),
        (116, 114, 23, N'Bánh tráng cuốn thịt heo', NULL, N'phần', 55000, 1, N'CREATED', 36, DATEADD(SECOND, -205, SYSUTCDATETIME())),
        (117, 115, 23, N'Bún thịt nướng', NULL, N'tô', 30000, 1, N'CREATED', 36, DATEADD(SECOND, -205, SYSUTCDATETIME())),
        (118, 116, 23, N'Ram cuốn cải', NULL, N'phần', 30000, 1, N'CREATED', 36, DATEADD(SECOND, -205, SYSUTCDATETIME())),
        (119, 117, 23, N'Trà đá', NULL, N'ly', 3000, 1, N'CREATED', 36, DATEADD(SECOND, -204, SYSUTCDATETIME())),
        (120, 118, 24, N'Phở bò tái', NULL, N'tô', 40000, 1, N'CREATED', 37, DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (121, 119, 24, N'Phở gà', NULL, N'tô', 35000, 1, N'CREATED', 37, DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (122, 120, 24, N'Hủ tiếu Nam Vang', NULL, N'tô', 40000, 1, N'CREATED', 37, DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (123, 121, 24, N'Hủ tiếu khô', NULL, N'tô', 40000, 1, N'CREATED', 37, DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (124, 122, 24, N'Quẩy giòn', NULL, N'cái', 5000, 1, N'CREATED', 37, DATEADD(SECOND, -190, SYSUTCDATETIME())),
        (125, 123, 25, N'Cơm tấm sườn bì chả', NULL, N'dĩa', 40000, 1, N'CREATED', 38, DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (126, 124, 25, N'Cơm sườn nướng', NULL, N'dĩa', 35000, 1, N'CREATED', 38, DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (127, 125, 25, N'Cơm gà chiên mắm', NULL, N'dĩa', 40000, 1, N'CREATED', 38, DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (128, 126, 25, N'Canh chua cá', NULL, N'tô', 25000, 1, N'CREATED', 38, DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (129, 127, 25, N'Nước chanh muối', NULL, N'ly', 12000, 1, N'CREATED', 38, DATEADD(SECOND, -187, SYSUTCDATETIME())),
        (130, 128, 26, N'Bánh mì thịt nướng', NULL, N'ổ', 22000, 1, N'CREATED', 39, DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (131, 129, 26, N'Bánh mì pa tê trứng', NULL, N'ổ', 18000, 1, N'CREATED', 39, DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (132, 130, 26, N'Bánh mì chả lụa', NULL, N'ổ', 18000, 1, N'CREATED', 39, DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (133, 131, 26, N'Sữa đậu nành', NULL, N'chai', 10000, 1, N'CREATED', 39, DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (134, 132, 26, N'Cà phê sữa đá', NULL, N'ly', 15000, 1, N'CREATED', 39, DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (135, 133, 27, N'Ốc len xào dừa', NULL, N'dĩa', 45000, 1, N'CREATED', 40, DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (136, 134, 27, N'Sò điệp nướng mỡ hành', NULL, N'dĩa', 55000, 1, N'CREATED', 40, DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (137, 135, 27, N'Nghêu hấp sả', NULL, N'dĩa', 45000, 1, N'CREATED', 40, DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (138, 136, 27, N'Ốc hút xào sả', NULL, N'dĩa', 40000, 1, N'CREATED', 40, DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (139, 137, 27, N'Mực nướng', NULL, N'con', 70000, 1, N'CREATED', 40, DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (140, 138, 28, N'Gà nướng muối ớt', NULL, N'nửa con', 85000, 1, N'CREATED', 41, DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (141, 139, 28, N'Thịt xiên nướng', NULL, N'xiên', 10000, 1, N'CREATED', 41, DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (142, 140, 28, N'Bò lá lốt', NULL, N'phần', 40000, 1, N'CREATED', 41, DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (143, 141, 28, N'Bắp nướng mỡ hành', NULL, N'trái', 15000, 1, N'CREATED', 41, DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (144, 142, 28, N'Đồ nướng thập cẩm', NULL, N'mẹt', 120000, 1, N'CREATED', 41, DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (145, 143, 29, N'Bánh cuốn nóng', NULL, N'đĩa', 30000, 1, N'CREATED', 42, DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (146, 144, 29, N'Bánh ướt thịt nướng', NULL, N'đĩa', 35000, 1, N'CREATED', 42, DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (147, 145, 29, N'Bánh bèo chén', NULL, N'mâm', 25000, 1, N'CREATED', 42, DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (148, 146, 29, N'Bánh bột lọc', NULL, N'phần', 25000, 1, N'CREATED', 42, DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (149, 147, 29, N'Bánh nậm', NULL, N'phần', 25000, 1, N'CREATED', 42, DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (150, 148, 30, N'Cháo sườn', NULL, N'tô', 25000, 1, N'CREATED', 43, DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (151, 149, 30, N'Cháo gà', NULL, N'tô', 30000, 1, N'CREATED', 43, DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (152, 150, 30, N'Cháo lòng', NULL, N'tô', 30000, 1, N'CREATED', 43, DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (153, 151, 30, N'Cháo hàu', NULL, N'tô', 35000, 1, N'CREATED', 43, DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (154, 152, 30, N'Bánh canh cua', NULL, N'tô', 40000, 1, N'CREATED', 43, DATEADD(SECOND, -167, SYSUTCDATETIME())),
        (155, 153, 31, N'Trà chanh giã tay', NULL, N'ly', 15000, 1, N'CREATED', 44, DATEADD(SECOND, -90, SYSUTCDATETIME())),
        (156, 154, 31, N'Trà tắc', NULL, N'ly', 10000, 1, N'CREATED', 44, DATEADD(SECOND, -90, SYSUTCDATETIME())),
        (157, 155, 31, N'Nước mía', NULL, N'ly', 12000, 1, N'CREATED', 44, DATEADD(SECOND, -90, SYSUTCDATETIME())),
        (158, 156, 31, N'Sinh tố xoài', NULL, N'ly', 25000, 1, N'CREATED', 44, DATEADD(SECOND, -89, SYSUTCDATETIME())),
        (159, 157, 31, N'Rau má đậu xanh', NULL, N'ly', 15000, 1, N'CREATED', 44, DATEADD(SECOND, -89, SYSUTCDATETIME())),
        (160, 158, 32, N'Cà phê muối', NULL, N'ly', 22000, 1, N'CREATED', 45, DATEADD(SECOND, -38, SYSUTCDATETIME())),
        (161, 159, 32, N'Bạc xỉu', NULL, N'ly', 20000, 1, N'CREATED', 45, DATEADD(SECOND, -38, SYSUTCDATETIME())),
        (162, 160, 32, N'Cà phê đen đá', NULL, N'ly', 15000, 1, N'CREATED', 45, DATEADD(SECOND, -38, SYSUTCDATETIME())),
        (163, 161, 32, N'Trà đào', NULL, N'ly', 25000, 1, N'CREATED', 45, DATEADD(SECOND, -37, SYSUTCDATETIME())),
        (164, 162, 32, N'Bánh flan', NULL, N'cái', 10000, 1, N'CREATED', 45, DATEADD(SECOND, -37, SYSUTCDATETIME())),
        (165, 163, 33, N'Kem bơ', NULL, N'ly', 25000, 1, N'CREATED', 46, DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (166, 164, 33, N'Chè Thái', NULL, N'ly', 20000, 1, N'CREATED', 46, DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (167, 165, 33, N'Chè khúc bạch', NULL, N'ly', 22000, 1, N'CREATED', 46, DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (168, 166, 33, N'Sữa chua nếp cẩm', NULL, N'ly', 15000, 1, N'CREATED', 46, DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (169, 167, 33, N'Tàu hũ nước đường', NULL, N'chén', 12000, 1, N'CREATED', 46, DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (170, 168, 34, N'Cơm thịt kho trứng', NULL, N'dĩa', 35000, 1, N'CREATED', 47, DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (171, 169, 34, N'Cơm cá kho tộ', NULL, N'dĩa', 35000, 1, N'CREATED', 47, DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (172, 170, 34, N'Đậu hũ sốt cà', NULL, N'dĩa', 25000, 1, N'CREATED', 47, DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (173, 171, 34, N'Canh rau ngót', NULL, N'tô', 10000, 1, N'CREATED', 47, DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (174, 172, 34, N'Cơm chiên dương châu', NULL, N'dĩa', 35000, 1, N'CREATED', 47, DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (175, 173, 35, N'Bún chả Hà Nội', NULL, N'phần', 35000, 1, N'CREATED', 48, DATEADD(SECOND, -4, SYSUTCDATETIME())),
        (176, 174, 35, N'Bún chả que tre', NULL, N'phần', 35000, 1, N'CREATED', 48, DATEADD(SECOND, -4, SYSUTCDATETIME())),
        (177, 175, 35, N'Nem cua bể', NULL, N'phần', 40000, 1, N'CREATED', 48, DATEADD(SECOND, -4, SYSUTCDATETIME())),
        (178, 176, 35, N'Chả giò', NULL, N'phần', 25000, 1, N'CREATED', 48, DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (179, 177, 35, N'Nem nướng', NULL, N'phần', 35000, 1, N'CREATED', 48, DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (180, 178, 36, N'Xôi gà xé', NULL, N'gói', 25000, 1, N'CREATED', 49, DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (181, 179, 36, N'Xôi xéo', NULL, N'gói', 15000, 1, N'CREATED', 49, DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (182, 180, 36, N'Xôi mặn', NULL, N'gói', 20000, 1, N'CREATED', 49, DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (183, 181, 36, N'Bánh bao nhân thịt', NULL, N'cái', 15000, 1, N'CREATED', 49, DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (184, 182, 36, N'Bánh giò', NULL, N'cái', 15000, 1, N'CREATED', 49, DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (185, 183, 37, N'Bánh tráng trộn', NULL, N'phần', 20000, 1, N'CREATED', 50, DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (186, 184, 37, N'Bánh tráng nướng', NULL, N'cái', 15000, 1, N'CREATED', 50, DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (187, 185, 37, N'Khoai tây chiên', NULL, N'phần', 20000, 1, N'CREATED', 50, DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (188, 186, 37, N'Bánh căn trứng', NULL, N'đĩa', 25000, 1, N'CREATED', 50, DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (189, 187, 37, N'Bánh khọt', NULL, N'đĩa', 30000, 1, N'CREATED', 50, DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (190, 188, 38, N'Mì Quảng gà', NULL, N'tô', 30000, 1, N'CREATED', 51, DATEADD(SECOND, 1, SYSUTCDATETIME())),
        (191, 189, 38, N'Mì Quảng tôm thịt', NULL, N'tô', 30000, 1, N'CREATED', 51, DATEADD(SECOND, 1, SYSUTCDATETIME())),
        (192, 190, 38, N'Bún bò Huế', NULL, N'tô', 35000, 1, N'CREATED', 51, DATEADD(SECOND, 1, SYSUTCDATETIME())),
        (193, 191, 38, N'Bún riêu cua', NULL, N'tô', 30000, 1, N'CREATED', 51, DATEADD(SECOND, 1, SYSUTCDATETIME())),
        (194, 192, 38, N'Phở bò', NULL, N'tô', 35000, 1, N'CREATED', 51, DATEADD(SECOND, 2, SYSUTCDATETIME()));
    SET IDENTITY_INSERT MenuItemPriceHistory OFF;

    SET IDENTITY_INSERT FoodSafetyApplications ON;
    INSERT INTO FoodSafetyApplications (application_id, storefront_id, vendor_id, application_status, vendor_note, reviewed_by, review_reason, reviewed_at, forwarded_at, department_name, certificate_number, issued_on, expires_on, result_reason, result_recorded_by, result_recorded_at, submitted_at, created_at, updated_at) VALUES
        (4, 3, 5, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81638, SYSUTCDATETIME()), DATEADD(SECOND, -81638, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-003', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81638, SYSUTCDATETIME()), DATEADD(SECOND, -81638, SYSUTCDATETIME()), DATEADD(SECOND, -81638, SYSUTCDATETIME()), DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (5, 4, 6, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81634, SYSUTCDATETIME()), DATEADD(SECOND, -81634, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-004', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81634, SYSUTCDATETIME()), DATEADD(SECOND, -81634, SYSUTCDATETIME()), DATEADD(SECOND, -81634, SYSUTCDATETIME()), DATEADD(SECOND, -81634, SYSUTCDATETIME())),
        (6, 5, 7, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81632, SYSUTCDATETIME()), DATEADD(SECOND, -81632, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-005', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81632, SYSUTCDATETIME()), DATEADD(SECOND, -81632, SYSUTCDATETIME()), DATEADD(SECOND, -81632, SYSUTCDATETIME()), DATEADD(SECOND, -81632, SYSUTCDATETIME())),
        (7, 6, 8, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81630, SYSUTCDATETIME()), DATEADD(SECOND, -81630, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-006', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81630, SYSUTCDATETIME()), DATEADD(SECOND, -81630, SYSUTCDATETIME()), DATEADD(SECOND, -81630, SYSUTCDATETIME()), DATEADD(SECOND, -81630, SYSUTCDATETIME())),
        (8, 7, 9, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-007', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81628, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81629, SYSUTCDATETIME()), DATEADD(SECOND, -81628, SYSUTCDATETIME())),
        (9, 8, 10, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81626, SYSUTCDATETIME()), DATEADD(SECOND, -81626, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-008', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81626, SYSUTCDATETIME()), DATEADD(SECOND, -81626, SYSUTCDATETIME()), DATEADD(SECOND, -81626, SYSUTCDATETIME()), DATEADD(SECOND, -81626, SYSUTCDATETIME())),
        (10, 9, 11, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81624, SYSUTCDATETIME()), DATEADD(SECOND, -81624, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-009', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81624, SYSUTCDATETIME()), DATEADD(SECOND, -81624, SYSUTCDATETIME()), DATEADD(SECOND, -81624, SYSUTCDATETIME()), DATEADD(SECOND, -81624, SYSUTCDATETIME())),
        (11, 10, 12, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-010', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME()), DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (12, 11, 13, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-011', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME()), DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (13, 12, 14, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-NHS-2026-012', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME()), DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (14, 13, 15, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 2, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71483, SYSUTCDATETIME()), DATEADD(SECOND, -71483, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-013', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 2, DATEADD(SECOND, -71482, SYSUTCDATETIME()), DATEADD(SECOND, -71483, SYSUTCDATETIME()), DATEADD(SECOND, -71483, SYSUTCDATETIME()), DATEADD(SECOND, -71482, SYSUTCDATETIME())),
        (15, 14, 16, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 2, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71473, SYSUTCDATETIME()), DATEADD(SECOND, -71473, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-014', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 2, DATEADD(SECOND, -71472, SYSUTCDATETIME()), DATEADD(SECOND, -71473, SYSUTCDATETIME()), DATEADD(SECOND, -71473, SYSUTCDATETIME()), DATEADD(SECOND, -71472, SYSUTCDATETIME())),
        (16, 15, 17, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 2, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71464, SYSUTCDATETIME()), DATEADD(SECOND, -71464, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-015', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 2, DATEADD(SECOND, -71464, SYSUTCDATETIME()), DATEADD(SECOND, -71464, SYSUTCDATETIME()), DATEADD(SECOND, -71464, SYSUTCDATETIME()), DATEADD(SECOND, -71464, SYSUTCDATETIME())),
        (17, 16, 18, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 2, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71459, SYSUTCDATETIME()), DATEADD(SECOND, -71459, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-016', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 2, DATEADD(SECOND, -71459, SYSUTCDATETIME()), DATEADD(SECOND, -71459, SYSUTCDATETIME()), DATEADD(SECOND, -71459, SYSUTCDATETIME()), DATEADD(SECOND, -71459, SYSUTCDATETIME())),
        (18, 17, 19, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 3, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71454, SYSUTCDATETIME()), DATEADD(SECOND, -71454, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-017', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 3, DATEADD(SECOND, -71454, SYSUTCDATETIME()), DATEADD(SECOND, -71454, SYSUTCDATETIME()), DATEADD(SECOND, -71454, SYSUTCDATETIME()), DATEADD(SECOND, -71454, SYSUTCDATETIME())),
        (19, 18, 20, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 3, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71448, SYSUTCDATETIME()), DATEADD(SECOND, -71448, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-018', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 3, DATEADD(SECOND, -71448, SYSUTCDATETIME()), DATEADD(SECOND, -71448, SYSUTCDATETIME()), DATEADD(SECOND, -71448, SYSUTCDATETIME()), DATEADD(SECOND, -71448, SYSUTCDATETIME())),
        (20, 19, 21, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 3, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71444, SYSUTCDATETIME()), DATEADD(SECOND, -71444, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-019', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 3, DATEADD(SECOND, -71444, SYSUTCDATETIME()), DATEADD(SECOND, -71444, SYSUTCDATETIME()), DATEADD(SECOND, -71444, SYSUTCDATETIME()), DATEADD(SECOND, -71444, SYSUTCDATETIME())),
        (21, 20, 22, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 25, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71439, SYSUTCDATETIME()), DATEADD(SECOND, -71439, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-020', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 25, DATEADD(SECOND, -71439, SYSUTCDATETIME()), DATEADD(SECOND, -71439, SYSUTCDATETIME()), DATEADD(SECOND, -71439, SYSUTCDATETIME()), DATEADD(SECOND, -71439, SYSUTCDATETIME())),
        (22, 21, 23, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 25, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71434, SYSUTCDATETIME()), DATEADD(SECOND, -71434, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-021', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 25, DATEADD(SECOND, -71434, SYSUTCDATETIME()), DATEADD(SECOND, -71434, SYSUTCDATETIME()), DATEADD(SECOND, -71434, SYSUTCDATETIME()), DATEADD(SECOND, -71434, SYSUTCDATETIME())),
        (23, 22, 24, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 25, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-022', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 25, DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME()), DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (24, 23, 25, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -204, SYSUTCDATETIME()), DATEADD(SECOND, -204, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-023', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -204, SYSUTCDATETIME()), DATEADD(SECOND, -204, SYSUTCDATETIME()), DATEADD(SECOND, -204, SYSUTCDATETIME()), DATEADD(SECOND, -204, SYSUTCDATETIME())),
        (25, 24, 26, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -189, SYSUTCDATETIME()), DATEADD(SECOND, -189, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-024', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -189, SYSUTCDATETIME()), DATEADD(SECOND, -189, SYSUTCDATETIME()), DATEADD(SECOND, -189, SYSUTCDATETIME()), DATEADD(SECOND, -189, SYSUTCDATETIME())),
        (26, 25, 27, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -186, SYSUTCDATETIME()), DATEADD(SECOND, -186, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-025', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -186, SYSUTCDATETIME()), DATEADD(SECOND, -186, SYSUTCDATETIME()), DATEADD(SECOND, -186, SYSUTCDATETIME()), DATEADD(SECOND, -186, SYSUTCDATETIME())),
        (27, 26, 28, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-026', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME()), DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (28, 27, 29, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-027', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME()), DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (29, 28, 30, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-028', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME()), DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (30, 29, 31, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -169, SYSUTCDATETIME()), DATEADD(SECOND, -169, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-029', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -169, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -178, SYSUTCDATETIME()), DATEADD(SECOND, -169, SYSUTCDATETIME())),
        (31, 30, 32, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -141, SYSUTCDATETIME()), DATEADD(SECOND, -141, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-030', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -116, SYSUTCDATETIME()), DATEADD(SECOND, -166, SYSUTCDATETIME()), DATEADD(SECOND, -166, SYSUTCDATETIME()), DATEADD(SECOND, -116, SYSUTCDATETIME())),
        (32, 31, 33, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -64, SYSUTCDATETIME()), DATEADD(SECOND, -64, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-031', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -39, SYSUTCDATETIME()), DATEADD(SECOND, -89, SYSUTCDATETIME()), DATEADD(SECOND, -89, SYSUTCDATETIME()), DATEADD(SECOND, -39, SYSUTCDATETIME())),
        (33, 32, 34, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -12, SYSUTCDATETIME()), DATEADD(SECOND, -12, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-032', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -9, SYSUTCDATETIME()), DATEADD(SECOND, -37, SYSUTCDATETIME()), DATEADD(SECOND, -37, SYSUTCDATETIME()), DATEADD(SECOND, -9, SYSUTCDATETIME())),
        (34, 33, 35, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-033', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME()), DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (35, 34, 36, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-034', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME()), DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (36, 35, 37, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -3, SYSUTCDATETIME()), DATEADD(SECOND, -3, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-035', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -3, SYSUTCDATETIME()), DATEADD(SECOND, -3, SYSUTCDATETIME()), DATEADD(SECOND, -3, SYSUTCDATETIME()), DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (37, 36, 38, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-036', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME()), DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (38, 37, 39, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-037', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME()), DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (39, 38, 40, N'APPROVED', N'Xin cấp giấy chứng nhận cơ sở đủ điều kiện ATTP cho các món đang bán.', 11, N'Chuyển Ban Quản lý ATTP thẩm định.', DATEADD(SECOND, 2, SYSUTCDATETIME()), DATEADD(SECOND, 2, SYSUTCDATETIME()), N'Ban Quản lý An toàn thực phẩm Đà Nẵng', N'ATTP-DN-2026-038', CAST(DATEADD(DAY, -18, SYSUTCDATETIME()) AS DATE), CAST(DATEADD(DAY, 1077, SYSUTCDATETIME()) AS DATE), N'Đã được cấp giấy chứng nhận.', 11, DATEADD(SECOND, 2, SYSUTCDATETIME()), DATEADD(SECOND, 2, SYSUTCDATETIME()), DATEADD(SECOND, 2, SYSUTCDATETIME()), DATEADD(SECOND, 2, SYSUTCDATETIME()));
    SET IDENTITY_INSERT FoodSafetyApplications OFF;

    INSERT INTO FoodSafetyApplicationItems (application_id, menu_item_id) VALUES
        (4, 13),
        (4, 14),
        (4, 15),
        (4, 16),
        (4, 17),
        (5, 18),
        (5, 19),
        (5, 20),
        (5, 21),
        (5, 22),
        (6, 23),
        (6, 24),
        (6, 25),
        (6, 26),
        (6, 27),
        (7, 28),
        (7, 29),
        (7, 30),
        (7, 31),
        (7, 32),
        (8, 33),
        (8, 34),
        (8, 35),
        (8, 36),
        (8, 37),
        (9, 38),
        (9, 39),
        (9, 40),
        (9, 41),
        (9, 42),
        (10, 43),
        (10, 44),
        (10, 45),
        (10, 46),
        (10, 47),
        (11, 48),
        (11, 49),
        (11, 50),
        (11, 51),
        (11, 52),
        (12, 53),
        (12, 54),
        (12, 55),
        (12, 56),
        (12, 57),
        (13, 58),
        (13, 59),
        (13, 60),
        (13, 61),
        (13, 62),
        (14, 63),
        (14, 64),
        (14, 65),
        (14, 66),
        (14, 67),
        (15, 68),
        (15, 69),
        (15, 70),
        (15, 71),
        (15, 72),
        (16, 73),
        (16, 74),
        (16, 75),
        (16, 76),
        (16, 77),
        (17, 78),
        (17, 79),
        (17, 80),
        (17, 81),
        (17, 82),
        (18, 83),
        (18, 84),
        (18, 85),
        (18, 86),
        (18, 87),
        (19, 88),
        (19, 89),
        (19, 90),
        (19, 91),
        (19, 92),
        (20, 93),
        (20, 94),
        (20, 95),
        (20, 96),
        (20, 97),
        (21, 98),
        (21, 99),
        (21, 100),
        (21, 101),
        (21, 102),
        (22, 103),
        (22, 104),
        (22, 105),
        (22, 106),
        (22, 107),
        (23, 108),
        (23, 109),
        (23, 110),
        (23, 111),
        (23, 112),
        (24, 113),
        (24, 114),
        (24, 115),
        (24, 116),
        (24, 117),
        (25, 118),
        (25, 119),
        (25, 120),
        (25, 121),
        (25, 122),
        (26, 123),
        (26, 124),
        (26, 125),
        (26, 126),
        (26, 127),
        (27, 128),
        (27, 129),
        (27, 130),
        (27, 131),
        (27, 132),
        (28, 133),
        (28, 134),
        (28, 135),
        (28, 136),
        (28, 137),
        (29, 138),
        (29, 139),
        (29, 140),
        (29, 141),
        (29, 142),
        (30, 143),
        (30, 144),
        (30, 145),
        (30, 146),
        (30, 147),
        (31, 148),
        (31, 149),
        (31, 150),
        (31, 151),
        (31, 152),
        (32, 153),
        (32, 154),
        (32, 155),
        (32, 156),
        (32, 157),
        (33, 158),
        (33, 159),
        (33, 160),
        (33, 161),
        (33, 162),
        (34, 163),
        (34, 164),
        (34, 165),
        (34, 166),
        (34, 167),
        (35, 168),
        (35, 169),
        (35, 170),
        (35, 171),
        (35, 172),
        (36, 173),
        (36, 174),
        (36, 175),
        (36, 176),
        (36, 177),
        (37, 178),
        (37, 179),
        (37, 180),
        (37, 181),
        (37, 182),
        (38, 183),
        (38, 184),
        (38, 185),
        (38, 186),
        (38, 187),
        (39, 188),
        (39, 189),
        (39, 190),
        (39, 191),
        (39, 192);

    SET IDENTITY_INSERT FoodSafetyEvidence ON;
    INSERT INTO FoodSafetyEvidence (evidence_id, application_id, evidence_type, file_url, uploaded_at) VALUES
        (5, 4, N'CERTIFICATE', N'/api/uploads/evidence/15/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81638, SYSUTCDATETIME())),
        (6, 5, N'CERTIFICATE', N'/api/uploads/evidence/16/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81634, SYSUTCDATETIME())),
        (7, 6, N'CERTIFICATE', N'/api/uploads/evidence/17/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81632, SYSUTCDATETIME())),
        (8, 7, N'CERTIFICATE', N'/api/uploads/evidence/18/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81630, SYSUTCDATETIME())),
        (9, 8, N'CERTIFICATE', N'/api/uploads/evidence/19/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81629, SYSUTCDATETIME())),
        (10, 9, N'CERTIFICATE', N'/api/uploads/evidence/20/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81626, SYSUTCDATETIME())),
        (11, 10, N'CERTIFICATE', N'/api/uploads/evidence/21/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81624, SYSUTCDATETIME())),
        (12, 11, N'CERTIFICATE', N'/api/uploads/evidence/22/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (13, 12, N'CERTIFICATE', N'/api/uploads/evidence/23/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (14, 13, N'CERTIFICATE', N'/api/uploads/evidence/24/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (15, 14, N'CERTIFICATE', N'/api/uploads/evidence/26/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71483, SYSUTCDATETIME())),
        (16, 15, N'CERTIFICATE', N'/api/uploads/evidence/27/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71473, SYSUTCDATETIME())),
        (17, 16, N'CERTIFICATE', N'/api/uploads/evidence/28/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71464, SYSUTCDATETIME())),
        (18, 17, N'CERTIFICATE', N'/api/uploads/evidence/29/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71459, SYSUTCDATETIME())),
        (19, 18, N'CERTIFICATE', N'/api/uploads/evidence/30/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71454, SYSUTCDATETIME())),
        (20, 19, N'CERTIFICATE', N'/api/uploads/evidence/31/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71448, SYSUTCDATETIME())),
        (21, 20, N'CERTIFICATE', N'/api/uploads/evidence/32/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71444, SYSUTCDATETIME())),
        (22, 21, N'CERTIFICATE', N'/api/uploads/evidence/33/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71439, SYSUTCDATETIME())),
        (23, 22, N'CERTIFICATE', N'/api/uploads/evidence/34/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71434, SYSUTCDATETIME())),
        (24, 23, N'CERTIFICATE', N'/api/uploads/evidence/35/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (25, 24, N'CERTIFICATE', N'/api/uploads/evidence/36/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -204, SYSUTCDATETIME())),
        (26, 25, N'CERTIFICATE', N'/api/uploads/evidence/37/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -189, SYSUTCDATETIME())),
        (27, 26, N'CERTIFICATE', N'/api/uploads/evidence/38/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -186, SYSUTCDATETIME())),
        (28, 27, N'CERTIFICATE', N'/api/uploads/evidence/39/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (29, 28, N'CERTIFICATE', N'/api/uploads/evidence/40/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (30, 29, N'CERTIFICATE', N'/api/uploads/evidence/41/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (31, 30, N'CERTIFICATE', N'/api/uploads/evidence/42/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -178, SYSUTCDATETIME())),
        (32, 31, N'CERTIFICATE', N'/api/uploads/evidence/43/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -166, SYSUTCDATETIME())),
        (33, 32, N'CERTIFICATE', N'/api/uploads/evidence/44/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -89, SYSUTCDATETIME())),
        (34, 33, N'CERTIFICATE', N'/api/uploads/evidence/45/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -37, SYSUTCDATETIME())),
        (35, 34, N'CERTIFICATE', N'/api/uploads/evidence/46/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (36, 35, N'CERTIFICATE', N'/api/uploads/evidence/47/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (37, 36, N'CERTIFICATE', N'/api/uploads/evidence/48/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (38, 37, N'CERTIFICATE', N'/api/uploads/evidence/49/0000000000000000000000000000c001.jpg', DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (39, 38, N'CERTIFICATE', N'/api/uploads/evidence/50/0000000000000000000000000000c001.jpg', DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (40, 39, N'CERTIFICATE', N'/api/uploads/evidence/51/0000000000000000000000000000c001.jpg', DATEADD(SECOND, 2, SYSUTCDATETIME()));
    SET IDENTITY_INSERT FoodSafetyEvidence OFF;

    SET IDENTITY_INSERT VendorComments ON;
    INSERT INTO VendorComments (comment_id, vendor_id, customer_user_id, rating, comment_text, created_at) VALUES
        (3, 5, 12, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -81637, SYSUTCDATETIME())),
        (4, 5, 13, 4, N'Đồ ăn ổn, đông giờ trưa nên chờ hơi lâu.', DATEADD(SECOND, -81637, SYSUTCDATETIME())),
        (5, 5, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -81637, SYSUTCDATETIME())),
        (6, 6, 12, 4, N'Đồ ăn ổn, đông giờ trưa nên chờ hơi lâu.', DATEADD(SECOND, -81634, SYSUTCDATETIME())),
        (7, 6, 13, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -81634, SYSUTCDATETIME())),
        (8, 6, 14, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -81634, SYSUTCDATETIME())),
        (9, 7, 12, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -81632, SYSUTCDATETIME())),
        (10, 7, 13, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -81632, SYSUTCDATETIME())),
        (11, 7, 14, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -81632, SYSUTCDATETIME())),
        (12, 8, 12, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -81630, SYSUTCDATETIME())),
        (13, 8, 13, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -81630, SYSUTCDATETIME())),
        (14, 8, 14, 4, N'Đồ ăn ổn, đông giờ trưa nên chờ hơi lâu.', DATEADD(SECOND, -81630, SYSUTCDATETIME())),
        (15, 9, 12, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -81628, SYSUTCDATETIME())),
        (16, 9, 13, 4, N'Đồ ăn ổn, đông giờ trưa nên chờ hơi lâu.', DATEADD(SECOND, -81628, SYSUTCDATETIME())),
        (17, 9, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -81628, SYSUTCDATETIME())),
        (18, 10, 12, 4, N'Đồ ăn ổn, đông giờ trưa nên chờ hơi lâu.', DATEADD(SECOND, -81626, SYSUTCDATETIME())),
        (19, 10, 13, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -81626, SYSUTCDATETIME())),
        (20, 10, 14, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -81626, SYSUTCDATETIME())),
        (21, 11, 12, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -81624, SYSUTCDATETIME())),
        (22, 11, 13, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -81624, SYSUTCDATETIME())),
        (23, 11, 14, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -81624, SYSUTCDATETIME())),
        (24, 12, 12, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (25, 12, 13, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (26, 12, 14, 4, N'Đồ ăn ổn, đông giờ trưa nên chờ hơi lâu.', DATEADD(SECOND, -81623, SYSUTCDATETIME())),
        (27, 13, 12, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (28, 13, 13, 4, N'Đồ ăn ổn, đông giờ trưa nên chờ hơi lâu.', DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (29, 13, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -81621, SYSUTCDATETIME())),
        (30, 14, 12, 4, N'Đồ ăn ổn, đông giờ trưa nên chờ hơi lâu.', DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (31, 14, 13, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (32, 14, 14, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -81619, SYSUTCDATETIME())),
        (33, 15, 12, 5, N'Ngon, giá hợp lý, chủ quán vui vẻ.', DATEADD(SECOND, -71480, SYSUTCDATETIME())),
        (34, 15, 13, 4, N'Đồ ăn ổn, giờ cao điểm hơi đông.', DATEADD(SECOND, -71480, SYSUTCDATETIME())),
        (35, 15, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -71479, SYSUTCDATETIME())),
        (36, 16, 12, 4, N'Đồ ăn ổn, giờ cao điểm hơi đông.', DATEADD(SECOND, -71472, SYSUTCDATETIME())),
        (37, 16, 13, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -71472, SYSUTCDATETIME())),
        (38, 16, 14, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -71472, SYSUTCDATETIME())),
        (39, 17, 12, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -71463, SYSUTCDATETIME())),
        (40, 17, 13, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -71463, SYSUTCDATETIME())),
        (41, 17, 14, 5, N'Vị đậm đà, sẽ quay lại.', DATEADD(SECOND, -71463, SYSUTCDATETIME())),
        (42, 18, 12, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -71458, SYSUTCDATETIME())),
        (43, 18, 13, 5, N'Vị đậm đà, sẽ quay lại.', DATEADD(SECOND, -71458, SYSUTCDATETIME())),
        (44, 18, 14, 5, N'Ngon, giá hợp lý, chủ quán vui vẻ.', DATEADD(SECOND, -71458, SYSUTCDATETIME())),
        (45, 19, 12, 5, N'Vị đậm đà, sẽ quay lại.', DATEADD(SECOND, -71453, SYSUTCDATETIME())),
        (46, 19, 13, 5, N'Ngon, giá hợp lý, chủ quán vui vẻ.', DATEADD(SECOND, -71453, SYSUTCDATETIME())),
        (47, 19, 14, 4, N'Đồ ăn ổn, giờ cao điểm hơi đông.', DATEADD(SECOND, -71453, SYSUTCDATETIME())),
        (48, 20, 12, 5, N'Ngon, giá hợp lý, chủ quán vui vẻ.', DATEADD(SECOND, -71448, SYSUTCDATETIME())),
        (49, 20, 13, 4, N'Đồ ăn ổn, giờ cao điểm hơi đông.', DATEADD(SECOND, -71448, SYSUTCDATETIME())),
        (50, 20, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -71448, SYSUTCDATETIME())),
        (51, 21, 12, 4, N'Đồ ăn ổn, giờ cao điểm hơi đông.', DATEADD(SECOND, -71443, SYSUTCDATETIME())),
        (52, 21, 13, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -71443, SYSUTCDATETIME())),
        (53, 21, 14, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -71443, SYSUTCDATETIME())),
        (54, 22, 12, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -71438, SYSUTCDATETIME())),
        (55, 22, 13, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -71438, SYSUTCDATETIME())),
        (56, 22, 14, 5, N'Vị đậm đà, sẽ quay lại.', DATEADD(SECOND, -71438, SYSUTCDATETIME())),
        (57, 23, 12, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -71434, SYSUTCDATETIME())),
        (58, 23, 13, 5, N'Vị đậm đà, sẽ quay lại.', DATEADD(SECOND, -71434, SYSUTCDATETIME())),
        (59, 23, 14, 5, N'Ngon, giá hợp lý, chủ quán vui vẻ.', DATEADD(SECOND, -71434, SYSUTCDATETIME())),
        (60, 24, 12, 5, N'Vị đậm đà, sẽ quay lại.', DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (61, 24, 13, 5, N'Ngon, giá hợp lý, chủ quán vui vẻ.', DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (62, 24, 14, 4, N'Đồ ăn ổn, giờ cao điểm hơi đông.', DATEADD(SECOND, -71432, SYSUTCDATETIME())),
        (63, 25, 12, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -203, SYSUTCDATETIME())),
        (64, 25, 13, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, -203, SYSUTCDATETIME())),
        (65, 25, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -202, SYSUTCDATETIME())),
        (66, 26, 12, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, -189, SYSUTCDATETIME())),
        (67, 26, 13, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -189, SYSUTCDATETIME())),
        (68, 26, 14, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -189, SYSUTCDATETIME())),
        (69, 27, 12, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -186, SYSUTCDATETIME())),
        (70, 27, 13, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -186, SYSUTCDATETIME())),
        (71, 27, 14, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, -186, SYSUTCDATETIME())),
        (72, 28, 12, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (73, 28, 13, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (74, 28, 14, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -184, SYSUTCDATETIME())),
        (75, 29, 12, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (76, 29, 13, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (77, 29, 14, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, -182, SYSUTCDATETIME())),
        (78, 30, 12, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (79, 30, 13, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (80, 30, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -180, SYSUTCDATETIME())),
        (81, 31, 12, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, -169, SYSUTCDATETIME())),
        (82, 31, 13, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -169, SYSUTCDATETIME())),
        (83, 31, 14, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -169, SYSUTCDATETIME())),
        (84, 32, 12, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -91, SYSUTCDATETIME())),
        (85, 32, 13, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -91, SYSUTCDATETIME())),
        (86, 32, 14, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, -91, SYSUTCDATETIME())),
        (87, 33, 12, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -39, SYSUTCDATETIME())),
        (88, 33, 13, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, -39, SYSUTCDATETIME())),
        (89, 33, 14, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -39, SYSUTCDATETIME())),
        (90, 34, 12, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, -8, SYSUTCDATETIME())),
        (91, 34, 13, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -8, SYSUTCDATETIME())),
        (92, 34, 14, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, -8, SYSUTCDATETIME())),
        (93, 35, 12, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (94, 35, 13, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (95, 35, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -7, SYSUTCDATETIME())),
        (96, 36, 12, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (97, 36, 13, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (98, 36, 14, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -5, SYSUTCDATETIME())),
        (99, 37, 12, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (100, 37, 13, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (101, 37, 14, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, -3, SYSUTCDATETIME())),
        (102, 38, 12, 4, N'Sạch sẽ, có bảng giá rõ ràng.', DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (103, 38, 13, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (104, 38, 14, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, -2, SYSUTCDATETIME())),
        (105, 39, 12, 5, N'Gần trường, tiện ghé giữa giờ học.', DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (106, 39, 13, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (107, 39, 14, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, 0, SYSUTCDATETIME())),
        (108, 40, 12, 5, N'Ngon, giá sinh viên, chủ quán vui vẻ.', DATEADD(SECOND, 2, SYSUTCDATETIME())),
        (109, 40, 13, 4, N'Đồ ăn ổn, giờ trưa hơi đông.', DATEADD(SECOND, 2, SYSUTCDATETIME())),
        (110, 40, 14, 5, N'Quét QR thấy giấy phép hợp lệ, yên tâm ăn.', DATEADD(SECOND, 2, SYSUTCDATETIME()));
    SET IDENTITY_INSERT VendorComments OFF;

    COMMIT;
END;
GO

-- Mau so 01 muc 4 for the street-food households above (registrations 11-46): "Dịch vụ ăn uống đường
-- phố" is coded 5610 (Nhà hàng và các dịch vụ ăn uống phục vụ lưu động) and is their main line.
UPDATE BusinessRegistrations SET business_line_code = '5610'
WHERE business_line = N'Dịch vụ ăn uống đường phố' AND business_line_code IS NULL;
INSERT INTO RegistrationBusinessLines (registration_id, line_code, line_name, is_main)
SELECT r.registration_id, '5610', r.business_line, 1
FROM BusinessRegistrations AS r
WHERE r.business_line = N'Dịch vụ ăn uống đường phố'
  AND NOT EXISTS (SELECT 1 FROM RegistrationBusinessLines AS l WHERE l.registration_id = r.registration_id);
GO

-- The open ATTP file (application 3, vendor 1) carries the full dossier of Điều 36
-- NĐ 15/2018/NĐ-CP, so the ward can forward it in the demo. Kept apart from the blocks above
-- because those insert evidence ids explicitly.
IF EXISTS (SELECT 1 FROM FoodSafetyApplications WHERE application_id = 3 AND vendor_id = 1)
   AND NOT EXISTS (SELECT 1 FROM FoodSafetyEvidence WHERE application_id = 3 AND evidence_type = 'APPLICATION_FORM')
BEGIN
    INSERT INTO FoodSafetyEvidence (application_id, evidence_type, file_url, uploaded_at) VALUES
        (3, 'APPLICATION_FORM',      '/api/uploads/evidence/5/0000000000000000000000000000ab07.pdf', DATEADD(HOUR, -5, SYSUTCDATETIME())),
        (3, 'BUSINESS_REGISTRATION', '/api/uploads/evidence/5/0000000000000000000000000000ab07.pdf', DATEADD(HOUR, -5, SYSUTCDATETIME())),
        (3, 'PREMISES_DESCRIPTION',  '/api/uploads/evidence/5/0000000000000000000000000000ab07.pdf', DATEADD(HOUR, -5, SYSUTCDATETIME())),
        (3, 'TRAINING',              '/api/uploads/evidence/5/0000000000000000000000000000ab07.pdf', DATEADD(HOUR, -5, SYSUTCDATETIME()));
END;
GO


/* ============================================================
   16. MORE STREETS THAT SUIT SIDEWALK VENDING, AND EVERY ZONE'S SLOT PLAN
   Three streets with wide sidewalks and steady foot traffic, laid on their OpenStreetMap
   centre lines: Trần Hưng Đạo on the east bank of the Hàn and Phạm Văn Đồng towards the
   beach (phường An Hải, officer 0983000003), and the Võ Nguyên Giáp beach park promenade
   (phường Ngũ Hành Sơn, officer 0983000014). Every slot is AVAILABLE; street features are
   kept clear of. Then every zone gets its street axis (centre line, start to end; side A
   is on the left) and how many positions each side of its slot plan shows.
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM PricingZones WHERE zone_id = 11)
   AND EXISTS (SELECT 1 FROM UserAccounts WHERE user_id = 11)
BEGIN
    BEGIN TRAN;

    SET IDENTITY_INSERT PricingZones ON;
    INSERT INTO PricingZones (zone_id, ward_unit_id, zone_name, price_per_day, available_from, available_to, created_by, zone_code, regulation_ref, segment_from, segment_to, application_deadline, price_display_unit, price_per_month, quarter_discount_percent, rental_mode, event_start_date, event_end_date, fee_legal_basis, area_half_width_meters) VALUES
        (11, 12, N'Đường Trần Hưng Đạo', 30000, '06:00:00', '22:00:00', 4, N'AH-THD', N'QĐ 0790/QĐ-UBND', N'Hướng cầu Rồng', N'Đầu cầu Sông Hàn (bờ đông)', CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'STANDARD', NULL, NULL, N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0),
        (12, 12, N'Đường Phạm Văn Đồng', 35000, '06:00:00', '23:00:00', 4, N'AH-PVD', N'QĐ 0790/QĐ-UBND', N'Đầu cầu Sông Hàn (bờ đông)', N'Hướng biển', CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'STANDARD', NULL, NULL, N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 22.0),
        (13, 14, N'Đường Võ Nguyên Giáp (ven biển)', 40000, '05:00:00', '22:00:00', 11, N'NHS-VNG', N'QĐ 2216/QĐ-UBND', N'Đầu tuyến phía nam', N'Hướng bắc', CAST(DATEADD(DAY, 60, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'STANDARD', NULL, NULL, N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố', 15.0);
    SET IDENTITY_INSERT PricingZones OFF;

    SET IDENTITY_INSERT ZoneFeeComponents ON;
    INSERT INTO ZoneFeeComponents (component_id, zone_id, component_name, calc_basis, unit_amount, sort_order, legal_basis) VALUES
        (31, 11, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 3000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (33, 11, N'Tiền đặt cọc', N'DEPOSIT', 500000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)'),
        (34, 12, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 3000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (36, 12, N'Tiền đặt cọc', N'DEPOSIT', 500000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)'),
        (37, 13, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 3000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (39, 13, N'Tiền đặt cọc', N'DEPOSIT', 500000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)');
    SET IDENTITY_INSERT ZoneFeeComponents OFF;

    SET IDENTITY_INSERT StreetFeatures ON;
    INSERT INTO StreetFeatures (feature_id, zone_id, feature_type, label, latitude, longitude, blocks_business, note) VALUES
        (10, 11, N'HYDRANT', N'Trụ nước chữa cháy', 16.069550, 108.228799, 1, N'Không được che chắn'),
        (11, 11, N'TREE', N'Cây xanh đô thị', 16.069842, 108.228942, 0, NULL),
        (12, 11, N'LIGHT_POLE', N'Cột đèn chiếu sáng', 16.069408, 108.228952, 0, NULL),
        (13, 11, N'BUS_STOP', N'Điểm dừng xe buýt', 16.070130, 108.228790, 1, N'Phạm vi 10 m mỗi bên'),
        (14, 12, N'TREE', N'Cây xanh đô thị', 16.072149, 108.233519, 0, NULL),
        (15, 12, N'TRANSFORMER', N'Tủ điện chiếu sáng', 16.071917, 108.233229, 1, N'Hành lang an toàn 2 m'),
        (16, 13, N'PARKING', N'Bãi xe máy công viên biển', 16.045301, 108.249167, 0, NULL),
        (17, 13, N'HYDRANT', N'Trụ nước chữa cháy', 16.045614, 108.249400, 1, N'Không được che chắn');
    SET IDENTITY_INSERT StreetFeatures OFF;

    SET IDENTITY_INSERT SidewalkSlots ON;
    INSERT INTO SidewalkSlots (slot_id, slot_code, zone_id, latitude, longitude, width_meters, length_meters, slot_status, source, has_power, has_water, has_trash_bin, business_category) VALUES
        (84, N'THD-01', 11, 16.069188, 108.228797, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (85, N'THD-02', 11, 16.069215, 108.228797, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (86, N'THD-03', 11, 16.069242, 108.228796, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'RETAIL'),
        (87, N'THD-04', 11, 16.069622, 108.228788, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (88, N'THD-05', 11, 16.069649, 108.228788, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (89, N'THD-06', 11, 16.069676, 108.228787, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'SERVICES'),
        (90, N'THD-07', 11, 16.069191, 108.228966, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (91, N'THD-08', 11, 16.069218, 108.228966, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (92, N'THD-09', 11, 16.069245, 108.228965, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'RETAIL'),
        (93, N'THD-10', 11, 16.069625, 108.228956, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (94, N'THD-11', 11, 16.069652, 108.228956, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (95, N'THD-12', 11, 16.069679, 108.228955, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'SERVICES'),
        (96, N'PVD-01', 12, 16.072059, 108.233754, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (97, N'PVD-02', 12, 16.072070, 108.233728, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (98, N'PVD-03', 12, 16.072081, 108.233703, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'RETAIL'),
        (99, N'PVD-04', 12, 16.072092, 108.233677, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (100, N'PVD-05', 12, 16.071744, 108.233610, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (101, N'PVD-06', 12, 16.071755, 108.233584, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'SERVICES'),
        (102, N'PVD-07', 12, 16.071766, 108.233559, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (103, N'PVD-08', 12, 16.071777, 108.233533, 2.0, 3.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (104, N'VNG-01', 13, 16.044942, 108.248891, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (105, N'VNG-02', 13, 16.044957, 108.248902, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (106, N'VNG-03', 13, 16.044971, 108.248913, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'RETAIL'),
        (107, N'VNG-04', 13, 16.044986, 108.248924, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (108, N'VNG-05', 13, 16.045347, 108.249214, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (109, N'VNG-06', 13, 16.045362, 108.249225, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'SERVICES'),
        (110, N'VNG-07', 13, 16.045376, 108.249236, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (111, N'VNG-08', 13, 16.045391, 108.249247, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE');
    SET IDENTITY_INSERT SidewalkSlots OFF;

    COMMIT;
END;
GO

-- The slot plan of every zone: one stretch of street each, and how many positions each side shows.
-- Bạch Đằng: its stalls stand in six clusters, so it has six stretches, one plan each.
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 1) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES
    (1, 16.072569, 108.224874, 16.072816, 108.224826, 5, 5, 1),
    (1, 16.072816, 108.224826, 16.073067, 108.224778, 2, 0, 2),
    (1, 16.073067, 108.224778, 16.073442, 108.224705, 1, 5, 3),
    (1, 16.073442, 108.224705, 16.073840, 108.224628, 7, 0, 4),
    (1, 16.073840, 108.224628, 16.074155, 108.224567, 1, 0, 5),
    (1, 16.074155, 108.224567, 16.074596, 108.224482, 5, 2, 6);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 2) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (2, 16.059661, 108.217061, 16.059383, 108.217083, 3, 4, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 4) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (4, 16.080576, 108.234349, 16.080507, 108.234909, 3, 3, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 5) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (5, 16.061934, 108.224248, 16.062258, 108.224248, 4, 3, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 6) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (6, 15.977966, 108.257869, 15.978048, 108.262729, 12, 11, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 7) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (7, 15.965591, 108.259592, 15.964837, 108.260062, 7, 7, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 8) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (8, 16.071174, 108.224010, 16.070506, 108.224047, 6, 6, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 9) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (9, 16.061813, 108.210797, 16.060802, 108.210890, 4, 8, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 10) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (10, 16.019530, 108.209971, 16.019748, 108.210759, 4, 8, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 11) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (11, 16.069135, 108.228883, 16.070184, 108.228865, 10, 10, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 12) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (12, 16.071881, 108.233730, 16.072121, 108.233169, 7, 7, 1);
IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 13) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (13, 16.044960, 108.248765, 16.045770, 108.249377, 0, 12, 1);
GO

/* ============================================================
   17. ĐÀ NẴNG NIGHT MARKETS (EVENT zones)
   The city's evening markets as EVENT zones: rented by the day, open 17:00-23:00, only
   between their own start and end dates (45 days from the day the seed runs). Stalls stand
   on the OpenStreetMap centre lines of their streets:
     Chợ đêm Sơn Trà on Mai Hắc Đế (ward 12 An Hải, officer 0983000003),
     Chợ đêm Helio on 2 Tháng 9 (ward 101 Hòa Cường, officer 0983000101, new here),
     Phố Tây An Thượng on An Thượng 2 (ward 14 Ngũ Hành Sơn, officer 0983000014).
   Every slot is AVAILABLE. Each zone gets its street axis and planned positions per side.
   ============================================================ */

IF NOT EXISTS (SELECT 1 FROM PricingZones WHERE zone_id = 14)
   AND EXISTS (SELECT 1 FROM PricingZones WHERE zone_id = 13)
BEGIN
    BEGIN TRAN;

    SET IDENTITY_INSERT UserAccounts ON;
    INSERT INTO UserAccounts (user_id, phone_number, password_hash, full_name, role_code, ward_unit_id, account_status, phone_verified_at, failed_login_count, lockout_until, created_at, updated_at, sanction_authority_title, avatar_url) VALUES
        (52, N'0983000101', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Đỗ Thị Thanh Hương', N'WARD_AUTHORITY', 101, N'ACTIVE', SYSUTCDATETIME(), 0, NULL, SYSUTCDATETIME(), NULL, N'Chủ tịch UBND Phường Hòa Cường', NULL);
    SET IDENTITY_INSERT UserAccounts OFF;

    SET IDENTITY_INSERT PenaltyFeeSchedules ON;
    INSERT INTO PenaltyFeeSchedules (penalty_schedule_id, ward_unit_id, violation_type, penalty_amount, effective_from, effective_to, created_by, created_at, legal_basis) VALUES
        (86, 101, N'BLOCK_EMERGENCY', 3000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (87, 101, N'BLOCK_PEDESTRIAN', 1000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (88, 101, N'EXPIRED_OR_INVALID_PERMIT', 12500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời lòng đường, vỉa hè không phép hoặc giấy phép hết giá trị/sai nội dung (khung 10.000.000 - 15.000.000đ)'),
        (89, 101, N'HYGIENE_LITTERING', 1500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), N'Nghị định 45/2022/NĐ-CP: vứt, thải, để rác thải sinh hoạt trên vỉa hè, lòng đường (khung 1.000.000 - 2.000.000đ)'),
        (90, 101, N'HYGIENE_VIOLATION', 1500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (91, 101, N'NO_PERMIT', 2000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (92, 101, N'NOISE_VIOLATION', 400000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (93, 101, N'OBSTRUCT_PUBLIC_ORDER', 4000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), N'Nghị định 144/2021/NĐ-CP: đổ rác, vật cản gây mất an ninh trật tự công cộng (khung 3.000.000 - 5.000.000đ)'),
        (94, 101, N'OUTSIDE_HOURS', 500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (95, 101, N'OUTSIDE_SLOT', 500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (96, 101, N'PERMIT_TAMPERING', 5000000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (97, 101, N'PRICE_ABOVE_POSTED', 7500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), N'Nghị định 87/2024/NĐ-CP, Điều 13, khoản 2: bán cao hơn giá niêm yết hàng hóa, dịch vụ do tổ chức, cá nhân định giá; buộc trả lại cho khách hàng số tiền đã thu cao hơn giá niêm yết (khoản 4 điểm b) (khung 5.000.000 - 10.000.000đ)'),
        (98, 101, N'PRICE_NOT_POSTED', 750000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), N'Nghị định 87/2024/NĐ-CP, Điều 13, khoản 1, điểm a: không niêm yết giá hàng hóa, dịch vụ bằng một trong các hình thức theo quy định của pháp luật; buộc niêm yết giá theo đúng quy định (khoản 4 điểm a) (khung 500.000 - 1.000.000đ)'),
        (99, 101, N'STREET_VENDING_RESTRICTED', 225000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), N'Nghị định 168/2024/NĐ-CP: bán hàng rong tại tuyến phố cấm (khung 200.000 - 250.000đ)'),
        (100, 101, N'UNAUTHORIZED_BUSINESS_USE', 2500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), N'Nghị định 168/2024/NĐ-CP: sử dụng trái phép lòng đường, vỉa hè để kinh doanh dịch vụ ăn uống, bày bán hàng hóa (khung 2.000.000 - 3.000.000đ)'),
        (101, 101, N'UNAUTHORIZED_TRANSFER', 2500000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL),
        (102, 101, N'WASTE_DISPOSAL', 750000, CAST(DATEADD(DAY, -1, SYSUTCDATETIME()) AS DATE), NULL, 52, SYSUTCDATETIME(), NULL);
    SET IDENTITY_INSERT PenaltyFeeSchedules OFF;

    SET IDENTITY_INSERT PricingZones ON;
    INSERT INTO PricingZones (zone_id, ward_unit_id, zone_name, price_per_day, available_from, available_to, created_by, zone_code, regulation_ref, segment_from, segment_to, application_deadline, price_display_unit, price_per_month, quarter_discount_percent, rental_mode, event_start_date, event_end_date, fee_legal_basis) VALUES
        (14, 12, N'Chợ đêm Sơn Trà (Mai Hắc Đế)', 50000, '17:00:00', '23:00:00', 4, N'AH-CDST', N'QĐ 0791/QĐ-UBND', N'Trần Hưng Đạo', N'Lý Nam Đế', CAST(DATEADD(DAY, 14, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'EVENT', CAST(SYSUTCDATETIME() AS DATE), CAST(DATEADD(DAY, 45, SYSUTCDATETIME()) AS DATE), N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố'),
        (15, 101, N'Chợ đêm Helio (đường 2 Tháng 9)', 60000, '17:00:00', '23:00:00', 52, N'HCU-HELIO', N'QĐ 0315/QĐ-UBND', N'Cổng Helio Center', N'Hướng cầu Tiên Sơn', CAST(DATEADD(DAY, 14, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'EVENT', CAST(SYSUTCDATETIME() AS DATE), CAST(DATEADD(DAY, 45, SYSUTCDATETIME()) AS DATE), N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố'),
        (16, 14, N'Phố Tây An Thượng (An Thượng 2)', 45000, '17:00:00', '23:00:00', 11, N'NHS-AT2', N'QĐ 2217/QĐ-UBND', N'Đầu phố An Thượng 2', N'Hướng biển Mỹ Khê', CAST(DATEADD(DAY, 14, SYSUTCDATETIME()) AS DATE), N'DAY', NULL, NULL, N'EVENT', CAST(SYSUTCDATETIME() AS DATE), CAST(DATEADD(DAY, 45, SYSUTCDATETIME()) AS DATE), N'Dữ liệu demo: Nghị quyết của HĐND thành phố quy định mức thu phí sử dụng tạm thời lòng đường, hè phố');
    SET IDENTITY_INSERT PricingZones OFF;

    SET IDENTITY_INSERT ZoneFeeComponents ON;
    INSERT INTO ZoneFeeComponents (component_id, zone_id, component_name, calc_basis, unit_amount, sort_order, legal_basis) VALUES
        (40, 14, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 5000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (42, 14, N'Tiền đặt cọc', N'DEPOSIT', 300000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)'),
        (43, 15, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 5000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (45, 15, N'Tiền đặt cọc', N'DEPOSIT', 300000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)'),
        (46, 16, N'Giá dịch vụ thu gom rác (thu hộ)', N'PER_DAY', 5000, 1, N'Dữ liệu demo: quyết định giá dịch vụ thu gom rác sinh hoạt của UBND thành phố (thu hộ đơn vị dịch vụ)'),
        (48, 16, N'Tiền đặt cọc', N'DEPOSIT', 300000, 3, N'Dữ liệu demo: quyết định của UBND phường về tiền đặt cọc bảo đảm hoàn trả mặt bằng (hoàn lại khi trả ô)');
    SET IDENTITY_INSERT ZoneFeeComponents OFF;

    SET IDENTITY_INSERT StreetFeatures ON;
    INSERT INTO StreetFeatures (feature_id, zone_id, feature_type, label, latitude, longitude, blocks_business, note) VALUES
        (18, 14, N'LIGHT_POLE', N'Cột đèn chiếu sáng', 16.061588, 108.230998, 0, NULL),
        (19, 14, N'HYDRANT', N'Trụ nước chữa cháy', 16.061618, 108.231446, 1, N'Không được che chắn'),
        (20, 14, N'PARKING', N'Bãi giữ xe chợ đêm', 16.061686, 108.231104, 0, NULL),
        (21, 15, N'BUS_STOP', N'Điểm dừng xe buýt Helio', 16.037043, 108.223925, 1, N'Phạm vi 10 m mỗi bên'),
        (22, 15, N'TREE', N'Cây xanh đô thị', 16.037440, 108.223877, 0, NULL),
        (23, 15, N'LIGHT_POLE', N'Cột đèn chiếu sáng', 16.036835, 108.223797, 0, NULL),
        (24, 16, N'LIGHT_POLE', N'Cột đèn chiếu sáng', 16.049361, 108.247268, 0, NULL),
        (25, 16, N'TREE', N'Cây xanh đô thị', 16.049172, 108.247241, 0, NULL);
    SET IDENTITY_INSERT StreetFeatures OFF;

    SET IDENTITY_INSERT SidewalkSlots ON;
    INSERT INTO SidewalkSlots (slot_id, slot_code, zone_id, latitude, longitude, width_meters, length_meters, slot_status, source, has_power, has_water, has_trash_bin, business_category) VALUES
        (112, N'CDST-01', 14, 16.061654, 108.230479, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (113, N'CDST-02', 14, 16.061655, 108.230498, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (114, N'CDST-03', 14, 16.061656, 108.230516, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (115, N'CDST-04', 14, 16.061658, 108.230535, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (116, N'CDST-05', 14, 16.061659, 108.230554, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (117, N'CDST-06', 14, 16.061662, 108.230600, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (118, N'CDST-07', 14, 16.061663, 108.230619, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (119, N'CDST-08', 14, 16.061664, 108.230638, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (120, N'CDST-09', 14, 16.061665, 108.230656, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (121, N'CDST-10', 14, 16.061667, 108.230675, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (122, N'CDST-11', 14, 16.061670, 108.230721, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (123, N'CDST-12', 14, 16.061671, 108.230740, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (124, N'CDST-13', 14, 16.061672, 108.230759, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (125, N'CDST-14', 14, 16.061673, 108.230777, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (126, N'CDST-15', 14, 16.061674, 108.230796, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (127, N'HELIO-01', 15, 16.036500, 108.223992, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (128, N'HELIO-02', 15, 16.036518, 108.223990, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (129, N'HELIO-03', 15, 16.036536, 108.223988, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (130, N'HELIO-04', 15, 16.036554, 108.223986, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (131, N'HELIO-05', 15, 16.036896, 108.223950, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (132, N'HELIO-06', 15, 16.036914, 108.223948, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (133, N'HELIO-07', 15, 16.036932, 108.223946, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (134, N'HELIO-08', 15, 16.036950, 108.223944, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (135, N'HELIO-09', 15, 16.037293, 108.223905, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (136, N'HELIO-10', 15, 16.037311, 108.223903, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (137, N'HELIO-11', 15, 16.037329, 108.223901, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (138, N'HELIO-12', 15, 16.037347, 108.223899, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (139, N'HELIO-13', 15, 16.036537, 108.223819, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (140, N'HELIO-14', 15, 16.036555, 108.223817, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (141, N'HELIO-15', 15, 16.036573, 108.223815, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (142, N'HELIO-16', 15, 16.036591, 108.223813, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (143, N'HELIO-17', 15, 16.036609, 108.223811, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (144, N'AT2-01', 16, 16.049643, 108.247181, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (145, N'AT2-02', 16, 16.049626, 108.247187, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (146, N'AT2-03', 16, 16.049608, 108.247192, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (147, N'AT2-04', 16, 16.049306, 108.247290, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (148, N'AT2-05', 16, 16.049289, 108.247296, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (149, N'AT2-06', 16, 16.049271, 108.247301, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (150, N'AT2-07', 16, 16.049564, 108.247109, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (151, N'AT2-08', 16, 16.049547, 108.247115, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (152, N'AT2-09', 16, 16.049529, 108.247120, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (153, N'AT2-10', 16, 16.049227, 108.247218, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (154, N'AT2-11', 16, 16.049210, 108.247224, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (155, N'AT2-12', 16, 16.049192, 108.247229, 2.0, 2.0, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE');
    SET IDENTITY_INSERT SidewalkSlots OFF;

    IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 14) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (14, 16.061597, 108.230436, 16.061668, 108.231555, 20, 20, 1);
    IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 15) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (15, 16.036438, 108.223915, 16.037634, 108.223781, 8, 16, 1);
    IF NOT EXISTS (SELECT 1 FROM ZoneStreetSegments WHERE zone_id = 16) INSERT INTO ZoneStreetSegments (zone_id, start_latitude, start_longitude, end_latitude, end_longitude, planned_slots_a, planned_slots_b, sort_order) VALUES (16, 16.049681, 108.247120, 16.048964, 108.247353, 9, 9, 1);

    COMMIT;
END;
GO

-- More free slots on the thinner demo streets (Hoàng Diệu, Ngô Quyền, phố đi bộ Bạch Đằng) and on the
-- two FPT streets, whose slots are all rented. Laid along the real sidewalks (OpenStreetMap street
-- geometry), on both sides, clear of junctions, hydrants and bus stops.
IF NOT EXISTS (SELECT 1 FROM SidewalkSlots WHERE slot_code = N'HD-04')
BEGIN
    BEGIN TRANSACTION;
    INSERT INTO SidewalkSlots (slot_code, zone_id, latitude, longitude, width_meters, length_meters, bearing_degrees, slot_status, source, has_power, has_water, has_trash_bin, business_category)
    SELECT v.slot_code, v.zone_id, v.latitude, v.longitude, v.width_meters, v.length_meters, v.bearing_degrees, v.slot_status, v.source, v.has_power, v.has_water, v.has_trash_bin, v.business_category
    FROM (VALUES
        (N'HD-04', 2, 16.059496, 108.217144, 2.0, 2.5, 179.47, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'HD-05', 2, 16.058756, 108.217155, 2.0, 2.5, 179.6, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'RETAIL'),
        (N'HD-06', 2, 16.058700, 108.217030, 2.0, 2.5, 179.6, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'GENERAL'),
        (N'HD-07', 2, 16.058733, 108.217155, 2.0, 2.5, 179.6, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'HD-08', 2, 16.058677, 108.217030, 2.0, 2.5, 179.6, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (N'HD-09', 2, 16.058711, 108.217155, 2.0, 2.5, 179.6, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'GENERAL'),
        (N'HD-10', 2, 16.058655, 108.217030, 2.0, 2.5, 179.6, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'NQ-03', 4, 16.080124, 108.234562, 2.0, 3.0, 42.87, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'NQ-04', 4, 16.080479, 108.234322, 2.0, 3.0, 42.7, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'RETAIL'),
        (N'NQ-05', 4, 16.080144, 108.234581, 2.0, 3.0, 42.87, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'NQ-06', 4, 16.080164, 108.234600, 2.0, 3.0, 42.87, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (N'NQ-07', 4, 16.080519, 108.234360, 2.0, 3.0, 42.7, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'NQ-08', 4, 16.080539, 108.234379, 2.0, 3.0, 42.7, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'RETAIL'),
        (N'NQ-09', 4, 16.080559, 108.234398, 2.0, 3.0, 42.7, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'NQ-10', 4, 16.080204, 108.234638, 2.0, 3.0, 42.87, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (N'BD-EV-04', 5, 16.062033, 108.224222, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-05', 5, 16.062051, 108.224222, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-06', 5, 16.062096, 108.224222, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'CRAFTS'),
        (N'BD-EV-07', 5, 16.062115, 108.224221, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-08', 5, 16.062133, 108.224221, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-09', 5, 16.062151, 108.224221, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'CRAFTS'),
        (N'BD-EV-10', 5, 16.062169, 108.224221, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'NKKN-17', 6, 15.978122, 108.260125, 2.0, 3.0, 89.14, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'NKKN-18', 6, 15.977883, 108.260227, 2.0, 3.0, 89, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'NKKN-19', 6, 15.978122, 108.260153, 2.0, 3.0, 89.14, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'NKKN-20', 6, 15.977883, 108.260255, 2.0, 3.0, 89, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'NKKN-21', 6, 15.978123, 108.260181, 2.0, 3.0, 89.14, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'NKKN-22', 6, 15.977884, 108.260283, 2.0, 3.0, 89, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'VTD-11', 7, 15.964923, 108.259843, 2.0, 3.0, 160.01, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'VTD-12', 7, 15.964898, 108.259852, 2.0, 3.0, 160.01, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'VTD-13', 7, 15.964863, 108.260089, 2.0, 3.0, 160.01, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'VTD-14', 7, 15.964456, 108.260008, 2.0, 3.0, 161.28, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'VTD-15', 7, 15.964838, 108.260098, 2.0, 3.0, 160.01, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'VTD-16', 7, 15.964430, 108.260017, 2.0, 3.0, 161.28, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        -- The rest of the two 40-stall markets by the Dragon Bridge.
        (N'BD-EV-11', 5, 16.062214, 108.224220, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-12', 5, 16.062232, 108.224220, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-13', 5, 16.062250, 108.224220, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (N'BD-EV-14', 5, 16.062268, 108.224220, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'RETAIL'),
        (N'BD-EV-15', 5, 16.062286, 108.224219, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-16', 5, 16.062332, 108.224219, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-17', 5, 16.062350, 108.224219, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-18', 5, 16.062368, 108.224219, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'CRAFTS'),
        (N'BD-EV-19', 5, 16.062386, 108.224218, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (N'BD-EV-20', 5, 16.062404, 108.224218, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-21', 5, 16.061980, 108.224288, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-22', 5, 16.061998, 108.224288, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-23', 5, 16.062016, 108.224288, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'CRAFTS'),
        (N'BD-EV-24', 5, 16.062034, 108.224288, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'RETAIL'),
        (N'BD-EV-25', 5, 16.062052, 108.224288, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-26', 5, 16.062097, 108.224287, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-27', 5, 16.062115, 108.224287, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-28', 5, 16.062133, 108.224287, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'CRAFTS'),
        (N'BD-EV-29', 5, 16.062151, 108.224286, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'RETAIL'),
        (N'BD-EV-30', 5, 16.062169, 108.224286, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-31', 5, 16.062215, 108.224286, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-32', 5, 16.062233, 108.224286, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-33', 5, 16.062251, 108.224285, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (N'BD-EV-34', 5, 16.062269, 108.224285, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'RETAIL'),
        (N'BD-EV-35', 5, 16.062287, 108.224285, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-36', 5, 16.062332, 108.224284, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-37', 5, 16.062350, 108.224284, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'BD-EV-38', 5, 16.062369, 108.224284, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'CRAFTS'),
        (N'BD-EV-39', 5, 16.062387, 108.224284, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (N'BD-EV-40', 5, 16.062405, 108.224284, 2.0, 2.0, 179.39, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-16', 14, 16.061677, 108.230843, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-17', 14, 16.061678, 108.230861, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'CDST-18', 14, 16.061680, 108.230880, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'CRAFTS'),
        (N'CDST-19', 14, 16.061681, 108.230899, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (N'CDST-20', 14, 16.061682, 108.230917, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'CDST-21', 14, 16.061546, 108.230486, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-22', 14, 16.061547, 108.230505, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-23', 14, 16.061548, 108.230524, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'CRAFTS'),
        (N'CDST-24', 14, 16.061549, 108.230542, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'RETAIL'),
        (N'CDST-25', 14, 16.061551, 108.230561, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-26', 14, 16.061553, 108.230608, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'CDST-27', 14, 16.061555, 108.230626, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-28', 14, 16.061556, 108.230645, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'CRAFTS'),
        (N'CDST-29', 14, 16.061557, 108.230664, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'RETAIL'),
        (N'CDST-30', 14, 16.061558, 108.230682, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-31', 14, 16.061561, 108.230729, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-32', 14, 16.061562, 108.230747, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'FOOD_BEVERAGE'),
        (N'CDST-33', 14, 16.061564, 108.230766, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'CRAFTS'),
        (N'CDST-34', 14, 16.061565, 108.230785, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'RETAIL'),
        (N'CDST-35', 14, 16.061566, 108.230803, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 1, 1, N'FOOD_BEVERAGE'),
        (N'CDST-36', 14, 16.061569, 108.230850, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-37', 14, 16.061570, 108.230869, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'FOOD_BEVERAGE'),
        (N'CDST-38', 14, 16.061571, 108.230887, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 1, 1, N'CRAFTS'),
        (N'CDST-39', 14, 16.061572, 108.230906, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 1, 0, 1, N'RETAIL'),
        (N'CDST-40', 14, 16.061574, 108.230925, 2.0, 2.0, 86.25, N'AVAILABLE', N'WARD_DEFINED', 0, 0, 1, N'FOOD_BEVERAGE')
    ) AS v(slot_code, zone_id, latitude, longitude, width_meters, length_meters, bearing_degrees, slot_status, source, has_power, has_water, has_trash_bin, business_category)
    WHERE NOT EXISTS (SELECT 1 FROM SidewalkSlots s WHERE s.slot_code = v.slot_code);

    -- The zone's stretch now spans every slot of the zone; the planned count per side is what stands there.
    UPDATE ZoneStreetSegments SET start_latitude = 16.059650, start_longitude = 108.217086, end_latitude = 16.058393, end_longitude = 108.217098, planned_slots_a = 5, planned_slots_b = 5 WHERE zone_id = 2 AND sort_order = 1;
    UPDATE ZoneStreetSegments SET start_latitude = 16.080249, start_longitude = 108.234382, end_latitude = 16.080800, end_longitude = 108.234913, planned_slots_a = 5, planned_slots_b = 5 WHERE zone_id = 4 AND sort_order = 1;
    UPDATE ZoneStreetSegments SET start_latitude = 16.061943, start_longitude = 108.224256, end_latitude = 16.062755, end_longitude = 108.224247, planned_slots_a = 20, planned_slots_b = 20 WHERE zone_id = 5 AND sort_order = 1;
    UPDATE ZoneStreetSegments SET start_latitude = 15.977968, start_longitude = 108.257878, end_latitude = 15.978044, end_longitude = 108.262720, planned_slots_a = 11, planned_slots_b = 11 WHERE zone_id = 6 AND sort_order = 1;
    UPDATE ZoneStreetSegments SET start_latitude = 15.965603, start_longitude = 108.259672, end_latitude = 15.964328, end_longitude = 108.260151, planned_slots_a = 7, planned_slots_b = 9 WHERE zone_id = 7 AND sort_order = 1;
    COMMIT;
END;
GO

/* ============================================================
   17b. EVERY ZONE'S OWN CENTRE LINE
   A zone made on the map gets its centre line from its two taps, and its stretches must stay
   inside the rectangle around it. The zones above were inserted without one, so the API let a
   new stretch go anywhere in the ward. Each gets the line through its stretches (first stretch's
   start to last stretch's end), carried on in the same direction up to 200 m past each end, so
   the ward can still draw more stretches along the street. A line stops short where its
   rectangle would leave the ward's boundary or come within 5 m of another zone's. Every seeded
   stretch and slot lies inside its zone's rectangle, and no two rectangles touch.
   Văn Tiến Dũng (zone 7) is not carried on: its street lies outside ward 14's boundary.
   Only zones still without a line are filled, so a rerun changes nothing.
   ============================================================ */

UPDATE PricingZones SET area_start_latitude = 16.070791, area_start_longitude = 108.225218, area_end_latitude = 16.076374, area_end_longitude = 108.224138 WHERE zone_id = 1 AND area_start_latitude IS NULL;  -- Bạch Đằng
UPDATE PricingZones SET area_start_latitude = 16.061459, area_start_longitude = 108.217069, area_end_latitude = 16.057217, area_end_longitude = 108.217109 WHERE zone_id = 2 AND area_start_latitude IS NULL;  -- Hoàng Diệu
UPDATE PricingZones SET area_start_latitude = 16.078926, area_start_longitude = 108.233107, area_end_latitude = 16.082123, area_end_longitude = 108.236188 WHERE zone_id = 4 AND area_start_latitude IS NULL;  -- Ngô Quyền
UPDATE PricingZones SET area_start_latitude = 16.060134, area_start_longitude = 108.224276, area_end_latitude = 16.064564, area_end_longitude = 108.224227 WHERE zone_id = 5 AND area_start_latitude IS NULL;  -- Phố đi bộ Bạch Đằng
UPDATE PricingZones SET area_start_latitude = 15.977939, area_start_longitude = 108.256009, area_end_latitude = 15.978073, area_end_longitude = 108.264589 WHERE zone_id = 6 AND area_start_latitude IS NULL;  -- Nam Kỳ Khởi Nghĩa
UPDATE PricingZones SET area_start_latitude = 15.965603, area_start_longitude = 108.259672, area_end_latitude = 15.964328, area_end_longitude = 108.260151 WHERE zone_id = 7 AND area_start_latitude IS NULL;  -- Văn Tiến Dũng
UPDATE PricingZones SET area_start_latitude = 16.072981, area_start_longitude = 108.223910, area_end_latitude = 16.068699, area_end_longitude = 108.224147 WHERE zone_id = 8 AND area_start_latitude IS NULL;  -- Trần Phú
UPDATE PricingZones SET area_start_latitude = 16.063615, area_start_longitude = 108.210631, area_end_latitude = 16.059000, area_end_longitude = 108.211056 WHERE zone_id = 9 AND area_start_latitude IS NULL;  -- Hàm Nghi
UPDATE PricingZones SET area_start_latitude = 16.019033, area_start_longitude = 108.208174, area_end_latitude = 16.020245, area_end_longitude = 108.212556 WHERE zone_id = 10 AND area_start_latitude IS NULL; -- Cách Mạng Tháng Tám
UPDATE PricingZones SET area_start_latitude = 16.067326, area_start_longitude = 108.228914, area_end_latitude = 16.071993, area_end_longitude = 108.228834 WHERE zone_id = 11 AND area_start_latitude IS NULL; -- Trần Hưng Đạo
UPDATE PricingZones SET area_start_latitude = 16.071149, area_start_longitude = 108.235440, area_end_latitude = 16.072853, area_end_longitude = 108.231459 WHERE zone_id = 12 AND area_start_latitude IS NULL; -- Phạm Văn Đồng
UPDATE PricingZones SET area_start_latitude = 16.043500, area_start_longitude = 108.247662, area_end_latitude = 16.047230, area_end_longitude = 108.250480 WHERE zone_id = 13 AND area_start_latitude IS NULL; -- Võ Nguyên Giáp
UPDATE PricingZones SET area_start_latitude = 16.061479, area_start_longitude = 108.228570, area_end_latitude = 16.061786, area_end_longitude = 108.233421 WHERE zone_id = 14 AND area_start_latitude IS NULL; -- Chợ đêm Sơn Trà
UPDATE PricingZones SET area_start_latitude = 16.034639, area_start_longitude = 108.224117, area_end_latitude = 16.039433, area_end_longitude = 108.223579 WHERE zone_id = 15 AND area_start_latitude IS NULL; -- Chợ đêm Helio
UPDATE PricingZones SET area_start_latitude = 16.051407, area_start_longitude = 108.246559, area_end_latitude = 16.047238, area_end_longitude = 108.247914 WHERE zone_id = 16 AND area_start_latitude IS NULL; -- Phố Tây An Thượng
GO

/* ============================================================
   18. BR-06 LOCK AND HEAD OFFICES (Bước 2)
   Derived from the rows above, so it holds whatever the sections inserted: every approved
   storefront household has its head office, and every live registration holds the
   identification numbers of its owner and members (RegistrationIdentityClaims), as the API
   keeps them. Each number is in one live registration only, so no file is left out.
   ============================================================ */

INSERT INTO BusinessLocations (registration_id, address, ward_unit_id, latitude, longitude, location_status, is_head_office, reviewed_by, reviewed_at)
SELECT r.registration_id, r.declared_address, r.ward_unit_id, r.address_latitude, r.address_longitude, 'ACTIVE', 1, r.reviewed_by, r.reviewed_at
FROM BusinessRegistrations AS r
WHERE r.registration_status = 'APPROVED' AND r.vendor_type = 'FIXED_STOREFRONT' AND r.declared_address IS NOT NULL
  AND NOT EXISTS (SELECT 1 FROM BusinessLocations AS l WHERE l.registration_id = r.registration_id AND l.is_head_office = 1);
GO

INSERT INTO RegistrationIdentityClaims (id_number, registration_id)
SELECT DISTINCT p.id_number, p.registration_id
FROM (SELECT LTRIM(RTRIM(r.id_number)) AS id_number, r.registration_id
      FROM BusinessRegistrations AS r
      WHERE r.registration_status NOT IN ('REJECTED','WITHDRAWN','TERMINATED')
      UNION
      SELECT LTRIM(RTRIM(m.id_number)), r.registration_id
      FROM BusinessRegistrationHouseholdMembers AS m
      JOIN BusinessRegistrations AS r ON r.registration_id = m.registration_id
      WHERE r.registration_status NOT IN ('REJECTED','WITHDRAWN','TERMINATED')) AS p
WHERE p.id_number IS NOT NULL AND p.id_number <> N''
  AND NOT EXISTS (SELECT 1 FROM RegistrationIdentityClaims AS c WHERE c.id_number = p.id_number);
GO


/* ============================================================
   Bước 5: who does what in the registration procedure (WardStaffFunctions).
   0983000001 (Phường Hải Châu) holds all three functions -- reception, specialist, approver;
   0983000004 is a second Hải Châu officer, specialist only, so a file there is reviewed by one
   officer and decided by another (the officer who wrote the opinion cannot decide it).
   Officers with no row (the other wards) hold all three, as before Bước 5.
   Same demo password as the other seeded accounts.
   ============================================================ */
IF NOT EXISTS (SELECT 1 FROM UserAccounts WHERE phone_number = N'0983000004')
   AND NOT EXISTS (SELECT 1 FROM UserAccounts WHERE user_id = 57)
   AND EXISTS (SELECT 1 FROM UserAccounts WHERE user_id = 2 AND phone_number = N'0983000001')
BEGIN
    SET IDENTITY_INSERT UserAccounts ON;
    INSERT INTO UserAccounts
        (user_id, phone_number, password_hash, full_name, role_code, ward_unit_id, account_status, phone_verified_at)
    VALUES
        (57, N'0983000004', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2',
             N'Phan Văn Đức', N'WARD_AUTHORITY', 10, N'ACTIVE', SYSUTCDATETIME());
    SET IDENTITY_INSERT UserAccounts OFF;
END;
GO

INSERT INTO WardStaffFunctions (account_id, function_code, assigned_by)
SELECT f.account_id, f.function_code, 1
FROM (VALUES (2, N'RECEPTION'), (2, N'SPECIALIST'), (2, N'APPROVER'), (57, N'SPECIALIST')) AS f(account_id, function_code)
WHERE EXISTS (SELECT 1 FROM UserAccounts AS u WHERE u.user_id = f.account_id AND u.role_code = N'WARD_AUTHORITY')
  AND NOT EXISTS (SELECT 1 FROM WardStaffFunctions AS w WHERE w.account_id = f.account_id AND w.function_code = f.function_code);
GO


/* ============================================================
   Bước 7: food safety mode of every seeded file -- what the API works out on each save:
   street food (itinerant, or a storefront of at most street_food_max_labor workers) signs the
   commitment, any other food business needs the certificate, the rest is NOT_APPLICABLE.
   ============================================================ */
UPDATE r SET food_safety_mode =
    CASE
        WHEN ISNULL(c.is_food_related, 0) = 0 THEN N'NOT_APPLICABLE'
        WHEN r.vendor_type = N'ITINERANT' OR ISNULL(r.labor_count, 1) <= ISNULL(p.street_food_max_labor, 3) THEN N'COMMITMENT'
        ELSE N'CERTIFICATE'
    END
FROM BusinessRegistrations AS r
OUTER APPLY (SELECT TOP 1 l.line_code FROM RegistrationBusinessLines AS l
             WHERE l.registration_id = r.registration_id AND l.is_main = 1) AS m
LEFT JOIN BusinessLineCatalog AS c ON c.code = COALESCE(m.line_code, r.business_line_code)
LEFT JOIN WardRegistrationPolicies AS p ON p.ward_unit_id = r.ward_unit_id
WHERE r.food_safety_mode IS NULL;
GO


/* ============================================================
   Bước 8: vendor levels 0-5. The ladder (VendorLevelDefinitions, what the API also falls back to),
   and one demo vendor at every level -- the data below is what makes the evaluator give each
   level, so the daily sweep leaves them where they are:
     level 0  vendor 44 (Quầy đồ chay)         a draft only, nothing verified
     level 1  vendor 4  (Gánh bún Minh Khôi)   CCCD confirmed by the ward, file still under review
     level 2  vendor 1  (Bánh mì & Xôi Cô Lan) approved, but 3 violations in 90 days (below level 3)
     level 3  vendor 2  (Xe nước ép Tám Ù)     approved, clean -- an inspection is scheduled
     level 3  vendor 17 (Cháo – Bánh canh)     inspection passed, public notice still running
     level 4  vendor 15 (Phở Bắc Hải Châu)     inspection passed, 7-day notice ended without objection
     level 5  vendor 16 (Bún chả – Nem nướng)  as level 4, approved 120 days ago, no violation
   ============================================================ */
INSERT INTO VendorLevelDefinitions (level, name, description, required_checks)
SELECT d.level, d.name, d.description, d.required_checks
FROM (VALUES
    (CAST(0 AS TINYINT), N'Tài khoản', N'Có tài khoản người bán đang hoạt động.', N'["ACCOUNT_ACTIVE"]'),
    (CAST(1 AS TINYINT), N'Xác minh danh tính', N'CCCD đã được cán bộ đối chiếu và còn hạn.', N'["IDENTITY_VERIFIED","ID_NOT_EXPIRED"]'),
    (CAST(2 AS TINYINT), N'Hồ sơ hộ kinh doanh đã duyệt', N'Được cấp Giấy chứng nhận đăng ký hộ kinh doanh; đủ điều kiện an toàn thực phẩm nếu bán đồ ăn.', N'["REGISTRATION_APPROVED","FOOD_SAFETY_OK"]'),
    (CAST(3 AS TINYINT), N'Đủ điều kiện thuê ô', N'Không nợ phạt quá hạn, vi phạm dưới ngưỡng.', N'["NO_OVERDUE_PENALTY","VIOLATIONS_BELOW_THRESHOLD"]'),
    (CAST(4 AS TINYINT), N'Đã kiểm tra thực địa', N'Phường kiểm tra thực địa đạt và đã niêm yết công khai không có phản đối.', N'["SITE_INSPECTION_PASSED","PUBLIC_NOTICE_CLEARED"]'),
    (CAST(5 AS TINYINT), N'Uy tín', N'Vận hành ổn định theo ngưỡng cấu hình, không vi phạm gần đây.', N'["OPERATING_DAYS","NO_RECENT_VIOLATIONS"]')
) AS d(level, name, description, required_checks)
WHERE NOT EXISTS (SELECT 1 FROM VendorLevelDefinitions AS x WHERE x.level = d.level);
GO

IF NOT EXISTS (SELECT 1 FROM VendorLevels)
   AND EXISTS (SELECT 1 FROM Vendors WHERE vendor_id IN (1, 2, 4, 15, 16, 17, 44))
BEGIN
    -- Level 1: the ward confirmed the CCCD of the file under review.
    UPDATE BusinessRegistrations
    SET identity_verified_by = 2, identity_verified_at = DATEADD(DAY, -1, SYSUTCDATETIME()),
        identity_verification_note = N'Đã đối chiếu CCCD bản chính tại bộ phận một cửa.'
    WHERE registration_id = 4 AND identity_verified_at IS NULL;

    -- Levels 3-5 (Hải Châu): CCCD confirmed and the street-food commitment signed.
    UPDATE BusinessRegistrations
    SET identity_verified_by = COALESCE(identity_verified_by, 2),
        identity_verified_at = COALESCE(identity_verified_at, DATEADD(DAY, -30, SYSUTCDATETIME())),
        food_safety_commitment_at = COALESCE(food_safety_commitment_at, DATEADD(DAY, -30, SYSUTCDATETIME()))
    WHERE registration_id IN (10, 21, 22, 23);

    -- Level 5: trading since 120 days ago (approved then; the level reads reviewed_at when no
    -- certificate was issued in the system -- certificate_issued_at needs a certificate_number,
    -- CK_BusinessRegistrations_Certificate).
    UPDATE BusinessRegistrations
    SET reviewed_at = DATEADD(DAY, -120, SYSUTCDATETIME())
    WHERE registration_id = 22;

    DECLARE @checklist NVARCHAR(200) = N'{"correctLocation":true,"correctBusinessLine":true,"hygiene":true,"walkwayClear":true}';
    DECLARE @i15 BIGINT, @i16 BIGINT, @i17 BIGINT;

    INSERT INTO SiteInspections (vendor_id, ward_unit_id, inspector_id, scheduled_at, done_at, result, checklist, photos, note, created_by)
    VALUES (15, 10, 2, DATEADD(DAY, -9, SYSUTCDATETIME()), DATEADD(DAY, -8, SYSUTCDATETIME()), N'PASS', @checklist, N'[]', N'Gánh phở đặt đúng vị trí, sạch sẽ.', 2);
    SET @i15 = SCOPE_IDENTITY();
    INSERT INTO SiteInspections (vendor_id, ward_unit_id, inspector_id, scheduled_at, done_at, result, checklist, photos, note, created_by)
    VALUES (16, 10, 2, DATEADD(DAY, -101, SYSUTCDATETIME()), DATEADD(DAY, -100, SYSUTCDATETIME()), N'PASS', @checklist, N'[]', NULL, 2);
    SET @i16 = SCOPE_IDENTITY();
    INSERT INTO SiteInspections (vendor_id, ward_unit_id, inspector_id, scheduled_at, done_at, result, checklist, photos, note, created_by)
    VALUES (17, 10, 2, DATEADD(DAY, -3, SYSUTCDATETIME()), DATEADD(DAY, -2, SYSUTCDATETIME()), N'PASS', @checklist, N'[]', NULL, 2);
    SET @i17 = SCOPE_IDENTITY();
    -- Vendor 2 is next: scheduled for tomorrow morning (the ward's "Lịch kiểm tra thực địa").
    INSERT INTO SiteInspections (vendor_id, ward_unit_id, scheduled_at, note, created_by)
    VALUES (2, 10, DATEADD(HOUR, 26, CAST(CAST(SYSUTCDATETIME() AS DATE) AS DATETIME2)), N'Kiểm tra tuyến xe nước ép lưu động.', 2);

    INSERT INTO PublicNotices (vendor_id, ward_unit_id, inspection_id, content, starts_at, ends_at, objections_count)
    VALUES
        (15, 10, @i15, N'Niêm yết công khai: hộ kinh doanh "HỘ KINH DOANH PHỞ BẮC HẢI CHÂU" đã được phường kiểm tra thực địa đạt và đề nghị công nhận cấp 4. Ý kiến phản đối gửi UBND phường trong 7 ngày.',
            DATEADD(DAY, -8, SYSUTCDATETIME()), DATEADD(DAY, -1, SYSUTCDATETIME()), 0),
        (16, 10, @i16, N'Niêm yết công khai: hộ kinh doanh "HỘ KINH DOANH BÚN CHẢ – NEM NƯỚNG HÀ THÀNH" đã được phường kiểm tra thực địa đạt và đề nghị công nhận cấp 4. Ý kiến phản đối gửi UBND phường trong 7 ngày.',
            DATEADD(DAY, -100, SYSUTCDATETIME()), DATEADD(DAY, -93, SYSUTCDATETIME()), 0),
        (17, 10, @i17, N'Niêm yết công khai: hộ kinh doanh "HỘ KINH DOANH CHÁO – BÁNH CANH TRẦN PHÚ" đã được phường kiểm tra thực địa đạt và đề nghị công nhận cấp 4. Ý kiến phản đối gửi UBND phường trong 7 ngày.',
            DATEADD(DAY, -2, SYSUTCDATETIME()), DATEADD(DAY, 5, SYSUTCDATETIME()), 0);

    INSERT INTO VendorLevels (vendor_id, current_level, updated_at)
    VALUES (44, 0, SYSUTCDATETIME()), (4, 1, SYSUTCDATETIME()), (1, 2, SYSUTCDATETIME()), (2, 3, SYSUTCDATETIME()),
           (17, 3, SYSUTCDATETIME()), (15, 4, SYSUTCDATETIME()), (16, 5, SYSUTCDATETIME());

    -- The history the vendors see: how each got there (vendor 1 fell back on its violations).
    INSERT INTO LevelEvents (vendor_id, from_level, to_level, reason_code, actor_id, created_at)
    VALUES
        (4, 0, 1, N'IDENTITY_VERIFIED', 2, DATEADD(DAY, -1, SYSUTCDATETIME())),
        (1, 0, 3, N'REGISTRATION_APPROVED', 2, DATEADD(DAY, -28, SYSUTCDATETIME())),
        (1, 3, 2, N'VIOLATIONS_OVER_THRESHOLD', NULL, DATEADD(DAY, -5, SYSUTCDATETIME())),
        (2, 0, 3, N'REGISTRATION_APPROVED', 2, DATEADD(DAY, -8, SYSUTCDATETIME())),
        (17, 0, 3, N'REGISTRATION_APPROVED', 2, DATEADD(DAY, -30, SYSUTCDATETIME())),
        (15, 0, 3, N'REGISTRATION_APPROVED', 2, DATEADD(DAY, -30, SYSUTCDATETIME())),
        (15, 3, 4, N'PUBLIC_NOTICE_CLEARED', NULL, DATEADD(DAY, -1, SYSUTCDATETIME())),
        (16, 0, 3, N'REGISTRATION_APPROVED', 2, DATEADD(DAY, -120, SYSUTCDATETIME())),
        (16, 3, 4, N'PUBLIC_NOTICE_CLEARED', NULL, DATEADD(DAY, -93, SYSUTCDATETIME())),
        (16, 4, 5, N'DAILY_REVIEW', NULL, DATEADD(DAY, -30, SYSUTCDATETIME()));
END;
GO

-- Prime slots (level 4 and above may apply): the first pitch of the busiest Hải Châu zones.
UPDATE SidewalkSlots SET is_prime = 1 WHERE slot_code IN (N'BD-01', N'BD-02', N'THD-01') AND is_prime = 0;
GO


/* ============================================================
   Bước 9: the procedures after the certificate (Mẫu số 2-6), in ward 10 (Hải Châu):
     registration 24 (Cà phê – Nước mía Cô Ba)  SUSPENDED: notified 3 days ago, resumes by itself in 10 days
     registration 21 (Phở Bắc Hải Châu)         one approved change (capital), so a version in
                                                  RegistrationHistory and "thay đổi lần thứ 1"
     registration 23 (Cháo – Bánh canh Trần Phú) a change of business line waiting at reception
   ============================================================ */
IF NOT EXISTS (SELECT 1 FROM RegistrationChangeRequests)
   AND EXISTS (SELECT 1 FROM BusinessRegistrations WHERE registration_id IN (21, 23, 24) AND registration_status = 'APPROVED')
BEGIN
    DECLARE @today DATE = CAST(SYSUTCDATETIME() AS DATE);
    DECLARE @from DATE = DATEADD(DAY, -3, @today), @to DATE = DATEADD(DAY, 10, @today);
    DECLARE @c21 BIGINT;

    INSERT INTO RegistrationChangeRequests (registration_id, kind, payload, status, ward_unit_id, receipt_number,
        requested_by, created_at, received_at, decided_at, decided_by)
    SELECT 24, N'SUSPEND',
        CONCAT(N'{"fromDate":"', CONVERT(CHAR(10), @from, 23), N'","toDate":"', CONVERT(CHAR(10), @to, 23), N'","reason":"Chủ hộ về quê chăm người nhà."}'),
        N'RECORDED', 10, N'DEMO-TĐ-24', v.user_id, DATEADD(DAY, -4, SYSUTCDATETIME()), DATEADD(DAY, -3, SYSUTCDATETIME()), DATEADD(DAY, -3, SYSUTCDATETIME()), 2
    FROM Vendors AS v WHERE v.vendor_id = 18;
    UPDATE BusinessRegistrations
    SET registration_status = 'SUSPENDED', suspended_from = @from, suspended_to = @to
    WHERE registration_id = 24;

    INSERT INTO RegistrationChangeRequests (registration_id, kind, payload, status, ward_unit_id, receipt_number, due_date,
        requested_by, created_at, received_at, decided_at, decided_by, decision_reason)
    SELECT 21, N'CHANGE',
        CONCAT(N'{"changes":[{"field":"capital","label":"Vốn kinh doanh","oldValue":"', FORMAT(COALESCE(r.capital_amount, 0), 'N0', 'vi-VN'),
               N'","newValue":"35.000.000"}],"input":{"capitalAmount":35000000},"reason":"Thêm gánh thứ hai."}'),
        N'APPROVED', 10, N'DEMO-TĐ-21', DATEADD(DAY, -17, @today), v.user_id,
        DATEADD(DAY, -21, SYSUTCDATETIME()), DATEADD(DAY, -20, SYSUTCDATETIME()), DATEADD(DAY, -18, SYSUTCDATETIME()), 2,
        N'Nội dung thay đổi phù hợp.'
    FROM BusinessRegistrations AS r JOIN Vendors AS v ON v.vendor_id = r.vendor_id WHERE r.registration_id = 21;
    SET @c21 = SCOPE_IDENTITY();
    INSERT INTO RegistrationHistory (registration_id, change_request_id, version, snapshot, created_by, created_at)
    SELECT r.registration_id, @c21, 1,
        (SELECT r.display_name, r.household_business_name, r.declared_address, r.ward_unit_id, r.business_line,
                r.business_line_code, r.capital_amount, r.id_number, r.household_business_code, r.certificate_number,
                0 AS certificate_change_count
         FOR JSON PATH, WITHOUT_ARRAY_WRAPPER),
        2, DATEADD(DAY, -18, SYSUTCDATETIME())
    FROM BusinessRegistrations AS r WHERE r.registration_id = 21;
    UPDATE BusinessRegistrations
    SET capital_amount = 35000000, certificate_change_count = 1, certificate_changed_at = DATEADD(DAY, -18, SYSUTCDATETIME())
    WHERE registration_id = 21;
    INSERT INTO RegistrationReviews (registration_id, change_request_id, step, officer_id, outcome, opinion, created_at)
    VALUES
        (21, @c21, N'RECEPTION', 2, N'COMPLETE', NULL, DATEADD(DAY, -20, SYSUTCDATETIME())),
        (21, @c21, N'REVIEW', 2, N'APPROVE', N'Vốn tăng phù hợp quy mô gánh hàng.', DATEADD(DAY, -19, SYSUTCDATETIME())),
        (21, @c21, N'DECISION', 2, N'APPROVE', N'Nội dung thay đổi phù hợp.', DATEADD(DAY, -18, SYSUTCDATETIME()));

    INSERT INTO RegistrationChangeRequests (registration_id, kind, payload, status, ward_unit_id, requested_by, created_at)
    SELECT 23, N'CHANGE',
        CONCAT(N'{"changes":[{"field":"businessLine","label":"Ngành, nghề kinh doanh","oldValue":"', STRING_ESCAPE(COALESCE(r.business_line, N''), 'json'),
               N'","newValue":"Bán cháo, bánh canh và nước giải khát"}],"input":{"businessLine":"Bán cháo, bánh canh và nước giải khát"},"reason":"Bán thêm nước giải khát."}'),
        N'SUBMITTED', 10, v.user_id, DATEADD(HOUR, -5, SYSUTCDATETIME())
    FROM BusinessRegistrations AS r JOIN Vendors AS v ON v.vendor_id = r.vendor_id
    WHERE r.registration_id = 23;
END;
GO


/* ============================================================
   Bước 10: consents and the post-audit.
     Every account that filed a registration consented to processing and ID photos (version
     2026-12), and to ethnicity when it gave one. Ward 10's post-audit list: registration 23
     waiting (PENDING), registration 21 checked and passed.
   ============================================================ */
IF NOT EXISTS (SELECT 1 FROM ConsentRecords)
BEGIN
    INSERT INTO ConsentRecords (account_id, purpose, consent_text_version, granted_at)
    SELECT v.user_id, p.purpose, N'2026-12', MIN(r.created_at)
    FROM BusinessRegistrations AS r
    JOIN Vendors AS v ON v.vendor_id = r.vendor_id
    CROSS JOIN (VALUES (N'REGISTRATION_PROCESSING'), (N'ID_IMAGE_STORAGE')) AS p(purpose)
    WHERE r.registration_status <> 'DRAFT'
    GROUP BY v.user_id, p.purpose;

    INSERT INTO ConsentRecords (account_id, purpose, consent_text_version, granted_at)
    SELECT v.user_id, N'ETHNICITY', N'2026-12', MIN(r.created_at)
    FROM BusinessRegistrations AS r
    JOIN Vendors AS v ON v.vendor_id = r.vendor_id
    WHERE r.registration_status <> 'DRAFT' AND r.owner_ethnicity IS NOT NULL
    GROUP BY v.user_id;
END;
GO

UPDATE BusinessRegistrations
SET post_audit_status = N'PENDING', post_audit_selected_at = DATEADD(DAY, -1, SYSUTCDATETIME())
WHERE registration_id = 23 AND registration_status = 'APPROVED' AND post_audit_status IS NULL;
UPDATE BusinessRegistrations
SET post_audit_status = N'PASSED', post_audit_selected_at = DATEADD(DAY, -8, SYSUTCDATETIME()),
    post_audit_by = 2, post_audit_at = DATEADD(DAY, -6, SYSUTCDATETIME()),
    post_audit_note = N'Đối chiếu thực tế khớp hồ sơ.'
WHERE registration_id = 21 AND registration_status = 'APPROVED' AND post_audit_status IS NULL;
GO


/* ============================================================
   Bước 11: accounts for demonstrating the five end-to-end scenarios
   (docs/testing/registration-e2e-scenarios.md).
   - 0983000005 holds RECEPTION only and 0983000006 holds APPROVER only (Hải Châu, ward 10), so
     each function can be shown on its own. 0983000004 (SPECIALIST only) is seeded in Bước 5.
   - 0905109001..0905109004 are vendors in Hải Châu with no registration yet: one per scenario
     1-4 (one live file per account, HKD-03). Scenario 5 uses 0905000103 or any of them.
   Same demo password as the other seeded accounts. Data only, no schema change.
   ============================================================ */
IF NOT EXISTS (SELECT 1 FROM UserAccounts WHERE phone_number IN (N'0983000005', N'0983000006', N'0905109001'))
   AND NOT EXISTS (SELECT 1 FROM UserAccounts WHERE user_id BETWEEN 58 AND 63)
   AND NOT EXISTS (SELECT 1 FROM Vendors WHERE vendor_id BETWEEN 45 AND 48)
   AND EXISTS (SELECT 1 FROM UserAccounts WHERE user_id = 57 AND phone_number = N'0983000004')
BEGIN
    BEGIN TRAN;

    SET IDENTITY_INSERT UserAccounts ON;
    INSERT INTO UserAccounts
        (user_id, phone_number, password_hash, full_name, role_code, ward_unit_id, account_status, phone_verified_at)
    VALUES
        (58, N'0983000005', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lê Thị Thu Hà',   N'WARD_AUTHORITY', 10, N'ACTIVE', SYSUTCDATETIME()),
        (59, N'0983000006', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Trần Văn Minh',   N'WARD_AUTHORITY', 10, N'ACTIVE', SYSUTCDATETIME()),
        (60, N'0905109001', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Nguyễn Văn An',   N'VENDOR',         10, N'ACTIVE', SYSUTCDATETIME()),
        (61, N'0905109002', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Trần Thị Bình',   N'VENDOR',         10, N'ACTIVE', SYSUTCDATETIME()),
        (62, N'0905109003', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Lê Văn Cường',    N'VENDOR',         10, N'ACTIVE', SYSUTCDATETIME()),
        (63, N'0905109004', N'$2a$12$JKEHknbT9p45.1ftBRU.tu8AydaqFuuPI4NTNUPRdnBbOlfviRTx2', N'Phạm Thị Dung',   N'VENDOR',         10, N'ACTIVE', SYSUTCDATETIME());
    SET IDENTITY_INSERT UserAccounts OFF;

    SET IDENTITY_INSERT Vendors ON;
    INSERT INTO Vendors (vendor_id, user_id) VALUES (45, 60), (46, 61), (47, 62), (48, 63);
    SET IDENTITY_INSERT Vendors OFF;

    INSERT INTO WardStaffFunctions (account_id, function_code, assigned_by)
    VALUES (58, N'RECEPTION', 1), (59, N'APPROVER', 1);

    COMMIT;
END;
GO

/* ============================================================
   19. COMPLAINTS, TREASURY REFUNDS AND TWO-STEP REVOCATION (council scenario)
   Phường Hải Châu (officer 0983000001) and household Phạm Thị Lan (vendor 1, 0905000101):
     - Complaint 1: SUBMITTED yesterday against penalty 1 (500 000 đ, already paid). The
       chairman accepts it (thụ lý) and resolves it; resolved as ANNULLED it creates the refund
       the household then follows: its account -> the ward's Lệnh hoàn trả -> the State Treasury
       -> the household's confirmation. StreetBiz never holds the money.
       Penalty 2 (unpaid) is left for a complaint filed live from the vendor screens.
     - Revocation 1: NOTICED today on contract 10 (BD-02) for lending the slot to someone else
       (contract Điều 6 khoản 3 điểm a), explanation in writing: the household has 5 working days
       to explain before the chairman decides or withdraws it. Contract 10's schedule (section
       15) is still unpaid, so its settlement shows the periods already begun as owed and no
       deposit to return. The preview on permit 1 (contract 1) shows a paid deposit with the
       overdue fee taken off it; a fine never is. Permit 2 with kind PUBLIC_INTEREST shows the
       unused days of the current period refunded.
     - Report 6 (section 9) is the NOT_CONFIRMED one on the follow-up inspection list.
   acceptance_due_on and explanation_due_on are written as calendar days (no holiday table
   here), as VendorReports.due_at is in section 9. Ids are left to IDENTITY: this runs after
   section 15, whose permits take ids from 3.
   ============================================================ */

-- Contracts 3, 10 and 13 are active but were seeded without a permit: a vendor with an
-- active contract must hold one (patrol scan, QR page, revocation all start from it).
-- Each permit is issued when its contract was signed. The SEED-PERMIT- placeholders are
-- signed by setup-local-db.ps1 like the others.
INSERT INTO DigitalPermits (contract_id, qr_payload, permit_status, issued_at)
SELECT c.contract_id,
       CONCAT('SEED-PERMIT-CONTRACT-', c.contract_id, '-DO-NOT-SCAN'),
       'ACTIVE',
       c.created_at
FROM RentalContracts c
WHERE c.contract_id IN (3, 10, 13)
  AND c.contract_status = 'ACTIVE'
  AND NOT EXISTS (SELECT 1 FROM DigitalPermits p WHERE p.contract_id = c.contract_id);
GO

IF NOT EXISTS (SELECT 1 FROM SanctionComplaints)
   AND EXISTS (SELECT 1 FROM Penalties WHERE penalty_id = 1 AND penalty_status = 'PAID')
BEGIN
    DECLARE @todayVn DATE = CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE);
    INSERT INTO SanctionComplaints
        (target_type, penalty_id, vendor_id, filed_by, ward_unit_id, decision_date, content,
         requested_outcome, complaint_status, submitted_at, acceptance_due_on)
    SELECT 'PENALTY', p.penalty_id, 1, 5, 10, CAST(DATEADD(HOUR, 7, p.created_at) AS DATE),
        N'Tôi không bày hàng lấn sang ô bên cạnh. Hôm đó ô BD-02 bên cạnh trống, xe chở hàng của chợ dừng sát ô của tôi '
        + N'nên cán bộ nhìn nhầm. Đề nghị hủy quyết định xử phạt và hoàn lại 500.000đ tôi đã nộp.',
        'ANNUL', 'SUBMITTED', DATEADD(DAY, -1, SYSUTCDATETIME()), DATEADD(DAY, 8, @todayVn)
    FROM Penalties p WHERE p.penalty_id = 1;

    INSERT INTO Notifications (user_id, notification_type, title, body, related_entity_type, related_entity_id, is_read, sent_at)
    SELECT 2, 'SANCTION_COMPLAINT', N'Đơn khiếu nại mới',
        N'Hộ kinh doanh Phạm Thị Lan khiếu nại quyết định xử phạt (lấn sang ô bên cạnh). Xem xét thụ lý trước hết ngày '
        + FORMAT(c.acceptance_due_on, 'dd/MM/yyyy') + N' (7 ngày làm việc, Điều 27 Luật Khiếu nại).',
        'SanctionComplaint', c.complaint_id, 0, c.submitted_at
    FROM SanctionComplaints c WHERE c.penalty_id = 1;
END;
GO

IF NOT EXISTS (SELECT 1 FROM PermitRevocations)
   AND EXISTS (SELECT 1 FROM DigitalPermits WHERE contract_id = 10 AND permit_status = 'ACTIVE')
BEGIN
    DECLARE @todayVn DATE = CAST(SWITCHOFFSET(SYSDATETIMEOFFSET(), '+07:00') AS DATE);
    INSERT INTO PermitRevocations
        (contract_id, permit_id, ward_unit_id, revocation_kind, grounds, legal_basis, based_on_threshold,
         revocation_status, noticed_by, noticed_at, explanation_method, explanation_due_on)
    SELECT 10, d.permit_id, 10, 'VIOLATION',
        N'Biên bản kiểm tra ngày ' + FORMAT(DATEADD(DAY, -2, @todayVn), 'dd/MM/yyyy') + N' ghi nhận người khác (không phải chủ hộ) '
        + N'bán hàng tại ô BD-02 và cho biết được chủ hộ cho mượn ô, khi chưa được phường chấp thuận.',
        N'Điều 6 khoản 3 điểm a và khoản 4 Hợp đồng thuê ô vỉa hè', 0,
        'NOTICED', 2, SYSUTCDATETIME(), 'WRITTEN', DATEADD(DAY, 7, @todayVn)
    FROM DigitalPermits d WHERE d.contract_id = 10 AND d.permit_status = 'ACTIVE';

    INSERT INTO Notifications (user_id, notification_type, title, body, related_entity_type, related_entity_id, is_read, sent_at)
    SELECT 5, 'PERMIT_REVOCATION', N'Thông báo dự kiến thu hồi ô',
        N'UBND phường dự kiến thu hồi giấy phép ô BD-02 (do vi phạm điều kiện sử dụng ô). Bạn có quyền giải trình bằng văn bản '
        + N'đến hết ngày ' + FORMAT(r.explanation_due_on, 'dd/MM/yyyy') + N' ở mục Thu hồi ô.',
        'PermitRevocation', r.revocation_id, 0, r.noticed_at
    FROM PermitRevocations r WHERE r.contract_id = 10;
END;
GO

-- Item 3 of the biên bản ("Quy định tại") and the second "Căn cứ" of the decision come from
-- PenaltyFeeSchedules.legal_basis: no seeded rate may leave it empty, whichever block added it.
UPDATE r
SET legal_basis = b.legal_basis
FROM PenaltyFeeSchedules r
JOIN (VALUES
    ('NO_PERMIT',             N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời một phần vỉa hè để kinh doanh mà không có giấy phép'),
    ('OUTSIDE_SLOT',          N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời vỉa hè vượt quá phạm vi, diện tích ghi trong giấy phép'),
    ('OUTSIDE_HOURS',         N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời vỉa hè không đúng thời gian ghi trong giấy phép'),
    ('BLOCK_PEDESTRIAN',      N'Nghị định 168/2024/NĐ-CP: chiếm dụng phần vỉa hè dành cho người đi bộ'),
    ('BLOCK_EMERGENCY',       N'Nghị định 106/2025/NĐ-CP: cản trở lối thoát nạn, che khuất trụ nước chữa cháy'),
    ('HYGIENE_VIOLATION',     N'Nghị định 115/2018/NĐ-CP (sửa đổi, bổ sung bởi Nghị định 124/2021/NĐ-CP): vi phạm điều kiện bảo đảm an toàn thực phẩm trong kinh doanh thức ăn đường phố'),
    ('WASTE_DISPOSAL',        N'Nghị định 45/2022/NĐ-CP: xả nước thải, đổ rác thải không đúng nơi quy định'),
    ('NOISE_VIOLATION',       N'Nghị định 144/2021/NĐ-CP: gây tiếng động lớn, ồn ào làm ảnh hưởng đến sự yên tĩnh chung'),
    ('UNAUTHORIZED_TRANSFER', N'Nghị định 168/2024/NĐ-CP: sử dụng tạm thời vỉa hè không đúng nội dung giấy phép (người sử dụng không phải người được cấp phép)'),
    ('PERMIT_TAMPERING',      N'Nghị định 144/2021/NĐ-CP: sử dụng giấy phép giả hoặc đã bị thu hồi')
) AS b(violation_type, legal_basis) ON b.violation_type = r.violation_type
WHERE r.legal_basis IS NULL;
GO

/* ============================================================
   Summary
   ============================================================ */
-- The official name (Mẫu số 1) of every household business: "HỘ KINH DOANH " + its name in capitals.
-- The API derives it the same way on every save; a seller's file (EXEMPT_ITINERANT) has none.
UPDATE BusinessRegistrations
SET household_business_name = N'HỘ KINH DOANH ' + UPPER(LTRIM(RTRIM(display_name)))
WHERE entry_route <> 'EXEMPT_ITINERANT' AND household_business_name IS NULL;
GO

SELECT
    (SELECT COUNT(*) FROM UserAccounts)           AS [accounts],
    (SELECT COUNT(*) FROM Vendors)                AS [vendors],
    (SELECT COUNT(*) FROM PricingZones)           AS [zones],
    (SELECT COUNT(*) FROM SidewalkSlots)          AS [slots],
    (SELECT COUNT(*) FROM BusinessRegistrations)  AS [registrations],
    (SELECT COUNT(*) FROM RegistrationEvidence)   AS [evidence],
    (SELECT COUNT(*) FROM RentalContracts)        AS [contracts],
    (SELECT COUNT(*) FROM DigitalPermits)         AS [permits],
    (SELECT COUNT(*) FROM FeeScheduleItems)       AS [fee_items],
    (SELECT COUNT(*) FROM Invoices)               AS [invoices],
    (SELECT COUNT(*) FROM Violations)             AS [violations],
    (SELECT COUNT(*) FROM Penalties)              AS [penalties],
    (SELECT COUNT(*) FROM PaymentTransactions)    AS [payments],
    (SELECT COUNT(*) FROM PaymentCallbackEvents)  AS [callbacks],
    (SELECT COUNT(*) FROM Storefronts)            AS [storefronts],
    (SELECT COUNT(*) FROM MenuItems)              AS [menu_items],
    (SELECT COUNT(*) FROM MenuItemPriceHistory)   AS [price_history],
    (SELECT COUNT(*) FROM VendorReports)          AS [vendor_reports],
    (SELECT COUNT(*) FROM SanctionComplaints)     AS [complaints],
    (SELECT COUNT(*) FROM PermitRevocations)      AS [revocations],
    (SELECT COUNT(*) FROM Orders)                 AS [orders],
    (SELECT COUNT(*) FROM SlotTransferRequests)   AS [transfers],
    (SELECT COUNT(*) FROM Notifications)          AS [notifications],
    (SELECT COUNT(*) FROM TaxPolicies)            AS [tax_policies],
    (SELECT COUNT(*) FROM RevenueEntries)         AS [revenue_entries];

SELECT registration_status, COUNT(*) AS [count]
FROM BusinessRegistrations GROUP BY registration_status ORDER BY registration_status;
GO

SET NOEXEC OFF;
GO
