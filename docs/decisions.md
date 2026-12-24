# Architecture Decision Records (ADRs)

Short, numbered records of significant architectural decisions for SmartOB. Status: **Accepted** unless noted.

---

## ADR-0001 — Target .NET 10 LTS & SDK Pinning

**Context:** SmartOB needs a long-term supported runtime with native OpenAPI, modern Minimal APIs, and strong performance.
**Decision:** Target `net10.0` across all backend projects and pin the SDK in `backend/global.json` with `"rollForward": "latestFeature"`.
**Alternatives rejected:** .NET 8 (older LTS lacking .NET 10 OpenAPI/EF enhancements); STS releases (shorter support lifecycle).
**Consequences:** Predictable builds across dev machines and CI; straightforward LTS upgrade cadence.

---

## ADR-0002 — Monorepo Layout

**Context:** SmartOB spans a modular .NET backend, local/prod Docker infra, operational scripts, docs, and a planned mobile-friendly Angular SPA.
**Decision:** Keep everything in a single monorepo (`/backend`, `/frontend`, `/infra`, `/docs`, `README.md`, `ROADMAP.md`).
**Alternatives rejected:** Polyrepo split (adds cross-repo versioning friction for API contract and doc updates).
**Consequences:** Single atomic PRs update code, migrations, tests, and docs together.

---

## ADR-0003 — Shared-Database Multi-Tenancy with Defense-in-Depth PostgreSQL RLS

**Context:** Multiple organizations (construction/engineering companies) will use SmartOB to manage private store credentials, AI API keys, and procurement orders.
**Decision:** Use a shared PostgreSQL 16 database with `TenantId` columns, dynamic EF Core global query filters, PostgreSQL `ENABLE` + `FORCE ROW LEVEL SECURITY` default-deny policies, `TenantConnectionInterceptor` (`set_config` on every connection open), and a non-superuser runtime role (`smartob_app`).
**Alternatives rejected:** Application-filter-only tenancy (single `IgnoreQueryFilters()` bug leaks data); database-per-tenant (operational overhead for small/medium tenants).
**Consequences:** Every new tenant table migration must enable + force RLS, create `tenant_isolation`, start query indexes with `"TenantId"`, and register in `SecurityReviewTests` and `restore-postgres.sh`.

---

## ADR-0004 — Custom CQRS (No MediatR), FluentValidation & Hand-Written Mapping

**Context:** We want clean vertical feature slices and cross-cutting validation/telemetry pipelines without third-party licensing or reflection-heavy mapping magic.
**Decision:** Implement a lightweight `Dispatcher`/`ISender`/`IPipelineBehavior` in `SmartOB.SharedKernel`, use FluentValidation for request validation, hand-write DTO mapping extensions, and return `Result`/`Result<T>` mapped to RFC 7807 `ProblemDetails`.
**Alternatives rejected:** MediatR & AutoMapper (commercial licensing shifts and hidden runtime mapping failures).
**Consequences:** Minimal boilerplate, compile-time safe mappings, explicit error codes, and zero external mediator dependencies.

---

## ADR-0005 — ASP.NET Core Identity + JWT Bearer + Rotating Refresh Tokens

**Context:** Mobile technicians and approvers need stateless API auth with strong password hashing, lockout protection, and revocable sessions.
**Decision:** Use ASP.NET Core Identity with JWT access tokens (30 min, carrying `tenant_id` and role claims) plus opaque CSPRNG refresh tokens persisted as SHA-256 hashes with single-use rotation. Explicitly enforce lockout (`IsLockedOutAsync` / `AccessFailedAsync` / `ResetAccessFailedCountAsync`) with uniform error responses.
**Alternatives rejected:** Long-lived non-revocable JWTs; custom password hashing.
**Consequences:** Prevents user enumeration and brute-force attacks; refresh token reuse or logout immediately revokes sessions.

---

## ADR-0006 — S3-Compatible Object Storage & Application-Layer AES-256-GCM Encryption

**Context:** SmartOB stores item photos (which may capture job-site/proprietary details) as well as sensitive AI provider API keys and store checkout credentials.
**Decision:** Encrypt all uploaded photos and `[Encrypted]` DB fields at the application layer with AES-256-GCM (`12-byte nonce || ciphertext || 16-byte tag`) before leaving the API. Store photo blobs in S3-compatible storage (LocalStack in dev, S3/R2/MinIO in prod) under sanitized tenant-scoped keys and serve downloads strictly via app-mediated endpoints with `Cache-Control: no-store`.
**Alternatives rejected:** Direct S3 presigned URLs (bypass RBAC/audit and cannot decrypt app-encrypted blobs); plaintext DB secrets.
**Consequences:** Compromised DB dumps or S3 buckets reveal only ciphertext; `Security:FieldEncryptionKey` must be backed up independently in KMS/Vault.

---

## ADR-0007 — Native OpenAPI + Scalar UI

**Context:** Frontend and mobile consumers need accurate, up-to-date API documentation without Swashbuckle compatibility issues on .NET 10.
**Decision:** Use `Microsoft.AspNetCore.OpenApi` + `Scalar.AspNetCore` (`/scalar/v1`), enabled in Development and opt-in elsewhere via `OpenApi:Enabled`.
**Alternatives rejected:** Swashbuckle.AspNetCore; leaving docs permanently public in Production.
**Consequences:** Zero-friction interactive API exploration in dev with zero production attack-surface exposure.

---

## ADR-0008 — Central Package Management & Transitive Pinning

**Context:** Multi-project .NET solutions easily drift in package versions or inherit vulnerable transitive dependencies (`NU190x`).
**Decision:** Centralize all NuGet versions in `backend/Directory.Packages.props` with `ManagePackageVersionsCentrally` and `CentralPackageTransitivePinningEnabled`, and share compiler/analyzer settings in `backend/Directory.Build.props`.
**Alternatives rejected:** Per-`.csproj` version management.
**Consequences:** Single source of truth for dependency upgrades and security patching.

---

## ADR-0009 — Local Dev Infrastructure via Docker Compose

**Context:** Developers need reproducible PostgreSQL 16, S3 storage, and SMTP capture locally without installing host services.
**Decision:** Provide `infra/docker/docker-compose.yml` running `postgres:16-alpine`, `localstack/localstack` (S3), and `axllent/mailpit` (SMTP + Web UI), configured via `.env.example`.
**Alternatives rejected:** Host-installed Postgres/MinIO (MinIO Docker Hub images are no longer anonymously pullable).
**Consequences:** One-command local environment startup matching production primitives.

---

## ADR-0010 — Durable Outbox + `IHostedService` for Background Work

**Context:** Audit retention pruning and asynchronous domain events (e.g., approval notifications, purchase workflows) need reliable background processing without heavy external schedulers.
**Decision:** Persist domain events in an RLS-protected `outbox_messages` table within the same DB transaction and process them via an `IHostedService` worker (`OutboxProcessorWorker`), alongside an opt-in `AuditRetentionWorker`.
**Alternatives rejected:** Hangfire/Quartz external schedulers (extra tables/dependencies unnecessary at initial scale).
**Consequences:** Transactional consistency between business writes and side effects with zero extra infrastructure.

---

## ADR-0011 — Testing Strategy (xUnit + Shouldly + Testcontainers PostgreSQL)

**Context:** PostgreSQL RLS, least-privilege role grants, and EF migrations cannot be verified accurately with EF InMemory or SQLite.
**Decision:** Use xUnit + Shouldly for unit and integration tests, booting the real `Program` with `WebApplicationFactory<Program>` against real `postgres:16-alpine` via `Testcontainers.PostgreSql` and running full EF migrations.
**Alternatives rejected:** EF InMemory / SQLite (skips SQL RLS policies and PostgreSQL dialect); FluentAssertions v8+ (commercial license).
**Consequences:** High-confidence regression tests that prove real RLS isolation and ciphertext storage on every CI run.

---

## ADR-0012 — Tamper-Resistant PII-Free Audit Trail & Data Retention

**Context:** Procurement approvals, credential changes, photo downloads, and authentication events require a trustworthy audit log without leaking PII or secrets.
**Decision:** Record automatic EF mutation metadata (changed property names only, never values) plus explicit `IAuditLogger` events in append-only `audit_logs` (`REVOKE UPDATE ON audit_logs FROM smartob_app`). Keep automatic retention pruning opt-in (`AuditRetention:EnableAutomaticPruning = false`, default 2555 days).
**Alternatives rejected:** Storing full JSON before/after diffs (leaks decrypted secrets/PII into logs).
**Consequences:** Safe compliance audit trail queryable per tenant via `GET /api/v1/audit-logs`.

---

## ADR-0013 — Vendor-Neutral Observability (Native Diagnostics + Host OpenTelemetry)

**Context:** Production debugging requires correlation across HTTP logs, CQRS handlers, SQL queries, and `audit_logs` without locking business modules to a telemetry vendor.
**Decision:** Emit spans and metrics via native `ActivitySource`/`Meter` in `SmartOB.SharedKernel` and wire OpenTelemetry (OTLP/Console opt-in) solely in `SmartOB.Api`. Sanitize incoming `X-Correlation-ID` (`[A-Za-z0-9._-]`, max 64 chars) and enrich scopes strictly with opaque UUIDs.
**Alternatives rejected:** Vendor-specific APM SDKs inside business modules.
**Consequences:** Zero vendor lock-in, PII-safe telemetry, and zero exporter overhead in local dev/CI.

---

## ADR-0014 — Pluggable AI Lookup & Store Auto-Purchase Integrations

**Context:** SmartOB must support multiple AI providers (Gemini, OpenAI/ChatGPT, OpenCode/OpenAI-compatible) for vision+catalog price lookup across prioritized country stores, plus optional automated purchase submission—while staying testable locally and in CI without live paid API keys or real store checkouts.
**Decision:** Define narrow `IAiProductLookupClient`, `IAiProviderHealthClient`, `IStorePurchaseClient`, `IActiveAiProviderReader`, and `IStoreCatalogReader` contracts in `SmartOB.SharedKernel`. Implement real HTTP adapters for Gemini/OpenAI/OpenCode and store checkout webhooks alongside a deterministic `Simulated` provider/mode for Dev and CI testing.
**Alternatives rejected:** Coupling `Orders` directly to `AiProviders`/`Stores` modules (violates module isolation) or hard-coding a single AI vendor.
**Consequences:** Strict module boundaries, easy addition of new AI vendors or store-specific checkout scrapers/APIs, and 100% deterministic automated testing.

---

## ADR-0015 — Pre-Deploy Expand-and-Contract Migrations & DR Scripts

**Context:** Multi-replica API deployments running as least-privilege `smartob_app` must never auto-migrate on startup.
**Decision:** Run `infra/scripts/deploy-migrate.sh` pre-deploy using owner credentials (`SMARTOB_DB`), follow expand-and-contract schema evolution, and ship checksummed `backup-postgres.sh` / `restore-postgres.sh` scripts that re-verify `ENABLE` + `FORCE` RLS on every tenant table after restore.
**Alternatives rejected:** `Database.MigrateAsync()` in `Program.cs` in production.
**Consequences:** Zero-downtime rollouts, safe image rollbacks, and repeatable DR drills.

---

*Baseline conventions (not individually numbered): file-scoped namespaces, `Guid` primary keys, `/api/v1` route prefix, UTC `DateTimeOffset` timestamps, bounded `PagedQuery` defaults.*
