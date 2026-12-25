using SmartOB.SharedKernel.Domain;

namespace SmartOB.Infrastructure.Integrations;

/// <summary>
/// Tenant-scoped persistent cache of verified product catalog matches (24-72h TTL, governed per AI provider by AppAdmin).
/// Protected by EF global tenant query filter and PostgreSQL ENABLE + FORCE Row-Level Security.
/// </summary>
public sealed class CatalogMatchCacheEntry : ITenantEntity
{
    public Guid Id { get; set; }
    public Guid TenantId { get; set; }
    public string CacheKey { get; set; } = string.Empty;
    public string CountryCode { get; set; } = string.Empty;
    public string NormalizedItemText { get; set; } = string.Empty;
    public string SecondaryStrategy { get; set; } = string.Empty;
    public string MatchesJson { get; set; } = "[]";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? LastHitAt { get; set; }
    public int HitCount { get; set; }
}
