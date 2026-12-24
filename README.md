# Smart Order Builder (SmartOB)

Smart Order Builder (**SmartOB**) is a multi-tenant SaaS application that streamlines procurement order creation and approval. Field technicians upload or capture photos of needed items, run AI-powered product and price lookups across prioritized country-specific online hardware/building stores (such as Freund, Vidrí, EPA in El Salvador, or US retailers), compare primary and secondary (`Cheapest` / `BestQuality`) matches with direct store product links, and route multi-item orders to an approver—with optional automated purchase submission upon approval.

## Tech Stack

| Layer | Technology |
|---|---|
| Backend | .NET 10 LTS Modular Monolith (Clean Architecture, Minimal APIs, Custom CQRS, FluentValidation) |
| Database | PostgreSQL 16 + EF Core 10 + Defense-in-Depth Row-Level Security (`ENABLE` + `FORCE` RLS) |
| Security | ASP.NET Core Identity, JWT Bearer, Rotating SHA-256 Refresh Tokens, AES-256-GCM at rest |
| Object Storage | S3-compatible storage (`AWSSDK.S3`; LocalStack in dev, S3/R2/MinIO in prod) |
| API Docs | Native `Microsoft.AspNetCore.OpenApi` + Scalar UI (`/scalar/v1`) |
| Observability | Native `ActivitySource`/`Meter` + OpenTelemetry (OTLP/Console opt-in) + JSON probes |
| Testing & CI | xUnit, Shouldly, Testcontainers PostgreSQL, Vitest, Playwright, GitHub Actions, Cobertura coverage gate |
| Frontend | Angular 21 standalone zoneless signal SPA (mobile-first, EN/ES i18n, dark mode, camera capture, unprivileged Nginx) |

## Monorepo Layout

```text
SmartOB/
├── README.md
├── ROADMAP.md
├── SmartOB Features Plan.md
├── .github/workflows/ci.yml
├── docs/                  # Architecture, ADRs, security, observability, DR, runbook
├── infra/
│   ├── docker/            # docker-compose.yml (dev), docker-compose.prod.yml, .env.example
│   ├── scripts/           # deploy-migrate.sh, backup/restore, coverage gate, load-smoke
│   └── loadtest/          # k6 smoke test
└── backend/
    ├── SmartOB.slnx
    ├── src/
    │   ├── SmartOB.SharedKernel/
    │   ├── SmartOB.Infrastructure/
    │   ├── Modules/
    │   │   ├── SmartOB.Modules.Tenancy/
    │   │   ├── SmartOB.Modules.Identity/
    │   │   ├── SmartOB.Modules.AiProviders/
    │   │   ├── SmartOB.Modules.Stores/
    │   │   └── SmartOB.Modules.Orders/
    │   └── SmartOB.Api/
    └── tests/
        ├── SmartOB.UnitTests/
        └── SmartOB.IntegrationTests/
```

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/) (`10.0.100`+, pinned via `backend/global.json`)
- Docker + Docker Compose (for local PostgreSQL, LocalStack S3, Mailpit, and Testcontainers)

## Local Quickstart

```bash
# 1. Start local infrastructure (Postgres 16, LocalStack S3, Mailpit)
cp infra/docker/.env.example infra/docker/.env
docker compose -f infra/docker/docker-compose.yml up -d

# 2. Restore tools & packages, apply EF + RLS migrations
cd backend
dotnet tool restore
dotnet restore SmartOB.slnx
dotnet ef database update --project src/SmartOB.Infrastructure --startup-project src/SmartOB.Api

# 3. Run the API (Development seeds demo tenant, roles, El Salvador/US stores & Simulated AI provider)
dotnet run --project src/SmartOB.Api
# Scalar API Docs: http://localhost:5150/scalar/v1
# Mailpit Web UI:  http://localhost:8025
```

## Documentation Index

- [ROADMAP.md](ROADMAP.md) — Phased implementation plan & Definitions of Done
- [docs/architecture.md](docs/architecture.md) — Modular monolith architecture & boundaries
- [docs/decisions.md](docs/decisions.md) — Architecture Decision Records (ADRs)
- [docs/data-retention.md](docs/data-retention.md) — Audit catalog & retention rules
- [docs/observability.md](docs/observability.md) — Telemetry, correlation IDs, probes
- [docs/security-review.md](docs/security-review.md) — OWASP ASVS L2 baseline & pen-test checklist
- [docs/performance.md](docs/performance.md) — Indexing, pagination & caching rules
- [docs/deployment-and-dr.md](docs/deployment-and-dr.md) — Zero-downtime migrations & DR runbook
- [docs/runbook.md](docs/runbook.md) — Operator entry point, API catalog & incident playbooks
