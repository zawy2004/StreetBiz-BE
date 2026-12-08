# Module: Authentication & Vendor Onboarding

Implements the **Authentication subsystem (AUTH-01…AUTH-09)** from Report 3 (SRS),
built on the existing Clean Architecture scaffold (MediatR / FluentValidation /
EF Core database-first). Vendor Business Registration (REG-01…05) is documented below;
the AI and storefront use cases live in their own feature folders.

## Endpoints

| Use case | Endpoint |
|---|---|
| AUTH-02 Send OTP | `POST /api/auth/send-otp` |
| AUTH-01 Register | `POST /api/auth/register` |
| AUTH-03 Sign in | `POST /api/auth/login` (phone + password) |
| AUTH-03 Sign in with OTP | `POST /api/auth/login-otp` (passwordless, FE-01 / BR-03) |
| (token rotation) | `POST /api/auth/refresh` |
| AUTH-04 Sign out | `POST /api/auth/logout` (auth) |
| AUTH-07 Change password | `POST /api/auth/change-password` (auth) |
| AUTH-05 Request reset | `POST /api/auth/forgot-password` |
| AUTH-06 Reset password | `POST /api/auth/reset-password` |
| AUTH-08 List sessions | `GET /api/auth/sessions` (auth) |
| AUTH-09 Revoke session | `DELETE /api/auth/sessions/{id}` (auth) |
| AUTH-09 Sign out other devices | `DELETE /api/auth/sessions` (auth; keeps the current session) |
| Security history | `GET /api/auth/login-history?take=20&before={id}` (auth; own events, newest first) |

Vendor Business Registration (REG-01…05):

| Use case | Endpoint |
|---|---|
| REG-01 Create registration (draft) | `POST /api/vendor/registrations` (auth) → status `DRAFT`, invisible to the ward |
| REG-01 File the draft | `POST /api/vendor/registrations/{id}/submit` (auth; needs the documents the vendor type requires, BR-09) |
| REG-02 Upload evidence file | `POST /api/uploads/evidence` (auth, multipart `file`) → `{ fileUrl }` |
| REG-02 Attach evidence | `POST /api/vendor/registrations/{id}/evidence` (auth, `fileUrl` from the upload) |
| REG-03 Track registrations | `GET /api/vendor/registrations` (auth) |
| REG-03 Registration detail | `GET /api/vendor/registrations/{id}` (auth) → registration + evidence |
| REG-04 Update | `PUT /api/vendor/registrations/{id}` (auth; a `DRAFT` stays a draft, a filed registration is re-filed and loses the officer's earlier identity check) |
| REG-02 Remove evidence | `DELETE /api/vendor/registrations/{id}/evidence/{evidenceId}` (auth; only while editable) |
| AIC-09 Onboarding assistant | `POST /api/vendor/assistant` (vendors only; question ≤ 500, context ≤ 1500 characters) |
| REG-05 Withdraw | `POST /api/vendor/registrations/{id}/withdraw` (auth) |
| Evidence download | `GET /api/uploads/evidence/{ownerUserId}/{file}` (auth: owner, or the reviewing ward officer) |

PLATFORM_ADMIN is deliberately **not** on that list: BR-44 keeps the platform
administrator out of registration identity evidence entirely. `UploadsController`
enforces this and `UploadsControllerTests` asserts it.

Reference data for the ward pickers (anonymous, because a guest picks a ward
before an account exists):

| Purpose | Endpoint |
|---|---|
| List wards | `GET /api/administrative-units/wards` |

How to run and test all of this end to end: [testing/auth-vendor-onboarding.md](testing/auth-vendor-onboarding.md).

## Design decisions (reconciled with the database)

- `UserAccounts.password_hash` is NOT NULL, so login is **phone + password**;
  **OTP** verifies the phone at sign-up and authorizes password reset (differs
  slightly from the SRS phone-OTP-only wording — flag for the mentor if the team
  wants pure OTP login).
- Passwords: **BCrypt** (work factor 12), policy BR-59.
- OTP: 6 digits, SHA-256 hashed in `OtpChallenges.code_hash`, 5-min validity,
  60s resend cooldown, 5-attempt lock (BR-61). The cooldown answers **429**
  `otp_cooldown` with `retryAfterSeconds` and a `Retry-After` header.
- Account enumeration (SEC-05): login failures are uniform, and password reset
  (both `forgot-password` and `send-otp` with `PASSWORD_RESET`) answers 200 for
  every phone — the cooldown is swallowed there, since only registered phones
  could hit it. `send-otp` with `REGISTRATION` does report an already-registered
  phone (409), matching what `register` reveals anyway.
- Sessions: refresh token random 32 bytes; only its **SHA-256 hash** is stored in
  `UserSessions.refresh_token_hash`. Refresh rotates (old session revoked).
- Access token: JWT (HS256) with claims `sub`, `sid`, `phone`, role. Default 60 min.
  Every authenticated request also checks that the `sid` session is still active
  (`AuthenticationSetup.ValidateSessionAsync`), so sign-out, revoking a device,
  changing and resetting the password take effect immediately rather than when
  the token expires. That check refreshes `last_active_at` at most every 5 minutes.
- A wrong current password on change-password is a **400** keyed `CurrentPassword`,
  not a 401, so clients do not mistake it for an expired token.
- Evidence files are stored through `IFileStorage` (local disk under
  `Storage:RootPath`, default `App_Data/uploads`), typed by their leading bytes
  (JPG/PNG/WEBP/PDF, max 5 MB), and never served statically. `file_url` must be a
  URL issued by the upload endpoint to the same caller, and evidence can only be
  added while the registration is editable (BR-62).
- `wardUnitId` is checked against WARD units before insert (400 `WardUnitId`)
  instead of failing on the foreign key with a 500.
- BR-09 also applies when re-submitting (REG-04): a vendor cannot put an
  application back into review while another one is SUBMITTED/UNDER_REVIEW.
- Errors map to RFC-7807 ProblemDetails via `GlobalExceptionHandler`. A 400
  carries an `errors` dictionary keyed by the FluentValidation property name
  (PascalCase), which the SPA uses to highlight individual fields.
- OTP purposes are the **database** values: `REGISTRATION` and `PASSWORD_RESET`
  (see `AppConstants.OtpPurposes`).

## Configuration

Set a real JWT signing key (>= 32 chars):

~~~powershell
dotnet user-secrets --project src/StreetBiz.API set "Jwt:SigningKey" "<a-long-random-secret>"
~~~

### eKYC keys (REG-02: CCCD OCR and liveness)

The CCCD is read by VNPT eKYC (`api.idg.vnpt.vn`), and by Gemini when VNPT gives no answer (not
configured, access token expired, out of quota, 401/403/429/5xx, unreachable) or refuses the front
photo. The ward's CCCD check reads the front the same way. Liveness ("is this portrait a live
person") is VNPT only: without a VNPT answer it says "chưa kiểm tra được" and the officer checks in
person. Liveness does not compare the portrait with the card photo; the officer does that by eye.

VNPT uses its "Bảo mật mức 1" credentials, from the eKYC dashboard (Quản lý Token). Set them with
user-secrets or env vars, never in a checked-in file:

~~~powershell
dotnet user-secrets --project src/StreetBiz.API set "AiCompliance:Vnpt:TokenId" "<token-id>"
dotnet user-secrets --project src/StreetBiz.API set "AiCompliance:Vnpt:TokenKey" "<token-key>"
dotnet user-secrets --project src/StreetBiz.API set "AiCompliance:Vnpt:AccessToken" "<access-token>"
dotnet user-secrets --project src/StreetBiz.API set "AiCompliance:Gemini:ApiKeys:0" "<gemini-key-1>"
~~~

`AiCompliance:Vnpt:BaseUrl` is optional (default `https://api.idg.vnpt.vn`). The access token may be
pasted with or without the dashboard's `bearer ` prefix.

The access token the dashboard shows expires (8 hours). The API reads the expiry from the token
itself and, once it has passed, skips VNPT without spending a request and logs "The VNPT eKYC access
token expired": OCR then goes to Gemini and liveness is not checked. For a pilot, ask VNPT for a
long-lived token or their token API. The "mức 3" server key (client id and secret) is not used:
VNPT accepts it but answers the AI endpoints without any result.

Every image is first uploaded to VNPT's file service; OCR and liveness take the returned hash. With
a back photo, both sides go in one call (`/ai/v1/ocr/id`); if VNPT refuses the pair, the front is
read alone and the applicant is told the back was not read. VNPT's own warnings (recaptured screen,
photocopy, edited fields, corners cut, front and back not matching, expired card) are shown to the
applicant and the officer; they never approve or reject anything (BR-41).

Gemini settings (`AiCompliance:Gemini:*`, all optional): `Model` is tried first, then each of
`FallbackModels` (default `gemini-3.6-flash`). A model that is overloaded (5xx) or timed out is left
at once for the next one; a key that is out of quota (429/403) hands over to the next key.
`AttemptTimeoutSeconds` caps one call (default 20), `ThinkingBudget` defaults to 0 because reading
a card needs no reasoning and thinking only adds latency. A whole eKYC request stops at 45 s with a
"enter it by hand" answer, and the web client waits up to 60 s for these two endpoints.

Restart the API after changing keys. Only the last 4 characters of a Gemini or Groq key are written
to the log; the VNPT credentials never are, and of VNPT's answers only the status fields are logged
(never the card's fields).

### Voice registration keys (X01: "Nói để đăng ký")

The vendor tells the assistant about the business instead of typing; the assistant only drafts,
and nothing is submitted until the vendor checks the card and taps "Đúng, nộp" (BR-41). No
recording is stored: `AIAssistanceLogs` keeps the draft and a hash, `ChatbotAudits` the voice
seconds. Two modes:

| Mode | Needs | Without it |
| --- | --- | --- |
| Live conversation (Gemini Live) | `AiCompliance:Gemini:ApiKeys`, plus `Chatbot:Voice:Enabled` = `true` and `Chatbot:Voice:Model`, which are off and empty by default (see `Chatbot:Voice` in [chatbot-runbook.md](chatbot-runbook.md)) | The client falls back to tap-to-talk |
| Tap-to-talk (record, then send) | `AiCompliance:Groq:ApiKeys` for speech to text; reading the answer tries Groq, then Gemini | The assistant asks the vendor to type the answer instead, which then needs the Gemini key; with no key at all the vendor uses the normal form |

Set them like the eKYC keys (the Gemini pool is the same one, set once):

~~~powershell
dotnet user-secrets --project src/StreetBiz.API set "AiCompliance:Gemini:ApiKeys:0" "<gemini-key-1>"
dotnet user-secrets --project src/StreetBiz.API set "AiCompliance:Groq:ApiKeys:0" "<groq-key-1>"
dotnet user-secrets --project src/StreetBiz.API set "Chatbot:Voice:Enabled" "true"
dotnet user-secrets --project src/StreetBiz.API set "Chatbot:Voice:Model" "gemini-3.8-live"
~~~

Optional, with defaults: `Features:VoiceRegistration` (`true`; `false` makes the X01 endpoints
404), `AiCompliance:VoiceRegistration:Live` (`MaxSessionSeconds` 600, `IdleSeconds` 60,
`MaxToolCalls` 40; the API refuses to start outside the supported range),
`AiCompliance:VoiceRegistration:Extractors` (`["groq", "gemini"]`), `:GroqModel`
(`openai/gpt-oss-120b`), `:GeminiModels` (`gemini-3.5-flash-lite`, `gemini-3.8-flash`),
`:Vocabulary` (dishes and Đà Nẵng street names Whisper should expect) and
`AiCompliance:Groq:SttModel` (`whisper-large-v3-turbo`).

Clients:

- Web: nothing to install. The "Nói để đăng ký" card, on the vendor home and on the first step of
  a new registration, opens `/vendor/registrations/new/voice`. Browsers allow the microphone only
  on `localhost` or HTTPS.
- App (StreetBiz-App): run `npm install` once, because X01 adds `expo-audio` and `expo-speech`
  (both work in Expo Go SDK 57, no native build). Allow the microphone. On the Android emulator also
  run `adb reverse tcp:5023 tcp:5023` so the app reaches the API. "Nói để đăng ký" is on the
  first step of the registration wizard.

Free Gemini and Groq tiers may let the provider use what is sent. Before the pilot, use paid keys
and have the consent screen say that the voice goes to an outside AI service; today it only says
that the recording is not kept.

## Required reference data

`role_code` is a FK to `Roles`. Ensure these exist:

~~~sql
INSERT INTO Roles (role_code, role_name) VALUES
 ('CUSTOMER','Customer'), ('VENDOR','Vendor'),
 ('WARD_AUTHORITY','Ward Authority'), ('PLATFORM_ADMIN','Platform Administrator');
~~~

If your seed uses different codes, update `RoleCodes` in
`Application/Common/Security/AppConstants.cs`.

`ward_unit_id` is a FK to `AdministrativeUnits`, matched on `(unit_id,
unit_type)` where `unit_type = 'WARD'`. At least one WARD row must exist or no
registration can be submitted and the ward picker is empty.

## Build & run

~~~powershell
dotnet build StreetBiz.Backend.sln
dotnet run --project src/StreetBiz.API
~~~

The `http` profile listens on **http://localhost:5023**, which is what
`StreetBiz-FE/.env` points `VITE_API_BASE_URL` at. HTTPS redirection is disabled
in Development so the SPA's plain-HTTP preflight is not answered with a 307.

## CORS (browser clients)

`Cors:AllowedOrigins` lists the origins allowed to call the API; it defaults to
the Vite dev and preview servers when unset. Add the deployed SPA origin per
environment:

~~~json
"Cors": { "AllowedOrigins": [ "http://localhost:5173" ] }
~~~

Requests carry the token in an `Authorization` header rather than a cookie, so
the policy does not need `AllowCredentials`.

## Quick manual test

1. `POST /api/auth/send-otp` `{ "phoneNumber":"0905000001", "purpose":"REGISTRATION" }`
   → OTP is written to the API console ([DEV-SMS]).
2. `POST /api/auth/register` with that OTP → returns access + refresh token.
3. Use the access token as `Bearer` for `/sessions`, `/logout`, `/change-password`.

## New NuGet packages

- Infrastructure: `BCrypt.Net-Next`, `System.IdentityModel.Tokens.Jwt`
- API: `Microsoft.AspNetCore.Authentication.JwtBearer`

## Ward review of registrations (WARD-04…06, REG-06)

| Use case | Endpoint |
|---|---|
| Queue | `GET /api/ward/enrollments?status=&vendorType=&page=` — pending files: fast-track first, then oldest first. Drafts never appear. |
| Detail | `GET /api/ward/enrollments/{id}` |
| Take a file into review | `POST /api/ward/enrollments/{id}/claim` — `SUBMITTED` → `UNDER_REVIEW`; the vendor can no longer edit it |
| Confirm identity (BR-41) | `POST /api/ward/enrollments/{id}/confirm-identity` |
| Decide | `POST /api/ward/enrollments/{id}/decision` — `APPROVE` / `REJECT` / `MORE_INFO` with a written reason |
| Fast-track check (REG-06) | `GET /api/ward/enrollments/{id}/fast-track-check` — advisory list of met / unmet conditions |

### Registration status machine

One table (`RegistrationStatuses.CanTransition`) governs vendor edits, withdrawals and ward decisions:

~~~
DRAFT ─submit→ SUBMITTED ─claim→ UNDER_REVIEW ─┬→ APPROVED ─→ WITHDRAWN
   │              │                              ├→ REJECTED   (terminal)
   │              ├──────────────────────────────┤→ MORE_INFORMATION_REQUIRED ─edit→ SUBMITTED
   └→ WITHDRAWN   └→ WITHDRAWN                   └→ WITHDRAWN
~~~

- `REJECTED` and `WITHDRAWN` are terminal; the vendor files a new registration.
- Decisions, claims and withdrawals are conditional `UPDATE`s: if another request changed the status
  first the caller gets **409** instead of silently overwriting it.
- `APPROVE` requires the officer's identity confirmation **and** every document in
  `EvidenceTypes.RequiredFor(vendorType)`.

### The registration procedure (HkdProcedure)

The ward's People's Committee acts as the commune-level business registration office:

1. **Receiving.** Every filing (first or after a request for more information) is stamped:
   `submitted_at`, `filing_count`, and `result_due_on` = 03 working days after the day of receipt
   (`BusinessCalendar.AddWorkingDays`). The household is notified and can download the
   *Giấy tiếp nhận hồ sơ và hẹn trả kết quả* (receipt number `{id}.{filing}/TNHS`).
2. **Checking.** The ward detail lists the conditions (`Procedure.Checks`): documents complete,
   identity confirmed, the name not already registered in the ward (prefix "Hộ kinh doanh", case and
   spacing ignored; diacritics count), the business line not in the banned list of Điều 6 Luật Đầu
   tư (a keyword screen) and the fee recorded (`POST /api/ward/enrollments/{id}/fee`: paid with the
   amount and receipt number, or exempt). `APPROVE` is refused while any of them fails. The queue
   flags files past `result_due_on` while the office owes the result (`SUBMITTED`/`UNDER_REVIEW`).
3. **Result.** `APPROVE` issues the *Giấy chứng nhận đăng ký hộ kinh doanh* (`certificate_number`
   `HKD-{ward}-{id}`, `certificate_issued_at`); the household is told to register with the tax
   office, which also sees the new household in the ward's tax hand-over. `MORE_INFO` and `REJECT`
   come with a written *Thông báo* giving the reason.

Documents (.docx): `GET /api/vendor/registrations/{id}/procedure-documents/{kind}` (the household's
own) and `GET /api/ward/enrollments/{id}/procedure-documents/{kind}` (the officer's ward), with
`kind` = `receipt` | `certificate` | `notice`.

## Security behaviour

- **OTP:** 6 digits, HMAC-SHA256 hashed with `Otp:HashKey`, valid 5 minutes, 60 s resend cooldown,
  5 wrong attempts lock the code, at most 5 codes per phone per hour and 10 per day.
- **SMS:** `LoggingSmsSender` is Development-only. Any other environment must set
  `Sms:Provider=Http` and `Sms:Endpoint` (+ `Sms:ApiKey`), or the API refuses to start.
- **Sign-in lockout:** 5 wrong passwords lock the account for 15 minutes
  (`UserAccounts.failed_login_count` / `lockout_until`). Unknown phone numbers cost the same time as
  known ones.
- **Refresh tokens:** rotated atomically; replaying a token that was rotated more than 30 s ago
  revokes every session of that user; a login expires 30 days after it started however often it is
  refreshed. A suspended account loses access on its next request.
- **Passwords:** 8–72 characters (BCrypt ignores anything past 72 bytes).
- **Security history:** `ISecurityEvents` writes sign-in success/failure, lockouts, password
  change/reset and session revocations to `AuditLogs`; password change/reset and a lockout also
  create an in-app `SECURITY_ALERT` notification.
- **Behind a proxy:** list trusted proxy addresses in `ForwardedHeaders:KnownProxies`, otherwise
  every client shares the proxy's address and the per-IP auth limits become one global bucket.

### Configuration added

| Key | Purpose |
|---|---|
| `Otp:HashKey` | server secret for hashing OTP codes (required outside Development) |
| `Sms:Provider`, `Sms:Endpoint`, `Sms:ApiKey`, `Sms:Sender` | SMS gateway (`Http` provider) |
| `ForwardedHeaders:KnownProxies` | trusted reverse-proxy IPs |

### Schema change

`UserAccounts.failed_login_count` and `lockout_until` — rebuild the local database
(`scripts/setup-local-db.ps1 -Recreate`).
