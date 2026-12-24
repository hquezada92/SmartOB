# Performance, Indexing & Caching Standards

## 1. TenantId-Leading Composite Indexes

Every tenant-scoped table uses `"TenantId"`-leading composite B-tree indexes so PostgreSQL satisfies both RLS filtering and primary query sort/filter predicates in a single index scan:

| Table | Composite Indexes |
|---|---|
| `ai_provider_configs` | `(TenantId, IsActive)`, `(TenantId, Name)` |
| `store_configs` | `(TenantId, CountryCode, LookupPriority)`, `(TenantId, IsEnabled)` |
| `orders` | `(TenantId, CreatedAt)`, `(TenantId, Status, CreatedAt)`, `(TenantId, OrderNumber)` |
| `order_items` | `(TenantId, OrderId)` |
| `product_matches` | `(TenantId, OrderItemId, MatchCategory)` |
| `audit_logs` | `(OccurredAt)`, `(TenantId, OccurredAt)`, `(TenantId, EntityType, EntityId)` |
| `outbox_messages` | `(ProcessedAt, OccurredAt)`, `(TenantId, OccurredAt)` |

## 2. Query Hygiene

- All read endpoints execute with `.AsNoTracking()`.
- Collection `.Include(...)` queries (e.g., `Order -> Items -> Matches`) use `.AsSplitQuery()` to avoid Cartesian explosion.
- Paged list queries run `CountAsync()` on the filtered base query **before** attaching `.Include(...)`.
- All list endpoints inherit `PagedQuery` (default `PageSize = 20`, clamped `1..100`).

## 3. Tenant-Safe Caching (`ITenantCache`)

- Global reference catalogs (`GET /api/v1/countries`) use `GetOrCreateGlobalAsync` (`g:countries:enabled`).
- Tenant-scoped cache entries use `t:{tenantId:N}:{key}` and **fail closed** (bypass cache) when no tenant scope is active.
- Decrypted secrets, API keys, store credentials, and decrypted photo bytes are **never** cached in shared memory.
