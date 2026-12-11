<div align="center">

# StreetBiz Backend

**REST API and real-time hub for StreetBiz, the sidewalk-vendor management and marketplace platform for the wards of Đà Nẵng.**

[![CI](https://github.com/zawy2004/StreetBiz-BE/actions/workflows/ci.yml/badge.svg?branch=develop)](https://github.com/zawy2004/StreetBiz-BE/actions/workflows/ci.yml)
[![Deploy](https://github.com/zawy2004/StreetBiz-BE/actions/workflows/deploy-vps.yml/badge.svg?branch=main)](https://github.com/zawy2004/StreetBiz-BE/actions/workflows/deploy-vps.yml)
![.NET 8](https://img.shields.io/badge/.NET-8.0_LTS-512BD4?logo=dotnet&logoColor=white)
![SQL Server](https://img.shields.io/badge/SQL_Server-2022-CC2927?logo=microsoftsqlserver&logoColor=white)
![Docker](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)

[Web app](https://www.streetbiz.id.vn) · [API health](https://api.103-78-1-179.sslip.io/health) · [Frontend repo](https://github.com/zawy2004/StreetBiz-FE) · [Mobile app repo](https://github.com/zawy2004/StreetBiz-App) · [Deployment guide](docs/deploy-vps.md)

</div>

---

## Contents

- [Overview](#overview)
- [Features](#features)
- [Tech stack](#tech-stack)
- [Architecture](#architecture)
- [Getting started](#getting-started)
- [Configuration](#configuration)
- [Database](#database)
- [Testing](#testing)
- [Deployment](#deployment)
- [Branches and releases](#branches-and-releases)
- [Project structure](#project-structure)
- [Documentation](#documentation)

## Overview

StreetBiz digitises how a ward licenses and supervises street vendors, and gives those
vendors an online storefront. One API serves the web app and the mobile app, for five roles:

| Role | What they do |
| --- | --- |
| **Vendor** (household business) | Registers the business with eKYC, rents a sidewalk slot, pays fees, runs a storefront, takes orders, files household tax |
| **Customer** | Finds vendors on the map, checks a permit by QR, orders and pays, rates and reports |
| **Ward authority** | Reviews registrations, manages slots and pricing zones, issues digital permits, collects fees, patrols, records violations and issues penalty decisions |
| **Platform administrator** | Manages categories, moderates content, resolves complaints, sees the platform dashboard |
| **Guest** | Browses the public map and scans a printed price-board QR code |

## Features

| Area | Highlights |
| --- | --- |
| **Identity** | Phone + password or phone + OTP sign-in, OTP by SMS through SpeedSMS.vn, JWT with rotating refresh tokens, session and login history, rate limiting |
| **Onboarding** | Household business registration with its documents and VNPT eKYC (CCCD OCR, liveness), ward review queue with full audit trail |
| **Sidewalk slots** | Pricing zones with street segments and areas, slot proposals, holds, rental applications, contracts, renewals, transfers, address changes, geocoding with Nominatim and Esri |
| **Permits** | Digital permits with signed QR codes, a public verification page and a patrol scan log |
| **Food safety** | The food-safety (ATTP) certificate dossier, a prefilled application form, ward decisions, and the result shown on the QR check |
| **Fees and payments** | Fee schedules, reminders, invoices and receipts, payOS (VietQR) paid straight to each household or ward, MoMo and ZaloPay adapters, payout-account changes approved by the ward |
| **Violations and penalties** | Violation records, penalty decisions, reductions and waivers by decision number, payment to the State Treasury with statement import and matching |
| **Marketplace** | Storefronts, menus, cart, prepaid orders, pickup range checks, refunds, order complaints, ratings |
| **Real time** | SignalR for order status and chat, with polling fallback on the clients |
| **AI assistance** | Gemini and Groq with key rotation for seller, customer and ward assistants, a chatbot grounded in a reviewed knowledge base (embeddings) with voice input, compliance suggestions |
| **Household tax** | Revenue tracking, tax policies and the tax overview for household businesses |
| **Notifications** | In-app notifications, Expo push to the mobile app, transactional email, Discord alerts for payment incidents |
| **Reporting** | Ward collection reports and dashboards, platform dashboard, Excel, Word and PDF export |

## Tech stack

| Layer | Technology |
| --- | --- |
| Runtime | .NET 8 (LTS), ASP.NET Core Web API, SignalR |
| Application | MediatR 12 (CQRS), FluentValidation 12, AutoMapper |
| Data | Entity Framework Core 8 (database-first), SQL Server 2022, NetTopologySuite |
| Auth | JWT bearer with rotating refresh tokens, BCrypt password hashes |
| Logging and health | Serilog, ASP.NET Core health checks |
| Documents and images | ClosedXML, DocumentFormat.OpenXml, QuestPDF, PdfSharpCore with MigraDoc, ImageSharp |
| Integrations | SpeedSMS.vn, VNPT eKYC, Gemini, Groq, payOS, MoMo, ZaloPay, Nominatim, Esri geocoding, Expo Push, SMTP (MailKit), Discord webhooks |
| Tests | xUnit, FluentAssertions, Moq, WebApplicationFactory, SQLite in-memory |
| Delivery | Docker, GitHub Actions, GHCR, Caddy (automatic HTTPS) |

## Architecture

Clean Architecture with dependencies pointing inward:

~~~text
             ┌──────────────────────────┐
             │       StreetBiz.API       │  Controllers, SignalR hubs, auth, rate limits
             └────────────┬─────────────┘
                          │
        ┌─────────────────┴──────────────────┐
        ▼                                    ▼
┌────────────────────┐          ┌────────────────────────┐
│ StreetBiz.          │◄─────────│ StreetBiz.             │  EF Core, SMS, payments,
│ Application         │          │ Infrastructure         │  AI, storage, geocoding
│ (use cases, CQRS)   │          └────────────────────────┘
└─────────┬──────────┘
          ▼
┌────────────────────┐
│ StreetBiz.Domain    │  No framework dependencies
└────────────────────┘
~~~

Each use case is a MediatR command or query with its own FluentValidation validator, run by
a shared validation pipeline behaviour. See [docs/architecture.md](docs/architecture.md).

## Getting started

### Prerequisites

- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- SQL Server 2022 (LocalDB, Developer edition or the Docker image)
- Optional: Docker Desktop, `dotnet-ef` 8.x

### 1. Build the database

~~~powershell
# Stop the API first: an open connection blocks DROP DATABASE.
powershell -ExecutionPolicy Bypass -File scripts/setup-local-db.ps1 -Recreate
~~~

This builds `StreetBizDB` on LocalDB from `db/StreetBiz_SQL_Server.sql` and loads the demo seed.
Pass `-Database <name>` to build a separate throwaway database, for example for end-to-end tests.

> [!WARNING]
> `-Recreate` drops the database. Never run it against a shared or production database.

### 2. Point the API at it

~~~powershell
dotnet user-secrets --project src/StreetBiz.API set "ConnectionStrings:StreetBizDB" "<connection-string>"
~~~

### 3. Run

~~~powershell
dotnet run --project src/StreetBiz.API --launch-profile https
~~~

| URL | Purpose |
| --- | --- |
| `https://localhost:7147/swagger` | Swagger UI (Development only) |
| `https://localhost:7147/health` | Health check, including SQL Server |
| `http://localhost:5023` | The same API over plain HTTP. The `http` launch profile serves only this port; the mobile app uses it in development |

### Demo accounts

The demo seed creates these accounts for a **local** database. Every password is `Password123!`.

> [!IMPORTANT]
> These passwords are public. A server built with the demo seed must change every one of them before
> anyone else gets the link (see [docs/deploy-vps.md](docs/deploy-vps.md)); the production accounts do not use them.

**By role**

| Role | Phone |
| --- | --- |
| Platform administrator | `0900000001` |
| Ward authority (Hải Châu) | `0983000001` |
| Vendor, approved with a permit and storefront | `0905000101` |
| Vendor, registration awaiting review | `0905000105` |
| Vendor with no registration yet (registration wizard) | `0905000103` |
| Customer | `0905000201` |

**By ward function** (registration procedure, Hải Châu, ward 10). A ward officer works the files
through the functions held in `WardStaffFunctions`. An officer of another ward with no row holds
all three.

| Function | Phone | What it can do |
| --- | --- | --- |
| RECEPTION + SPECIALIST + APPROVER | `0983000001` | Every step |
| RECEPTION only | `0983000005` | Receive or send back for supplements, assign a specialist, check a household authorisation |
| SPECIALIST only | `0983000004` | Confirm identity against the original card, write the opinion, check authorisation, post-audit |
| APPROVER only | `0983000006` | Assign, decide (approve / supplement / refuse), post-audit |

**By vendor level** (vendor level ladder 0–5, `GET /api/vendor/level`)

| Level | Name | Phone |
| --- | --- | --- |
| 0 | Tài khoản | `0905000108` |
| 1 | Xác minh danh tính | `0905000104` |
| 2 | Hồ sơ hộ kinh doanh đã duyệt | `0905000101` |
| 3 | Đủ điều kiện thuê ô | `0905000102`, `0905100003` |
| 4 | Đã kiểm tra thực địa | `0905100001` |
| 5 | Uy tín | `0905100002` |

**For the five end-to-end scenarios**: `0905109001` to `0905109004` are Hải Châu vendors with no
registration, one per scenario 1–4. The steps are in
[docs/testing/registration-e2e-scenarios.md](docs/testing/registration-e2e-scenarios.md).

Every certificate, household code and sidewalk permit the demo issues is a simulation and prints
"Bản mô phỏng phục vụ đồ án – không có giá trị pháp lý". Nothing connects to VNeID, the national
population database, the business registration system or the tax system. payOS runs in its test
environment only.

The full list and the scenario behind it are in [docs/database.md](docs/database.md#demo-data).

### Run with Docker

~~~powershell
Copy-Item .env.example .env   # then fill in the placeholders
docker compose up --build
~~~

The Compose SQL Server container only starts the engine. It never creates, migrates or
seeds `StreetBizDB`.

## Configuration

Secrets never go into `appsettings*.json` in Git. Locally they live in user-secrets or the
ignored `appsettings.Development.json`. On the server they go in `api.env`, with `__` as the
section separator (for example `Sms__ApiKey`).

| Section | Purpose | Required in Production |
| --- | --- | :---: |
| `ConnectionStrings:StreetBizDB` (or `STREETBIZ_DB_CONNECTION`) | SQL Server | ✅ |
| `Jwt:SigningKey` | Access-token signing | ✅ |
| `Otp:HashKey` | HMAC key for stored OTP codes | ✅ |
| `Permit:SigningKey` | Signs permit QR codes (at least 32 characters) | ✅ |
| `OrderPickup:SigningKey` | Signs order pickup codes (at least 32 characters) | ✅ |
| `Sms` | SpeedSMS.vn `ApiKey` (access token), `SmsType` (2 = random number) | For OTP |
| `Cors:AllowedOrigins` | Web origins allowed to call the API | ✅ |
| `Payments:PayOs` | Credential encryption key, webhook and return URLs | For payOS |
| `AiCompliance` | VNPT eKYC, Gemini and Groq keys | For AI features |
| `Email` | SMTP account for transactional email. Off until `Enabled` is `true` | For email |
| `Push` | Expo access token for push notifications to the mobile app | For push |
| `Alerts` | Discord webhook for payment alerts | Optional |

The API refuses to start outside Development when a signing or hash key is missing.
[deploy/vps/api.env.example](deploy/vps/api.env.example) lists every setting with comments.

## Database

`StreetBizDB` is **database-first**. The API never creates or changes the schema.

| Script | Contents |
| --- | --- |
| `db/StreetBiz_SQL_Server.sql` | Schema, reference data (94 wards of Đà Nẵng), EF history stamp |
| `db/StreetBiz_Demo_Seed.sql` | Demo accounts and scenario (development only) |

A schema change edits those two files and the EF model together. EF migrations,
`EnsureCreated` and `Migrate` are not used. Because nothing migrates the schema, a change must
also be applied to the production database by hand before the release that needs it. See
[docs/database.md](docs/database.md).

## Testing

~~~powershell
dotnet test StreetBiz.Backend.sln -c Release
~~~

| Project | Covers |
| --- | --- |
| `StreetBiz.Domain.Tests` | Domain rules |
| `StreetBiz.Application.Tests` | Handlers, validators and pipeline behaviours |
| `StreetBiz.Infrastructure.Tests` | Repositories on SQLite, adapters (SpeedSMS, payOS, AI) with fake HTTP |
| `StreetBiz.API.Tests` | HTTP endpoints through `WebApplicationFactory` |

The suite has about 4,000 tests and needs no SQL Server: data access runs on SQLite in memory.
CI runs it and builds the Docker image on every pull request. The browser journeys in
[StreetBiz-FE](https://github.com/zawy2004/StreetBiz-FE/tree/develop/e2e) run against this API with a
real SQL Server. Manual test scripts and a Postman collection are in [docs/testing/](docs/testing/).

## Deployment

~~~text
push to main ──► GitHub Actions: test ─► build image ─► push to GHCR ─► SSH deploy
                                                                           │
                    VPS (Ubuntu, Docker Compose)                            ▼
                    ┌──────────┐   ┌───────────────┐   ┌──────────────────────┐
  HTTPS ──────────► │  Caddy   │──►│ StreetBiz API │──►│ SQL Server 2022      │
                    └──────────┘   └───────────────┘   │ (internal network)   │
                                                       └──────────────────────┘
~~~

- `deploy/vps/deploy.sh` pulls the new image and rolls back by itself when the health check fails.
- `deploy/vps/backup.sh` backs up the database and uploaded files every night.
- The web app is hosted separately on Vercel, and the mobile app is built with EAS.

The full server setup is in [docs/deploy-vps.md](docs/deploy-vps.md).

## Branches and releases

| Branch | Role |
| --- | --- |
| `feature/*`, `fix/*` | Work in progress, merged into `develop` by pull request |
| `develop` | Integration branch. CI runs on every pull request and push |
| `main` | Release branch. A push deploys the API to the VPS |

A release is a pull request from `develop` into `main`:

1. Compare the schema script between `main` and `develop`, and apply any new DDL to the production database
   (run `backup.sh` first).
2. Merge the pull request. The deploy workflow tests, builds, pushes the image and deploys it.
3. Check `/health`.

Release the API before the web and mobile clients that depend on it.

## Project structure

~~~text
StreetBiz-BE/
├── src/
│   ├── StreetBiz.Domain/           Entities and domain rules
│   ├── StreetBiz.Application/      Use cases (commands, queries, validators)
│   ├── StreetBiz.Infrastructure/   EF Core, external services, storage
│   └── StreetBiz.API/              Controllers, SignalR hubs, startup
├── tests/                          Unit, integration and API tests
├── db/                             Schema and demo seed scripts
├── deploy/vps/                     Production Compose stack, Caddyfile, deploy and backup scripts
├── scripts/                        Local database setup and end-to-end helpers
├── docs/                           Feature, operations and testing documentation
├── Dockerfile
└── docker-compose.yml              Local development stack
~~~

## Documentation

| Topic | Documents |
| --- | --- |
| Foundations | [Architecture](docs/architecture.md) · [Database](docs/database.md) · [Deployment](docs/deploy-vps.md) |
| Vendors and wards | [Auth and onboarding](docs/auth-vendor-onboarding.md) · [Sidewalk slot rental](docs/sidewalk-slot-rental.md) · [Ward slot workflows](docs/ward-slot-workflows.md) · [Registration integrity](docs/ward-registration-integrity-and-report-summary.md) |
| Money | [Fees, payments and invoicing](docs/fee-payment-invoicing.md) · [payOS](docs/payos-payments.md) · [Household tax](docs/household-tax.md) · [Business calendar](docs/business-calendar.md) |
| Marketplace | [Customer discovery](docs/customer-discovery.md) · [Community vendor workflows](docs/community-vendor-workflows.md) · [Commerce orders](docs/commerce-order-workflows.md) · [Order tracking and pickup range](docs/order-tracking-pickup-range.md) · [Marketplace completion](docs/marketplace-completion-workflows.md) |
| Administration | [Platform administration](docs/platform-administration-workflows.md) · [Transactional email](docs/transactional-email.md) |
| AI | [AI assistance](docs/ai-marketplace-assistance.md) · [Chatbot architecture](docs/chatbot-architecture.md) · [Chatbot runbook](docs/chatbot-runbook.md) · [Voice design](docs/chatbot-voice-design.md) · [Reliability upgrade](docs/chatbot-reliability-upgrade.md) · [UI upgrade](docs/chatbot-ui-upgrade.md) · [Vendor preview](docs/chatbot-vendor-preview.md) · [Image latency fix](docs/chatbot-image-latency-fix.md) |
| Testing | [docs/testing/](docs/testing/) |

---

<div align="center">
<sub>StreetBiz is a capstone project. The frontend and mobile app live in their own repositories.</sub>
</div>
