# SmartOB — Roadmap & Progress

Living document. Check items off as they land and keep each **Definition of Done (DoD)** honest.

Legend: ⬜ todo · 🚧 in progress · ✅ done · ⛔ blocked

---

## Confirmed Foundations (see `docs/decisions.md`)
- **Multi-tenancy:** Shared PostgreSQL DB, `TenantId` + EF global query filters + PostgreSQL RLS (`ENABLE` + `FORCE`) + least-privilege `smartob_app` runtime role.
- **Repo:** Monorepo (`/backend`, `/frontend` planned, `/infra`, `/docs`).
- **Backend:** .NET 10 LTS modular monolith, custom CQRS (no MediatR), FluentValidation, hand-written mapping, `Result` → RFC 7807 `ProblemDetails`.
- **Auth & RBAC:** ASP.NET Core Identity + JWT Bearer + rotating SHA-256 refresh tokens; roles `AppAdmin`, `TenantAdmin`, `Approver`, `Technician`.
- **Secrets & Files:** AES-256-GCM `[Encrypted]` encryption for AI API keys & store credentials; S3-compatible encrypted storage (LocalStack dev) + magic-byte validation for uploaded item photos.
- **Integrations:** Pluggable AI providers (`Gemini`, `OpenAi`, `OpenCode`, `Simulated`) and pluggable automated store purchase client with deterministic Dev/Test simulation.

---

## Phase 0 — Foundations ✅
Goal: Compiling skeleton, docs pack, local Docker stack, initial schema + RLS + app role, CI pipeline.
- ✅ Repo layout, `README.md`, `ROADMAP.md`, `docs/architecture.md`, `docs/decisions.md`
- ✅ Solution skeleton (`SharedKernel`, `Infrastructure`, 5 `Modules/*`, `Api`, Unit & Integration tests)
- ✅ `InitialSchema` + `AddRowLevelSecurity` + `AddApplicationRoleAndGrants`
- ✅ Local Docker Compose (Postgres 16, LocalStack S3, Mailpit) + GitHub Actions CI + DR scripts

**DoD:** `dotnet build -c Release` (0 warnings/errors), `dotnet test` (30/30 passing), `has-pending-model-changes` clean, RLS verified as `smartob_app` (`SecurityReviewTests.All_tenant_tables_have_enable_and_force_rls_and_default_deny_as_smartob_app`).

## Phase 1 — Tenancy, Identity & RBAC ✅
Goal: Multi-tenant onboarding, hardened auth, lockout without enumeration, role-based access control.
- ✅ `SmartOB.Modules.Tenancy`: tenant CRUD, default country (`SV` / `US`), current-tenant lookup
- ✅ `SmartOB.Modules.Identity`: login with explicit lockout, rotating refresh tokens, logout, tenant-scoped user management with privilege-escalation guard

**DoD:** Verified by `AuthAndIsolationTests` and `SecurityReviewTests.Five_failed_logins_lock_account_without_enumeration_and_write_audit_entry`.

## Phase 2 — AI Provider Configuration & Store Catalog ✅
Goal: Configure multiple AI providers (with encrypted API keys, active selection, credit/status checks) and prioritized country-specific stores (with encrypted auto-purchase credentials).
- ✅ `SmartOB.Modules.AiProviders`: CRUD, single active provider toggle, encrypted API keys (masked hints only), credits/status check endpoint
- ✅ `SmartOB.Modules.Stores`: seeded Countries (`SV`, `US`), store URLs per country, priority ordering + bulk reorder, encrypted auto-purchase credentials

**DoD:** Verified by `SmartOrderWorkflowTests` and `SecurityReviewTests.Sensitive_db_fields_and_uploaded_photos_are_encrypted_at_rest`.

## Phase 3 — Smart Orders, Encrypted Photos, AI Lookup & Approval Workflow ✅
Goal: End-to-end order lifecycle from field photo upload through AI prioritized store lookup to approver review and optional automated purchase.
- ✅ `SmartOB.Modules.Orders`: multi-item orders (`Draft` → `Submitted` → `Approved`/`Rejected` → `PurchaseSubmitted`/`PartiallyPurchased`/`PurchaseFailed`/`Completed`)
- ✅ Secure item photo upload (magic-byte JPEG/PNG/WebP + virus-scan hook + AES-256-GCM + S3) & app-mediated download
- ✅ AI product lookup in store priority order returning primary match + secondary (`Cheapest` / `BestQuality`) options with direct store product links
- ✅ Match selection recalculating line/order totals, approver approval/rejection, and optional automated purchase submission

**DoD:** Verified by `SmartOrderWorkflowTests.End_to_end_smart_order_photo_ai_lookup_priority_approval_and_auto_purchase` and `SecurityReviewTests.Spoofed_mime_magic_bytes_upload_returns_400`.

## Phase 4 — Audit, Observability, Security Hardening & DR ✅
Goal: Production-grade observability, immutable audit trail, OWASP ASVS L2 verification, and DR tooling.
- ✅ Sanitized `CorrelationIdMiddleware`, `TenantTelemetryMiddleware`, `TelemetryPipelineBehavior`, `/health` & `/ready` JSON probes, OTLP host wiring
- ✅ Append-only PII-free `audit_logs` (`REVOKE UPDATE`), `GET /api/v1/audit-logs`, opt-in `AuditRetentionWorker`
- ✅ `SecurityReviewTests` verifying RLS on all 7 tenant tables, ciphertext in DB/S3, lockout, startup validator, `Cache-Control: no-store`
- ✅ Pre-deploy migration script, checksummed backup/restore scripts with post-restore RLS check, k6/bash load-smoke, full operational docs

**DoD:** `SecurityReviewTests` green, merged line coverage **71.06%** (gate >= 55%), zero `NU190x` warnings, operational docs complete.

## Phase 5 — Mobile-Friendly Angular SPA & E2E ✅
Goal: Mobile-first Angular standalone signal SPA with camera capture, bilingual EN/ES i18n, dark mode, and Playwright E2E tests.
- ✅ Angular 21 standalone zoneless signal SPA under `/frontend` following `angular-multitenant-spa`, `frontend-design`, and `web-design-guidelines`
- ✅ Mobile-friendly order form with camera/file photo capture (`capture="environment"`), secure blob photo preview (`URL.revokeObjectURL`), AI lookup comparison cards (`PrimaryPriority`, `Cheapest`, `BestQuality`), and direct external store link buttons
- ✅ Admin screens for AI providers (status/credits + active toggle), Stores (country filter `SV`/`US`, priority up/down reordering, encrypted credentials), Users & Roles, and read-only Audit Logs
- ✅ Approver queue with match switching, live total recalculation, and one-click Approve / Approve & Auto-Purchase / Reject
- ✅ Hardened unprivileged Nginx container (`frontend/Dockerfile`, `frontend/nginx.conf`), CI `frontend` job, Vitest unit tests (8/8 passing), and Playwright E2E specs (`frontend/e2e/`)

**DoD:** `npx ng test --watch=false` (5 files / 8 tests passed), `npx ng build --configuration production` (0 errors, 85.6 kB initial gzipped), CI `frontend` job wired.
