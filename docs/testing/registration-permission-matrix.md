# Permission matrix: endpoints of Bước 4–10 (household registration, Mẫu số 1)

Bước 11 report 3 of 3. Run on 2026-12-11.

Tests: `tests/StreetBiz.API.Tests/RegistrationPermissionMatrixTests.cs`

- `Permission_matrix_of_the_step_4_to_10_endpoints`: reads, personal data and the four registration steps.
- `Permission_matrix_of_the_step_7_to_10_write_endpoints`: writes on the vendor's own file, consents, change requests, inspections and post-audit.

Both passed (see [registration-test-results.md](registration-test-results.md)). The status codes
below are what the test run returned, copied from the test's report output. They are not
hand-written expectations.

## How it is checked

Each endpoint is called by eight callers on an APPROVED file that belongs to vendor 11:

| Column | Caller |
| --- | --- |
| Anon | No token |
| Owner | The file's vendor |
| Other V | Another vendor |
| Cust | A customer |
| Rec | Ward officer holding **RECEPTION** only |
| Spec | Ward officer holding **SPECIALIST** (the file's assigned officer) |
| Appr | Ward officer holding **APPROVER** only |
| Admin | Platform administrator |

A cell passes when the caller gets the expected result:

- **Allowed**: the request gets past the permission check. That means 2xx, or a business answer
  about the data such as 422.
- **Refused**: 403, or 401 for Anon. Another person's file may also return 404, which hides it.

Every request body is valid, so a refusal can only come from who is calling. Authorization is
checked in the services from the account's role and its `WardStaffFunctions`, not by
`[Authorize(Roles)]`.

`ControllerEndpointContractTests` also checks that every endpoint listed there returns 401 without
a token.

## 1. Reads and personal data

| Endpoint | Anon | Owner | Other V | Cust | Rec | Spec | Appr | Admin |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `GET /api/vendor/registrations/{id}/documents` (B6) | 401 | **200** | 403 | 403 | 403 | 403 | 403 | 403 |
| `GET /api/vendor/registrations/{id}/filer` (B7) | 401 | **204** | 403 | 403 | 403 | 403 | 403 | 403 |
| `GET /api/vendor/filing-consents` (B7) ¹ | 401 | **200** | **200** | **200** | **200** | **200** | **200** | **200** |
| `GET /api/vendor/registrations/{id}/food-safety` (B7) | 401 | **200** | 403 | 403 | 403 | 403 | 403 | 403 |
| `GET /api/vendor/registrations/{id}/household-authorization-template` (B7) ² | 401 | **422** | 403 | 403 | 403 | 403 | 403 | 403 |
| `GET /api/vendor/level` (B8) | 401 | **200** | **200** | 403 | 403 | 403 | 403 | 403 |
| `GET /api/ward/vendor-levels/vendors/{vendorId}` (B8) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `GET /api/ward/vendor-levels/inspection-candidates` (B8) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `GET /api/ward/vendor-levels/inspections` (B8) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `GET /api/ward/vendor-levels/notices` (B8) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `GET /api/public/notices?wardUnitId=` (B8) | **200** | **200** | **200** | **200** | **200** | **200** | **200** | **200** |
| `GET /api/vendor/registrations/{id}/change-requests` (B9) | 401 | **200** | 403 | 403 | 403 | 403 | 403 | 403 |
| `GET /api/vendor/registrations/{id}/history` (B9) | 401 | **200** | 403 | 403 | 403 | 403 | 403 | 403 |
| `GET /api/ward/change-requests` (B9) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `GET /api/ward/registrations/{id}/history` (B9) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `POST /api/ward/registrations/{id}/personal-data/id-number` (B10) ³ | 401 | 403 | 403 | 403 | 403 | **200** | **200** | 403 |
| `POST /api/ward/registrations/{id}/evidence/{evidenceId}/link` (B10) ³ | 401 | 403 | 403 | 403 | 403 | **200** | **200** | 403 |
| `GET /api/me/consents` (B10) | 401 | **200** | **200** | **200** | **200** | **200** | **200** | **200** |
| `GET /api/ward/post-audits` (B10) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `GET /api/ward/kpi` (B10) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `GET /api/public/data-policy` (B10) | **200** | **200** | **200** | **200** | **200** | **200** | **200** | **200** |
| `GET /api/ward/cases/registrations/my-functions` (B5) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `GET /api/ward/cases/registrations/{id}/timeline` (B5) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |

¹ Any signed-in account can be named household head by a filer, so each account reads its own list.<br>
² Allowed, but this file is not a household file, so the answer is 422.<br>
³ Only the officer handling the file: the assignee, an APPROVER, RECEPTION while the file is
SUBMITTED or RECEIVED, or a SPECIALIST when nobody is assigned. This file is past reception, so
RECEPTION is refused. Every reveal is written to `PersonalDataAccessLogs`.

## 2. Writes

| Endpoint | Anon | Owner | Other V | Cust | Rec | Spec | Appr | Admin |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `PUT /api/vendor/registrations/{id}/filer` (B7) ⁴ | 401 | **422** | 403 | 403 | 403 | 403 | 403 | 403 |
| `POST /api/vendor/registrations/{id}/food-safety/commitment` (B7) | 401 | **200** | 403 | 403 | 403 | 403 | 403 | 403 |
| `GET /api/vendor/registrations/{id}/food-safety/commitment` (B7, PDF) | 401 | **200** | 403 | 403 | 403 | 403 | 403 | 403 |
| `PUT /api/vendor/registrations/{id}/food-safety/certificate` (B7) ⁴ | 401 | **422** | 403 | 403 | 403 | 403 | 403 | 403 |
| `POST /api/vendor/registrations/{id}/change-requests` (B9) | 401 | **200** | 403 | 403 | 403 | 403 | 403 | 403 |
| `POST /api/me/consents/{purpose}` (B10) | 401 | **200** | **200** | **200** | **200** | **200** | **200** | **200** |
| `DELETE /api/me/consents/{purpose}` (B10) | 401 | **200** | **200** | **200** | **200** | **200** | **200** | **200** |
| `POST /api/ward/vendor-levels/inspections` (B8) | 401 | 403 | 403 | 403 | **200** | **200** | **200** | 403 |
| `POST /api/ward/post-audits/{id}` (B10) ⁵ | 401 | 403 | 403 | 403 | 403 | **422** | **422** | 403 |

⁴ Allowed, but the business rules refuse it for an APPROVED file: the filer and the food-safety
mode are fixed once the file is decided.<br>
⁵ SPECIALIST or APPROVER only. Both get past the check. The 422 is the business answer for this file.

## 3. Ward functions on one file, step by step

These run on a file of vendor 10, taken through the procedure. Each step is first tried by the
callers who lack the function, then by the one who holds it. A refused call changes nothing, which
the following step confirms.

| Step | Refused (403) | Allowed |
| --- | --- | --- |
| `POST …/cases/registrations/{id}/receive` | Spec, Appr, Admin, Owner, Cust | Rec **200** |
| `POST …/assign` to another officer | Rec, Spec ⁶, Owner | nobody in this row |
| `POST …/assign` to the specialist | Rec, Owner | Appr **200** |
| `POST /api/ward/enrollments/{id}/confirm-identity` | | Spec **200** (compares the original card) |
| `POST …/authorization-check` | Appr, Owner | Rec **422** ⁷ |
| `POST …/opinion` | Rec, Appr, Owner | Spec **200** |
| `POST …/decide` | Rec, Spec, Owner, Admin | Appr **200** |
| `POST /api/ward/change-requests/{id}/receive` (B9) | Spec, Appr, Admin, Owner, Cust | Rec **200** |
| `POST /api/ward/change-requests/{id}/opinion` (B9) | Rec, Appr, Owner | Spec **200** |
| `POST /api/ward/change-requests/{id}/decide` (B9) | Rec, Spec, Owner, Admin | Appr **200** |
| `POST /api/ward/vendor-levels/inspections/{id}/result` (B8) | Owner, Cust, Admin | Spec **200** |

⁶ A SPECIALIST may take a file for themself ("Tôi nhận thẩm định", `POST /api/ward/enrollments/{id}/claim`)
but never hand it to someone else.<br>
⁷ RECEPTION and SPECIALIST hold this check. This file has no household members, so the holder gets
422 instead of 403.

## Summary by function

| Function | May | May not |
| --- | --- | --- |
| RECEPTION | Receive or send back for supplements, check a household authorisation, receive a change request, read ward lists | Assign, opinion, decide, reveal personal data after reception, post-audit |
| SPECIALIST | Claim a file for themself, confirm identity, opinion (file and change request), authorisation check, reveal personal data of a file they handle, inspection result, post-audit | Receive, assign others, decide |
| APPROVER | Assign, decide (file and change request), reveal personal data, post-audit | Receive, opinion |
| PLATFORM_ADMIN | Nothing on ward endpoints | Everything in sections 1–3 except public reads and consents |
