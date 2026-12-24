using Microsoft.Extensions.Caching.Memory;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Infrastructure.Tenancy;

public sealed class MemoryTenantCache : ITenantCache
{
    private static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(5);
    private readonly IMemoryCache _cache;
    private readonly ITenantContext _tenantContext;

    public MemoryTenantCache(IMemoryCache cache, ITenantContext tenantContext)
    {
        _cache = cache;
        _tenantContext = tenantContext;
    }

    public async Task<T> GetOrCreateAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default)
    {
        var scopedKey = TryBuildTenantKey(key);
        if (scopedKey is null)
        {
            // Fail-closed: never cache when no tenant context is active.
            return await factory(cancellationToken);
        }

        if (_cache.TryGetValue(scopedKey, out T? existing) && existing is not null)
        {
            return existing;
        }

        var value = await factory(cancellationToken);
        _cache.Set(scopedKey, value, ttl ?? DefaultTtl);
        return value;
    }

    public async Task<T> GetOrCreateGlobalAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default)
    {
        var globalKey = $"g:{key}";
        if (_cache.TryGetValue(globalKey, out T? existing) && existing is not null)
        {
            return existing;
        }

        var value = await factory(cancellationToken);
        _cache.Set(globalKey, value, ttl ?? DefaultTtl);
        return value;
    }

    public void RemoveGlobal(string key) => _cache.Remove($"g:{key}");

    private string? TryBuildTenantKey(string key)
    {
        if (_tenantContext.TenantId is { } tid && tid != Guid.Empty)
        {
            return $"t:{tid:N}:{key}";
        }

        return _tenantContext.IgnoreTenantFilter ? $"t:platform:{key}" : null;
    }
}
