# Test results: Bước 11 final review

Bước 11 report 1 of 3. Run on 2026-12-11 on Windows 11 with .NET 8 and Node, against SQL Server
LocalDB.

The numbers are copied from the command output. They are not estimates.

## Backend: `StreetBiz-BE`

`dotnet build StreetBiz.Backend.sln`: **succeeded, 0 errors**.

The 12 warnings are all NU1902/NU1903 (24 lines counted across projects). They are NuGet advisories
for `SixLabors.ImageSharp` 3.1.12, an existing dependency. There are no compiler warnings.

`dotnet test StreetBiz.Backend.sln --no-build`:

| Project | Passed | Failed | Skipped | Total |
| --- | ---: | ---: | ---: | ---: |
| StreetBiz.Domain.Tests | 1 | 0 | 0 | 1 |
| StreetBiz.Application.Tests | 2,826 | 0 | 0 | 2,826 |
| StreetBiz.Infrastructure.Tests | 1,293 | 0 | 0 | 1,293 |
| StreetBiz.API.Tests (API + system tests) | 227 | 0 | 4 | 231 |
| **Total** | **4,347** | **0** | **4** | **4,351** |

The 4 skipped tests are `ChatbotLiveTests`. They run only when real AI providers or a local SQL
connection are configured. They are unrelated to registration.

The brief names a `SystemTests` project. That project does not exist. The system tests (real
host, real HTTP, own database per test) live in `StreetBiz.API.Tests`:

| File | Tests | Covers |
| --- | ---: | --- |
| `RegistrationWorkflowSystemTests.cs` | 23 | Bước 4–10, step by step |
| `RegistrationScenarioSystemTests.cs` | 5 | The five end-to-end scenarios ([registration-e2e-scenarios.md](registration-e2e-scenarios.md)) |
| `RegistrationPermissionMatrixTests.cs` | 2 | The permission matrix ([registration-permission-matrix.md](registration-permission-matrix.md)) |
| `EntryRouteAndLocationSystemTests.cs`, `ControllerEndpointContractTests.cs` and others | | Entry routes A/B/C, business locations, 401 for every endpoint without a token |

A separate run of only the scenario and matrix tests gave Passed 7, Failed 0, Total 7.

## Frontend: `StreetBiz-FE` (branch `feature/trainingChatbot`)

| Command | Result |
| --- | --- |
| `npm run build` (`tsc --noEmit && vite build`) | exit 0 |
| `npx vitest run` | Test files **204 passed (204)**. Tests **2,323 passed (2,323)**. 141 s |

## App: `StreetBiz-App` (branch `feature/trainingbot`)

| Command | Result |
| --- | --- |
| `npx tsc --noEmit` | exit 0 |
| `npx jest` | Test suites **55 passed, 55 total**. Tests **371 passed, 371 total**. 24 s |

## Database scripts

| Check | Result |
| --- | --- |
| A DB built from the previous scripts, plus migration `20261211090000_HouseholdProcedureSteps4To10` (`dotnet ef migrations script`), compared with a DB built from the current `db/StreetBiz_SQL_Server.sql` | Same schema: the dump diff of tables, columns, constraints, indexes, triggers and views is empty |
| The migration run a second time on both DBs | No change (idempotent) |
| `scripts/setup-local-db.ps1 -Database SB_Step11 -Recreate` (schema + demo seed) | exit 0. 102 tables (101 + `__EFMigrationsHistory`), 9 triggers, 2 views, 209 check constraints, 5 migration rows. 63 accounts, 45 registrations, 242 slots, 43 contracts, 38 storefronts, 5 orders |
| API run against that DB, accounts and scenario 5 called over HTTP | As expected. See [registration-e2e-scenarios.md](registration-e2e-scenarios.md#checked-live-on-the-script-built-database) |

## Fixed during Bước 11

- **Missing migration.** The Bước 4–10 schema (41 columns, 16 tables, widened checks, 3
  append-only triggers) was only in the SQL scripts. A database already migrated could not reach
  it. Added `20261211090000_HouseholdProcedureSteps4To10`, which is idempotent and has a full
  `Down`. The script's history stamp and summary counts were updated to match.
- **Demo seed did not build.** The level-5 block set `certificate_issued_at` on registration 22
  without a certificate number, which violated `CK_BusinessRegistrations_Certificate`. It now sets
  only `reviewed_at`, which the level evaluator also reads.
- **Demo accounts.** Added a RECEPTION-only and an APPROVER-only officer, and four vendors with no
  file, so each function and each scenario can be demonstrated (README, docs/database.md).
- **Test defect.** In the matrix test, one row pattern had 9 characters for 8 callers. It passed
  only because the loop stops at 8. Corrected.

No test failed in the final runs, so no failing test had to be reported or left open.
