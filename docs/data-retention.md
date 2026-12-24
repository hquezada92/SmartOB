# Data Retention & Audit Trail Catalog

## 1. Automatic vs. Explicit Audit Events

| Source | Events Captured | PII/Secret Rule |
|---|---|---|
| EF Core `SaveChanges` (`AuditEntryFactory`) | `Entity.Created`, `Entity.Updated`, `Entity.SoftDeleted` on `BaseEntity` tables (excluding `AuditLog`, `RefreshToken`, `OutboxMessage`) | Records sorted **property names only** in `ChangedFields` (capped at 2000 chars); **never** before/after values or decrypted secrets. |
| `IAuditLogger` (explicit) | `Auth.LoginSucceeded`, `Auth.LoginFailed` (`reason=invalid_password\|locked_out\|inactive\|unknown`), `Auth.TokenRefreshed`, `Auth.LoggedOut`, `User.Created`, `User.StatusChanged`, `AiProvider.Activated`, `Order.PhotoDownloaded`, `Order.Approved`, `Order.Rejected`, `Order.PurchaseSubmitted` | Uses opaque UUIDs, status codes, content type, and byte sizes only. Never persists unknown submitted emails, API keys, store passwords, or original filenames. |

## 2. Immutability

- `audit_logs` has `ENABLE ROW LEVEL SECURITY`, `FORCE ROW LEVEL SECURITY`, and `tenant_isolation` policy.
- `REVOKE UPDATE ON audit_logs FROM smartob_app` is enforced in both EF migrations and `infra/scripts/restore-postgres.sh`.
- Only read-only paged `GET /api/v1/audit-logs` (`TenantAdminOrAbove`) is exposed.

## 3. Retention Baselines

| Data Category | Default Retention | Deletion Strategy |
|---|---|---|
| Orders, items, matches, purchase refs | Indefinite (7+ years financial compliance) | Soft delete only (`IsDeleted`, `DeletedAt`) |
| Uploaded item photos (encrypted S3) | Tied to Order Item lifecycle | Soft-delete DB metadata first, best-effort S3 delete |
| AI provider & store configs | Until deactivated/deleted by tenant admin | Soft delete only; encrypted secrets overwritten/removed when cleared |
| `audit_logs` | 2,555 days (7 years) | Opt-in batched pruning (`AuditRetention:EnableAutomaticPruning = false` by default, `BatchSize = 500`) after cold archival |
| `refresh_tokens` | Revoked/expired tokens | Eligible for periodic cleanup |
