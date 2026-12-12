# Five end-to-end scenarios: household business registration (Mẫu số 1)

Bước 11 report 2 of 3. Run on 2026-12-11.

Each scenario exists in two forms:

1. **An automated system test** through the real API (WebApplicationFactory, own SQLite database
   per test) in `tests/StreetBiz.API.Tests/RegistrationScenarioSystemTests.cs`. All five passed (see
   [registration-test-results.md](registration-test-results.md)).
2. **A manual demo** on a database built from `db/StreetBiz_SQL_Server.sql` +
   `db/StreetBiz_Demo_Seed.sql`. The steps are below.

Scope limits, the same in the test and the demo:

- Nothing connects to VNeID, the national population database, the household business
  registration system or the tax system.
- Identity is pre-filled from the ID-card photo (OCR). The vendor reviews and confirms it. The ward
  officer compares it with the original card.
- The certificate, the household code (`SIM` + 10 digits) and the sidewalk permit are simulations.
  Every one prints "Bản mô phỏng phục vụ đồ án – không có giá trị pháp lý".
- The tax code arrives from a simulated tax worker, about 20 seconds after the approval
  (`TaxRegistration:DelaySeconds`).
- payOS runs in its test environment only. No real SMS or OTP is sent in the tests.
- Selfie and liveness are optional and never required in any scenario.

## Preparing the demo

~~~powershell
./scripts/setup-local-db.ps1 -Recreate        # schema + demo seed
dotnet run --project src/StreetBiz.API          # API
# FE: cd ../StreetBiz-FE; npm run dev
~~~

Every password is `Password123!`. All accounts are in Hải Châu (ward 10):

| Who | Phone | Use |
| --- | --- | --- |
| Vendor, scenario 1 | `0905109001` | No file yet |
| Vendor, scenario 2 | `0905109002` | No file yet |
| Vendor, scenario 3 | `0905109003` | No file yet |
| Vendor, scenario 4 | `0905109004` | No file yet |
| Vendor, scenario 5 | `0905000103` (ward 11) or any of the above before it files | |
| RECEPTION | `0983000005` | Receives the file or sends it back |
| SPECIALIST | `0983000004` | Confirms identity, writes the opinion |
| APPROVER | `0983000006` | Assigns and decides |
| All three functions | `0983000001` | Shortcut when the separation of functions is not being shown |

Screens:

- The vendor files at `/vendor/registrations/new/type`, then owner, details and evidence, and
  follows the file at `/vendor/registrations/:id`.
- The ward works from `/ward/inbox`, with the file at `/ward/inbox/registrations/:id`.

The vendor's ID-card photos go through OCR on upload. The vendor must tick that they reviewed the
pre-filled fields (HKD-01).

Each account holds only one live file (HKD-03), which is why scenarios 1–4 use one account each.
To run them again, rebuild the database with `-Recreate`.

## Scenario 1: individual, fixed shop, route B, APPROVED, level 3

Test: `Scenario1_an_individuals_fixed_shop_on_route_B_is_approved_and_reaches_level_3`

| # | Who | Action | Expected |
| --- | --- | --- | --- |
| 1 | `0905109001` | New file: individual, **fixed shop** (FIXED_STOREFRONT), shop address in the current two-level form ("12 Lê Lợi, Phường Hải Châu, Đà Nẵng", no district), commits to the premises. Upload the front and back of the ID card, confirm the OCR fields, submit | SUBMITTED, route B (`NEW_REGISTRATION`) |
| 2 | `0983000005` | Receive: complete | RECEIVED, with a receipt number and due date |
| 3 | `0983000006` | Assign to `0983000004` | Assigned |
| 4 | `0983000004` | Confirm identity ("Đã đối chiếu bản chính CCCD"), then opinion APPROVE | PENDING_APPROVAL |
| 5 | `0983000006` | Fee (exempt in the demo), then decide APPROVE | AWAITING_TAX_CODE |
| 6 | (worker) | About 20 s later | APPROVED. Household code `SIM##########`. Simulated certificate PDF with the simulation notice |
| 7 | `0905109001` | Open the level card | **Level 3**. Next missing: SITE_INSPECTION_PASSED, PUBLIC_NOTICE_CLEARED |

The test also checks that the food-safety mode is COMMITMENT and that the shop address became the
household's head office (`BusinessLocations.is_head_office`).

## Scenario 2: household of three members with the meeting minutes

Test: `Scenario2_a_household_of_three_members_files_with_the_meeting_minutes_and_is_approved`

| # | Who | Action | Expected |
| --- | --- | --- | --- |
| 1 | `0905109002` | New file, form **HOUSEHOLD**: the owner plus two members (husband, child), each with a 12-digit ID number. Upload the owner's ID card and one ID card per member | Draft |
| 2 | `0905109002` | Submit without the minutes | Refused, **HKD-10** (minutes or authorisation missing) |
| 3 | `0905109002` | Upload HOUSEHOLD_MEETING_MINUTES, submit | SUBMITTED |
| 4 | `0983000005` → `0983000006` → `0983000004` | Receive, assign, confirm identity | |
| 5 | `0983000004` | Authorisation check: all members signed, notarised | Recorded in the timeline as AUTHORIZATION |
| 6 | `0983000004` → `0983000006` | Opinion APPROVE, fee, decide APPROVE | APPROVED after the tax worker |
| 7 | (check) | | 3 members on the file. All 3 ID numbers are held by this one live household (`RegistrationIdentityClaims`) |

## Scenario 3: street seller exempt from registration, route C

Test: `Scenario3_a_low_income_street_seller_on_route_C_is_confirmed_without_a_certificate`

| # | Who | Action | Expected |
| --- | --- | --- | --- |
| 1 | `0905109003` | New file, route **EXEMPT_ITINERANT** (low income, street seller), declares low income. ID card, submit | SUBMITTED, route C |
| 2 | ward | Receive, assign, confirm identity, opinion APPROVE | PENDING_APPROVAL |
| 3 | `0983000006` | Fee | Refused, **422**: a seller outside registration pays no registration fee |
| 4 | `0983000006` | Decide APPROVE | **APPROVED at once**: no tax code to wait for |
| 5 | (check) | | No household code, no official household name, no CERTIFICATE document. `low_income_declared_at` is set |

## Scenario 4: sent back for supplements twice, then approved

Test: `Scenario4_a_file_sent_back_for_supplements_twice_is_then_approved`

| # | Who | Action | Expected |
| --- | --- | --- | --- |
| 1 | `0905109004` | File and submit an individual file | SUBMITTED |
| 2 | `0983000005` | Receive: **incomplete**, item HKD-02 "Ảnh CCCD mặt sau bị mờ" | MORE_INFORMATION_REQUIRED. Supplement notice PDF #1 |
| 3 | `0905109004` | Upload a new back photo and save the file again (`PUT /api/vendor/registrations/{id}`) | SUBMITTED again |
| 4 | ward | Receive complete, assign. `0983000004` writes opinion **MORE_INFO** (HKD-06, "Ghi rõ món bán") | PENDING_APPROVAL |
| 5 | `0983000006` | Decide MORE_INFO | MORE_INFORMATION_REQUIRED. Supplement notice PDF #2 |
| 6 | `0905109004` | Correct the business line ("Bán bánh căn, bánh xèo"), save again | SUBMITTED |
| 7 | ward | Receive, assign, confirm identity, opinion APPROVE, fee, decide APPROVE | APPROVED after the tax worker |
| 8 | (check) | | At least 2 MORE_INFO reviews. Every supplement request resolved. Exactly 2 SUPPLEMENT_NOTICE PDFs |

## Scenario 5: one person in two households is stopped (BR-06, HKD-03)

Test: `Scenario5_one_person_in_two_households_is_stopped_HKD03`

On the demo database the held number can be one already in the seed. For example, `048185000001`
is the owner of registration 1 (APPROVED, vendor `0905000101`).

| # | Who | Action | Expected |
| --- | --- | --- | --- |
| 1 | `0905000103` | New file, form HOUSEHOLD, naming a member with ID number `048185000001` | **409, HKD-03**: "Số định danh … đã có trong một hồ sơ hộ kinh doanh khác còn hiệu lực…". Nothing is created |
| 2 | `0905000103` | A draft whose owner's ID number (from OCR) is a number already held, then submit | Refused, **HKD-03**. The draft stays DRAFT |
| 3 | (check) | | The number is still held by the first file only |

Step 1 was also run live against the API on a freshly built database (2026-12-11, account
`0905109004`). It returned `409` with the HKD-03 message above, and the account still had no file
afterwards.

## Checked live on the script-built database

On 2026-12-11, `scripts/setup-local-db.ps1 -Database SB_Step11 -Recreate` built the database with
exit 0: 102 tables, 9 triggers, 2 views, 63 accounts, 45 registrations. The API was then run
against it and called over HTTP:

| Check | Result |
| --- | --- |
| `GET /api/ward/cases/registrations/my-functions` | `0983000001` → RECEPTION, SPECIALIST, APPROVER. `0983000004` → SPECIALIST. `0983000005` → RECEPTION. `0983000006` → APPROVER |
| `GET /api/vendor/level` | `0905000108` 0, `0905000104` 1, `0905000101` 2, `0905000102` 3, `0905100001` 4, `0905100002` 5 |
| `GET /api/vendor/registrations` for `0905109001`–`0905109004` | `[]` for each (free to file) |
| Scenario 5, step 1 | 409 HKD-03 |

The full manual walk-through of scenarios 1–4 goes through the FE screens. It needs real ID-card
photos for OCR, so it was not scripted. The automated tests above cover the same steps through the
API.
