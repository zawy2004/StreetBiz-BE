# Database

StreetBizDB is **database-first**. The schema is a hand-written T-SQL script, EF Core
maps onto it, and the API never creates or changes it.

The whole database is built from exactly **two scripts** in `db/`:

| Script | Contains |
| --- | --- |
| `db/StreetBiz_SQL_Server.sql` | Schema (tables, triggers, views, every CHECK constraint), reference data (roles, Đà Nẵng's 94 commune-level units, violation catalogue) and the `__EFMigrationsHistory` stamp |
| `db/StreetBiz_Demo_Seed.sql` | Demo accounts and a full demo scenario. Development only |

Nothing else creates or alters the database: no delta scripts, no per-feature seed
files, no upgrade scripts, no SQL under `docs/`. The one-off upgrades written in October and
November 2026 (94 wards, demo ward names, guest vendor reports, slot bearing, surveyed demo
slot positions) are folded into these two files and were removed: a database built from them
already has every change, and the production database matches the schema file object for
object. A database built before those changes is rebuilt (below); it is not patched.

## Build a local database

Stop the API first (an open connection blocks `DROP DATABASE`), then:

~~~powershell
# LocalDB (default)
powershell -ExecutionPolicy Bypass -File scripts/setup-local-db.ps1 -Recreate

# SQL Server in Docker (docker-compose.yml, port 1433)
powershell -ExecutionPolicy Bypass -File scripts/setup-local-db.ps1 `
  -Server "localhost,1433" -SqlUser sa -SqlPassword "<SQLSERVER_SA_PASSWORD>" -AllowNonLocalDb -Recreate
~~~

The script creates the database, applies the schema, then the demo seed (skip it with
`-SkipDemoSeed`), and writes the placeholder evidence files the seeded registrations
point at. Last, it signs the seed's placeholder permits with this machine's
`Permit:SigningKey` (`dotnet run -- --sign-demo-permits`, Development only), so their QR codes
verify as soon as the database is built: a real permit token cannot be checked in, because the
key differs on every machine. Without a key it warns and the permits stay unscannable; set
`Permit:SigningKey` with `dotnet user-secrets` and run that command again with the API stopped. Without `-Recreate` it refuses to touch a database that already has tables.
Both scripts must run on an empty database; the schema file is not an upgrade script.

Point the API at it with `STREETBIZ_DB_CONNECTION` (or `ConnectionStrings:StreetBizDB`).
Never run the demo seed against a shared or production database.

## Changing the database

This is the rule for everyone working in this repo:

1. Edit the `CREATE TABLE` / constraint / index **in `db/StreetBiz_SQL_Server.sql`**.
   Do not write an `ALTER` script, a patch, a "fix" script or a feature-specific `.sql`
   file, and do not put SQL under `docs/`. A change that lives in a side file is
   invisible to the next person who builds a database.
2. If demo data is affected, update `db/StreetBiz_Demo_Seed.sql` in the same change,
   putting each value in the `INSERT` of its row (no `UPDATE` afterwards to patch
   rows the same script just created). New reference data (a role, a ward, a
   violation type) goes in section 10 of the schema file instead. Seed rows that need
   an account must use the demo accounts below; never invent a password hash (see the
   last section).
3. Update the EF model to match: the scaffolded types in
   `src/StreetBiz.Infrastructure/Persistence/ScaffoldedModels` and
   `StreetBizDbContext.cs` (hand-edit, or re-scaffold and review the diff). The
   Infrastructure tests build their SQLite schema from this model.
4. Verify on an empty database: `scripts/setup-local-db.ps1 -Recreate`, then run the
   tests and start the API.
5. In the PR, tell the team they must rebuild their local database.

Keep the seed idempotent (guard each block) so re-running it is harmless.

## Demo data

Created by `db/StreetBiz_Demo_Seed.sql`. **Every password is `Password123!`** (it meets
BR-59). Stored as BCrypt work-factor-12 hashes.

| # | Phone | Role | Ward | Purpose |
| --- | --- | --- | --- | --- |
| 1 | `0900000001` | PLATFORM_ADMIN | none | Platform administration (ADM-xx) |
| 2 | `0983000001` | WARD_AUTHORITY | 10 Hải Châu | Reviews (REG/WARD-xx). `scripts/e2e-auth-onboarding.sh` signs in as this account |
| 3 | `0983000002` | WARD_AUTHORITY | 11 Thanh Khê | Ward isolation checks: another ward's records return 404 |
| 4 | `0983000003` | WARD_AUTHORITY | 12 An Hải | Third officer |
| 5 | `0905000101` | VENDOR | 10 | Approved household (registration 1) with contract, permit, fee schedule, storefront and two business locations (head office + 45 Bạch Đằng) |
| 6 | `0905000102` | VENDOR | 10 | Approved registration 10 with no contract: the natural receiver of a slot transfer |
| 7 | `0905000103` | VENDOR | 11 | **No registration**: free to walk the registration wizard from step 0 (BR-06) |
| 8 | `0905000104` | VENDOR | 10 | UNDER_REVIEW (4), plus ended files REJECTED (6) and WITHDRAWN (7) |
| 9 | `0905000201` | CUSTOMER | 10 | Has a completed order and a rejected one |
| 10 | `0905000202` | CUSTOMER | 12 | Has an order ready for pickup and one awaiting payment |
| 53 | `0905000105` | VENDOR | 10 | SUBMITTED with full evidence (registration 2): ready for the ward to decide |
| 54 | `0905000106` | VENDOR | 11 | SUBMITTED with no evidence (registration 3): shows the approval blocker (BR-07) |
| 55 | `0905000107` | VENDOR | 10 | MORE_INFORMATION_REQUIRED (registration 5) |
| 56 | `0905000108` | VENDOR | 10 | DRAFT (registration 8). Vendor level 0 |
| 26 | `0905100001` | VENDOR | 10 | Approved change of registration 21 (Bước 9). Vendor level 4 |
| 27 | `0905100002` | VENDOR | 10 | Registration 22. Vendor level 5 |
| 28 | `0905100003` | VENDOR | 10 | Change pending on registration 23 (Bước 9). Vendor level 3 |
| 29 | `0905100004` | VENDOR | 10 | SUSPENDED registration 24 (Bước 9) |
| 57 | `0983000004` | WARD_AUTHORITY | 10 | SPECIALIST function only (Bước 5) |
| 58 | `0983000005` | WARD_AUTHORITY | 10 | RECEPTION function only (Bước 11) |
| 59 | `0983000006` | WARD_AUTHORITY | 10 | APPROVER function only (Bước 11) |
| 60–63 | `0905109001`..`0905109004` | VENDOR | 10 | No registration: one per end-to-end scenario 1–4 (Bước 11, [docs/testing/registration-e2e-scenarios.md](testing/registration-e2e-scenarios.md)) |

Ward functions (`WardStaffFunctions`): `0983000001` holds RECEPTION, SPECIALIST and APPROVER;
`0983000004`, `0983000005` and `0983000006` hold one each. Officers of the other wards have no row
and hold all three. Vendor levels (`VendorLevels`): 0 `0905000108`, 1 `0905000104`, 2 `0905000101`,
3 `0905000102` and `0905100003`, 4 `0905100001`, 5 `0905100002`.

Registrations 1..8 and 10 cover every status in `CK_BusinessRegistrations_Status` except
TERMINATED, so the ward queue, the vendor tracking list and every status chip have a live example
(1 and 10 APPROVED, 1 with contracts 1 and 2; 2 and 3 SUBMITTED; 4 UNDER_REVIEW; 5
MORE_INFORMATION_REQUIRED; 6 REJECTED; 7 WITHDRAWN; 8 DRAFT). BR-06 (Nghị định 168/2025/NĐ-CP)
holds: each vendor has at most one live registration (every status but REJECTED, WITHDRAWN and
TERMINATED) and each identification number sits in one live registration
(`RegistrationIdentityClaims`). The former registration 9, a second household of vendor
`0905000101`, is now business location 2 of registration 1; its storefront, rental application
and address change moved with it.

Also seeded: 4 pricing zones and 31 slots (28
ward-defined, of which the 20 `BD-01..20` sit on the real Bạch Đằng centreline north of the
cầu Sông Hàn approach, 10 per side; three more are vendor proposals: PENDING, APPROVED and
REJECTED), 7
contracts (5 ACTIVE, 1 CANCELLED, 1 EXPIRED) of which 2 carry digital permits, 2 fee
schedules with 9 instalments (2 PAID, 1 OVERDUE, 6 PENDING) and 3 invoices, 2
storefronts with 12 menu items (each with its unit of sale, and a price history of one CREATED
row per dish plus the archival of the two archived ones: both boards are at "bản số 7"), 5 orders
across COMPLETED / READY_FOR_PICKUP / PREPARING / PENDING_PAYMENT /
REJECTED, 17 violation types and penalty rates for every ward that has an officer
(the seven legal-citation types carry `legal_basis`, among them the price-posting pair of
Nghị định 87/2024/NĐ-CP Điều 13). Officers get a
`sanction_authority_title` for their own ward.

Section 15 of the seed adds the pilot demo that runs on the VPS: **36 food stalls in four more
wards**, renting every slot of five streets surveyed on satellite imagery. Each stall has an
APPROVED registration, an ACTIVE contract and permit, a 90-day fee schedule whose first
instalment was collected in cash at the ward office, business hours, five dishes with their
price history, an APPROVED ATTP certificate and three customer ratings. Dish and storefront
photos are left empty, so the web shows its illustrative photos.

| Ward | Street (zone) | Slots | Stalls | Accounts |
| --- | --- | --- | --- | --- |
| 14 Ngũ Hành Sơn (FPT City) | Nam Kỳ Khởi Nghĩa (`NHS-NKKN`, monthly) and Văn Tiến Dũng (`NHS-VTD`, daily) | `NKKN-01..16`, `VTD-01..10` | 26 | officer `0983000014`; vendors `0905140001`..`0905140026` |
| 10 Hải Châu | Trần Phú, Lê Duẩn to Hùng Vương (`HC-TP`) | `TP-01..08` | 4 | officer `0983000001`; vendors `0905100001`..`0905100004` |
| 11 Thanh Khê | Hàm Nghi (`TK-HN`) | `HN-01..08` | 3 | officer `0983000002`; vendors `0905110001`..`0905110003` |
| 107 Cẩm Lệ | Cách Mạng Tháng Tám (`CL-CMT8`) | `CMT8-01..08` | 3 | officer `0983000107`; vendors `0905107001`..`0905107003` |

Section 16 adds three more streets that suit sidewalk vending, laid on their OpenStreetMap
centre lines, with every slot AVAILABLE: Trần Hưng Đạo on the east bank of the Hàn
(`AH-THD`, `THD-01..12`) and Phạm Văn Đồng towards the beach (`AH-PVD`, `PVD-01..08`), both
in ward 12 An Hải (officer `0983000003`), and the Võ Nguyên Giáp beach promenade (`NHS-VNG`,
`VNG-01..08`, sea side only) in ward 14 Ngũ Hành Sơn (officer `0983000014`). It then gives
every zone one stretch of street (`ZoneStreetSegments`) with its planned positions per side,
so the ward's slot plan (`/ward/slots/editor` → Sơ đồ) opens ready. Bạch Đằng (zone 1) is the
exception: its stalls stand in six clusters, so it has six stretches, one plan each. The other
zones keep one stretch with gaps, which the plan offers to split ("Tách thành … đoạn").

Section 17 adds Đà Nẵng's night markets as EVENT zones (rented by the day, 17:00-23:00,
open from the day the seed runs for 45 days), every slot AVAILABLE: Chợ đêm Sơn Trà on Mai Hắc
Đế (`AH-CDST`, `CDST-01..40`, ward 12 An Hải, officer `0983000003`), Chợ đêm Helio on 2 Tháng 9
(`HCU-HELIO`, `HELIO-01..17`, ward 101 Hòa Cường) and Phố Tây An Thượng on An Thượng 2
(`NHS-AT2`, `AT2-01..12`, ward 14 Ngũ Hành Sơn, officer `0983000014`). Hòa Cường gets its own
officer, `0983000101` (password `Password123!`), with the same penalty rates as the other wards.

In every zone slots stand edge to edge in clusters, with a walkway between clusters. The two
markets by the Dragon Bridge have 40 stalls of 2×2 m each, 20 a side in clusters of 5: the day
market on Bạch Đằng (`HC1-BD-EV`, `BD-EV-01..40`, 06:00-17:00, ward 10) and Chợ đêm Sơn Trà.

Customers `0905140101`..`0905140103` rated every one of those stalls. All these accounts use
`Password123!` too. On the VPS the same accounts have their own passwords (kept privately).

Every queue and list has something in it:

- **Sidewalk workflows:** 3 slot transfers (PENDING, ACCEPTED_BY_RECEIVER, REJECTED), 2
  renewals (PENDING, REJECTED), 2 address changes that compete for the same slot (a ward
  conflict), 2 slot holds (valid for a day so the demo stays visible; real holds last 15
  minutes).
- **Ward compliance:** 11 permit scans (one about 95 m from its slot, one forged code, and
  repeated off-tolerance scans on permits 1 and 2 for the AIC-06 drift check), 4 violations
  (paid penalty, unpaid penalty, a penalty waived on a customer-report violation, and an
  unidentified occupier with no penalty because the offender cannot be billed, raised from
  report 2) and 5 vendor reports: an overdue PENDING one, a PENDING overcharge with its price
  evidence (2 x 45.000đ posted, 120.000đ charged), one DISMISSED, one MEDIATED with a 20.000đ
  refund, and one closed by violation 4, with the notices each sent.
- **Mẫu số 01 and eKYC:** registrations 1, 2, 4, 9 and 10 carry the owner-identity fields
  with fictional ID numbers. Approved ones were confirmed by an officer; 2 and 4 were not,
  so the ward must confirm identity before approving them. Registration 1 has household
  members; 2 and 4 have recorded OCR and liveness results from VNPT eKYC (4 is not
  accepted as a live person).
- **Moderation and money:** 2 community comments, 1 order review, 3 reported contents, 2
  complaints, 10 payment transactions (7 SUCCESS, 2 PENDING, 1 FAILED) with 6 callback
  events, 1 automatic refund, plus
  notifications and 2 AI log entries.

Things to know:

- **Permit QR codes are fake.** `qr_payload` is `SEED-PERMIT-CONTRACT-n-DO-NOT-SCAN`,
  not a token signed by `IPermitTokenService`. Re-issue a permit through the API to
  test WARD-11 or BUY-02 scans. A printed price board's QR is `{Permit:PublicScanBaseUrl}/q/{token}`
  (for a phone on the LAN, e.g. `http://<LAN IP>:5173`); with the setting empty no link is built.
- **Evidence files are empty images/PDFs.** The setup script writes a 1x1 JPEG and a
  one-page PDF so the reviewer's document preview works. File names must be exactly 32
  hex characters (`EvidenceFiles.IsValidFileName`) or the API rejects the URL.
- **No real SMS.** `LoggingSmsSender` prints the OTP to the API console as
  `[DEV-SMS] To 0905123456: Your StreetBiz verification code is 482913.` Read it with
  Git Bash `tee`; PowerShell 5.1 `Tee-Object` writes UTF-16 and breaks `grep`.
- **Ward and admin accounts cannot self-register.** `RoleCodes.SelfRegisterable` is only
  CUSTOMER and VENDOR (BR-02), so those accounts exist only through this seed.
- **The API-backed AI providers need keys.** Put them in the git-ignored
  `src/StreetBiz.API/appsettings.Development.json`, never in a tracked file.

### Regenerating a password hash

Hash with the project's own algorithm (BCrypt, work factor 12,
`src/StreetBiz.Infrastructure/Identity/PasswordHasher.cs`) and replace the
`password_hash` strings in the demo seed:

~~~csharp
// throwaway project referencing BCrypt.Net-Next 4.0.3
Console.WriteLine(BCrypt.Net.BCrypt.HashPassword("NewPassword!1", 12));
~~~

Never invent a hash and never put a plaintext password in `password_hash`:
`PasswordHasher.Verify` returns false and sign-in fails without a clear error.

## Payment, fine and tax additions (December 2026)

All in the two SQL files (no migrations):

| Where | What |
| --- | --- |
| `RefundTransactions` | `refunded_by`, `proof_url`, `customer_confirmed_at`, `disputed_at`, `dispute_note` (the bank reference goes in `provider_refund_reference`): the household-made refund. |
| `Penalties` | `payment_due_date`; `treasury_account_number/name/bank` copied from the ward when the decision is issued; `amount_before_relief`, `relief_decision_number` (a waiver also sets `waived_by` / `waiver_reason`). |
| `AdministrativeUnits` | `treasury_account_number/name/bank`: the State Treasury account the ward's decisions name. |
| `TreasuryStatementImports`, `TreasuryStatementLines` | An imported Treasury statement and how each line matched. |
| `PenaltyPaymentReceipts` | `treasury_line_id`, `treasury_checked_at`; index on the Treasury reference. |
| `PayeeAccountChangeRequests` | A ward's proposed receiving account; a filtered unique index allows one `PENDING` per ward. |
| `TaxPolicies` | `midyear_notice_month/day`, `pit_finalization_month/day` (CHECKs allow day 31 for 31-day months). |
| `VendorTaxProfiles` | `bank_accounts_notified_at`. |
| `TaxDeclarations` | `period_type` also accepts `HALF`. |
| `PricingZones`, `ZoneFeeComponents` | `fee_legal_basis`, `legal_basis`: the document each fee rests on, shown on the quote and the invoice. |
| `BusinessRegistrations` | `submitted_at`, `filing_count`, `result_due_on` (receipt and due day), `fee_status/amount/receipt_number/recorded_by/recorded_at` (registration fee), `certificate_number`, `certificate_issued_at` (the certificate issued on approval; unique). |
| `RentalContracts` | `slot_latitude/longitude`, `slot_width/length_meters`, `slot_bearing_degrees`: the slot's ground as it was let, copied at signing. NULL = not recorded; screens then show the slot's current figures and say so. |
| `ZoneStreetSegments` | The stretches of street a zone's slot plan is drawn along, one plan each (a zone on a bending street, or in two places, has several), with the planned positions per side. Replaces the single axis once kept on `PricingZones` (`street_start/end_*`, `planned_slots_a/b`). |

## EF Core model

StreetBizDB predates the EF Core code, so:

- `InitialBaseline` has empty `Up()`/`Down()` by design; its Designer file and the model
  snapshot capture the current model. The schema file stamps `__EFMigrationsHistory`
  (`InitialBaseline` and `AddOrderStorefrontAddressSnapshot`) so EF never thinks it has
  work to do.
- The API must never call `Database.EnsureCreated()`, `Database.Migrate()`,
  `dotnet ef database update`, or any startup SQL that creates or modifies the database.
- Do not use an EF migration to change the schema. Change the schema script (above),
  then bring the model in line.

Scaffolded model types live in `Persistence/ScaffoldedModels` and are `partial`; put
extensions outside that folder if they must survive a full re-scaffold.

To re-scaffold (rarely needed; `--no-onconfiguring` is mandatory so credentials are not
generated, and `--force` overwrites, so commit first and review the whole diff):

~~~powershell
dotnet ef dbcontext scaffold "$env:STREETBIZ_DB_CONNECTION" Microsoft.EntityFrameworkCore.SqlServer --project src/StreetBiz.Infrastructure --startup-project src/StreetBiz.API --context StreetBizDbContext --context-dir Persistence --output-dir Persistence/ScaffoldedModels --no-onconfiguring --use-database-names --force
~~~

Checklist: verify connectivity, stop if a required table has no primary key, commit the
current generated files, scaffold, review type/nullability/relationship changes, rebuild
and rerun the tests. Keyless view types (`vw_PermitValidity`, `vw_VendorRating`) are
expected. Re-scaffolding never authorises changing a shared database.
