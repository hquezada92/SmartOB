# SmartOB Operations Runbook

## 1. Documentation Index

| Document | Purpose |
|---|---|
| [README.md](../README.md) | Overview, tech stack, local quickstart |
| [ROADMAP.md](../ROADMAP.md) | Phased progress & Definitions of Done |
| [architecture.md](architecture.md) | Modular monolith design & strict boundaries |
| [decisions.md](decisions.md) | Numbered ADRs (ADR-0001..ADR-0015) |
| [data-retention.md](data-retention.md) | Audit catalog & retention policy |
| [observability.md](observability.md) | Correlation IDs, telemetry signals, probes |
| [security-review.md](security-review.md) | OWASP ASVS L2 pass & pen-test checklist |
| [performance.md](performance.md) | Indexing, query hygiene & caching |
| [deployment-and-dr.md](deployment-and-dr.md) | Pre-deploy migrations & backup/restore |

## 2. API Endpoint & Authorization Catalog (`/api/v1`)

| Module | Base Route | Policy | Key Operations |
|---|---|---|---|
| Probes | `/health`, `/ready` | Anonymous | Liveness & DB readiness JSON checks |
| Identity (Auth) | `/api/v1/auth` | Anonymous (`/login`, `/refresh`) / `AnyAuthenticated` (`/logout`, `/me`) | Login w/ lockout, rotating refresh, logout, profile |
| Identity (Users) | `/api/v1/users` | `TenantAdminOrAbove` | Paged user list, tenant-scoped user create, activate/deactivate |
| Tenancy | `/api/v1/tenants` | `AppAdminOnly` (CRUD) / `AnyAuthenticated` (`/current`) | Tenant onboarding, list, current tenant profile |
| AI Providers | `/api/v1/ai-providers` | `TechnicianOrAbove` (read) / `TenantAdminOrAbove` (write) | Manage Gemini/OpenAI/OpenCode/Simulated APIs, set active, check status & credits |
| Countries | `/api/v1/countries` | `AnyAuthenticated` | Cached supported countries list (`SV`, `US`) |
| Stores | `/api/v1/stores` | `TechnicianOrAbove` (read) / `TenantAdminOrAbove` (write) | Manage store URLs by country, priority ordering, encrypted auto-purchase credentials |
| Orders | `/api/v1/orders` | `TechnicianOrAbove` (create/upload/lookup/submit) / `ApproverOrAbove` (approve/reject/purchase) | Multi-item orders, encrypted photos, prioritized AI lookup (`Cheapest`/`BestQuality` + store URLs), approval & auto-purchase |
| Audit Logs | `/api/v1/audit-logs` | `TenantAdminOrAbove` | Read-only paged tenant audit trail |

## 3. Quality Gates & Load Testing

```bash
cd backend
dotnet restore SmartOB.slnx
dotnet build SmartOB.slnx -c Release --no-restore
dotnet test SmartOB.slnx -c Release --no-build --collect:"XPlat Code Coverage" --logger trx --results-directory TestResults
python3 ../infra/scripts/check-coverage.py TestResults --min-line-rate 55
dotnet ef migrations has-pending-model-changes --project src/SmartOB.Infrastructure --startup-project src/SmartOB.Api

# Smoke load test against running API
../infra/scripts/load-smoke.sh
```

## 4. Recommended Production Alerts

| Signal | Threshold | Action |
|---|---|---|
| `GET /ready` non-200 | > 2 consecutive probes | Run Playbook B |
| HTTP 5xx rate | > 1% over 5 min | Inspect correlation IDs & traces |
| `smartob.cqrs.request.duration` p95 | > 500 ms | Check slow SQL / AI provider latency |
| HTTP 429 on `/api/v1/auth/*` | > 50 / 5 min | Run Playbook C |
| Outbox / retention worker errors | Any recurring failure | Check DB connectivity & dead-lettered outbox rows |

## 5. Incident Playbooks

- **A. API Fails to Start in Production:** Check `StartupSecurityValidator` logs (`Jwt:Key` >= 32 bytes, valid 32-byte base64 `Security:FieldEncryptionKey`, non-placeholder values) and DB SSL/credentials.
- **B. `/ready` Returns 503:** Verify `/health` returns `200`, check PostgreSQL reachability, `pg_stat_activity` connection saturation, or migration locks.
- **C. Suspected Brute-Force / Unauthorized Access:** Query `audit_logs` by `CorrelationId` / `Action = 'Auth.LoginFailed'`, verify lockout and `429` limits, revoke affected `refresh_tokens`, and rotate `Jwt:Key` if signing material is suspected.
- **D. Bad Release Rollback:** Roll back the container image / Blue-Green route against the expand-and-contract schema; never execute destructive down-migrations in production.
