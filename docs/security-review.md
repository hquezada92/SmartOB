# Security Review & OWASP ASVS Level 2 Baseline

## 1. OWASP ASVS Level 2 Control Matrix

| ASVS Area | Status | Implementation / Verification |
|---|---|---|
| **V1 Architecture & Tenancy** | Pass | Strict module boundaries (no cross-module refs); EF global filters + PostgreSQL `ENABLE`/`FORCE` RLS; runtime `smartob_app` non-superuser role (`SecurityReviewTests`). |
| **V2 Authentication** | Pass | ASP.NET Identity PBKDF2, strong password policy, explicit 5-attempt lockout without user enumeration, rotating SHA-256 refresh tokens (`SecurityReviewTests`). |
| **V3 Session Management** | Pass | `ValidateIssuerSigningKey = true`, 30s clock skew, refresh rotation & logout revocation (`AuthAndIsolationTests`). |
| **V4 Access Control** | Pass | Named policies on every route group (`AppAdminOnly`, `TenantAdminOrAbove`, `ApproverOrAbove`, `TechnicianOrAbove`, `AnyAuthenticated`); privilege-escalation guard in user creation. |
| **V5 Validation & Uploads** | Pass | FluentValidation pipeline; MIME allow-list (`image/jpeg`, `image/png`, `image/webp`) + magic-byte signature validation + 10 MB cap + `IVirusScanner` hook + sanitized S3 keys. |
| **V6 Crypto at Rest** | Pass | AES-256-GCM `[Encrypted]` for AI API keys and store checkout credentials; AES-256-GCM for uploaded item photos; fail-closed `StartupSecurityValidator`. |
| **V7 Errors, Logs & Audit** | Pass | RFC 7807 `ProblemDetails`; sanitized `X-Correlation-ID`; append-only `audit_logs` (`REVOKE UPDATE`) with zero PII or secret values. |
| **V8 Caching & Protection** | Pass | `Cache-Control: no-store` on `/api/*`; app-mediated photo downloads; fail-closed `MemoryTenantCache`. |
| **V9 Transport (Prod)** | Pre-prod | Enforced via `UseHttpsRedirection`/`UseHsts` outside Development; requires ingress TLS, Postgres `SslMode=Require`, HTTPS S3, and `ForwardedHeaders` trusted proxies. |
| **V13 Headers & Surface** | Pass | `nosniff`, `DENY`, `Referrer-Policy`, `Permissions-Policy`, strict CORS allow-list, per-IP rate limiting (`20/min` auth, `100/min` API), OpenAPI/Scalar/seeder gated outside Development. |
| **V14 Dependencies** | Pass | Central package management (`Directory.Packages.props`) with `CentralPackageTransitivePinningEnabled`. |

## 2. Residual Pre-Production Requirements

1. Provision unique `Jwt:Key` (>= 32 random bytes) and `Security:FieldEncryptionKey` (32 random bytes base64) in KMS/Secrets Manager and back up the encryption key independently of DB/S3 backups.
2. Rotate `smartob_app` PostgreSQL password from the dev default and enforce `SslMode=Require`.
3. Configure `ForwardedHeaders` known proxy/network CIDRs behind production load balancers.
4. Replace `NoOpVirusScanner` with a ClamAV/ICAP scanner sidecar before public production rollout.
5. Enable S3 Versioning, SSE-KMS, and Object Lock on DR backup buckets.

## 3. Pre-Release Penetration-Test Checklist

- [ ] Cross-tenant IDOR: Tenant A accessing Tenant B orders, photos, stores, or AI configs returns `404` / empty.
- [ ] Privilege escalation: `Technician` blocked from approve/admin routes; `TenantAdmin` blocked from creating `AppAdmin` or reading other tenants.
- [ ] Auth abuse: 5 wrong passwords lock out 6th valid login with uniform error; replayed refresh token rejected; auth burst hits `429`.
- [ ] Upload abuse: HTML/SVG/PDF disguised as PNG/JPEG returns `400`; `../../` filenames sanitized; cross-tenant photo download returns `404`.
- [ ] Injection & headers: CRLF in `X-Correlation-ID` stripped; `/api/*` returns `Cache-Control: no-store`; `/scalar/v1` disabled in Production.
- [ ] DB & storage check: `smartob_app` is non-superuser, sees 0 rows without tenant context, cannot `UPDATE audit_logs`; raw DB secrets & S3 photos are ciphertext.
