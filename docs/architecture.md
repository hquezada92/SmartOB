# SmartOB Architecture Guide

## 1. Architectural Style

SmartOB is a **.NET 10 LTS Modular Monolith** structured around Clean Architecture and vertical feature slices inside isolated modules. A single deployable API (`SmartOB.Api`) hosts all modules with strict compile-time dependency boundaries so any module can be extracted into a separate service later if scale demands it.

## 2. Project Dependency Graph

```text
SmartOB.Api  ──►  Modules/*  ──►  SmartOB.Infrastructure  ──►  SmartOB.SharedKernel
     │                │                      ▲                          ▲
     └────────────────┴──────────────────────┴──────────────────────────┘
```

- **`SmartOB.SharedKernel`**: Zero EF Core or infrastructure dependencies. Contains base entities, custom CQRS dispatcher & pipeline behaviors, `Result`/`Result<T>` + RFC 7807 `ProblemDetails` mapping, bounded paging, RBAC policy/role constants, magic-byte validation, native telemetry definitions, and cross-module integration contracts (`IActiveAiProviderReader`, `IStoreCatalogReader`, `IAiProductLookupClient`, `IStorePurchaseClient`).
- **`SmartOB.Infrastructure`**: Owns `SmartObDbContext` (inheriting `IdentityDbContext<ApplicationUser, ApplicationRole, Guid>`), PostgreSQL RLS connection interceptor, AES-256-GCM encryption service, S3-compatible file storage, SMTP mail sender, PII-safe audit logger & retention worker, durable outbox publisher & processor, AI provider HTTP/simulator router, and store purchase client.
- **`Modules/*`**: Feature-isolated business modules. **Modules NEVER reference each other.**
  - Cross-module reads use narrow read-only interfaces declared in `SharedKernel/Integrations/`.
  - Cross-module side effects use `IDomainEventPublisher` (persisted via durable outbox + `IHostedService`).
- **`SmartOB.Api`**: Composition root wiring DI, middleware pipeline, RBAC policies, rate limiting, security headers, OpenAPI/Scalar, health probes, and Minimal API route groups.

## 3. Module Responsibility Table

| Module | Tables | Key Responsibilities |
|---|---|---|
| `SmartOB.Modules.Tenancy` | `tenants` | Organization/tenant onboarding, country defaults, status management |
| `SmartOB.Modules.Identity` | `AspNetUsers`, `AspNetRoles`, `refresh_tokens` | Login with explicit lockout, JWT + rotating SHA-256 refresh tokens, tenant-scoped user provisioning |
| `SmartOB.Modules.AiProviders` | `ai_provider_configs` | Multi-provider AI setup (Gemini, OpenAI, OpenCode, Simulated), encrypted API keys, active selection, credit/status checks |
| `SmartOB.Modules.Stores` | `countries`, `store_configs` | Supported countries (`SV`, `US`), prioritized online store URLs, encrypted auto-purchase credentials |
| `SmartOB.Modules.Orders` | `orders`, `order_items`, `product_matches` | Multi-item orders, encrypted photo uploads, prioritized AI lookup with `Cheapest`/`BestQuality` secondary matches & direct store URLs, approval workflow, optional auto-purchase |
| `SmartOB.Infrastructure` | `audit_logs`, `outbox_messages` | Tamper-resistant PII-free audit trail, durable domain-event outbox |

## 4. Request Lifecycle (CQRS + Result)

1. Minimal API endpoint under `/api/v1/<resource>` enforces named RBAC policy and forwards command/query via `ISender.SendAsync(...)`.
2. `TelemetryPipelineBehavior` (outermost) starts `CQRS <RequestName>` span, records counters/histograms, and flags slow requests (>= 500 ms).
3. `ValidationBehavior` executes all FluentValidation `IValidator<TRequest>` validators and short-circuits invalid requests into `Result.Failure(...)`.
4. Feature handler performs tenant-scoped persistence/integrations and returns `Result` / `Result<T>` without throwing exceptions for expected business errors.
5. `result.ToHttp()` maps failures to RFC 7807 `ProblemDetails` (`400`, `401`, `403`, `404`, `409`, `503`); unexpected exceptions are caught by `GlobalExceptionHandler`.

## 5. Multi-Tenancy (Defense in Depth)

- **Layer 1 — EF Core Global Query Filters:** Every `ITenantEntity` is filtered by `IgnoreTenantFilter || e.TenantId == CurrentTenantId`, combined with `!e.IsDeleted` for `ISoftDeletable`.
- **Layer 2 — PostgreSQL Row-Level Security:** Every tenant-owned table (plus `audit_logs` and `outbox_messages`) has `ENABLE ROW LEVEL SECURITY`, `FORCE ROW LEVEL SECURITY`, and a default-deny `tenant_isolation` policy (`USING` + `WITH CHECK`).
- **Least-Privilege Runtime Role:** Migrations run as owner `smartob`; the runtime API connects as non-superuser `smartob_app` (DML-only, `UPDATE` revoked on `audit_logs`).
- **Connection Pooling Safety:** `TenantConnectionInterceptor` sets `app.bypass_rls` and `app.tenant_id` via `set_config` on every connection open.

## 6. Security & Encryption

- **At-Rest Field Encryption:** `[Encrypted]` properties (`AiProviderConfig.ApiKey`, `StoreConfig.AccountUsername`, `StoreConfig.AccountSecret`) are transparently encrypted with AES-256-GCM before hitting PostgreSQL. Plaintext secrets are never returned by API endpoints.
- **Encrypted Photo Storage:** Item photos undergo MIME allow-list, magic-byte signature verification (`JPEG`, `PNG`, `WebP`), virus-scan hook, SHA-256 hashing, AES-256-GCM encryption, and sanitized tenant-scoped S3 keys. Downloads are app-mediated with `Cache-Control: no-store`.
- **Fail-Closed Startup:** `StartupSecurityValidator` blocks non-Development startup if `Jwt:Key` or `Security:FieldEncryptionKey` are missing, weak, or dev placeholders.

## 7. Conventions

- File-scoped namespaces matching folder paths; `Guid` primary keys; versioned `/api/v1/*` routes.
- Hand-written mapping extensions (`ToResponse()`, `ToEntity()`) — no AutoMapper.
- Bounded paging (`PagedQuery`: default 20, clamped 1..100) on all collection endpoints.
- `.AsNoTracking()` on all read queries; `.AsSplitQuery()` on collection `.Include(...)`; `CountAsync()` before `.Include(...)`.
