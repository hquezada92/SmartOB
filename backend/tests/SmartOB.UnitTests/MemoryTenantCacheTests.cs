using Microsoft.Extensions.Caching.Memory;
using Shouldly;
using SmartOB.Infrastructure.Tenancy;
using Xunit;

namespace SmartOB.UnitTests;

public sealed class MemoryTenantCacheTests
{
    [Fact]
    public async Task Cache_isolates_values_by_tenant_and_fails_closed_without_context()
    {
        using var memory = new MemoryCache(new MemoryCacheOptions());

        var tenantA = Guid.NewGuid();
        var tenantB = Guid.NewGuid();

        var cacheA = new MemoryTenantCache(memory, new SystemTenantContext(tenantA, ignoreTenantFilter: false));
        var cacheB = new MemoryTenantCache(memory, new SystemTenantContext(tenantB, ignoreTenantFilter: false));
        var anonymousCache = new MemoryTenantCache(memory, new SystemTenantContext(null, ignoreTenantFilter: false));

        var valA = await cacheA.GetOrCreateAsync("summary", _ => Task.FromResult("tenant-a-data"));
        var valB = await cacheB.GetOrCreateAsync("summary", _ => Task.FromResult("tenant-b-data"));

        valA.ShouldBe("tenant-a-data");
        valB.ShouldBe("tenant-b-data");

        // Anonymous context must fail-closed (never read or write tenant cache)
        var calls = 0;
        var anon1 = await anonymousCache.GetOrCreateAsync("summary", _ => Task.FromResult($"anon-{++calls}"));
        var anon2 = await anonymousCache.GetOrCreateAsync("summary", _ => Task.FromResult($"anon-{++calls}"));
        anon1.ShouldBe("anon-1");
        anon2.ShouldBe("anon-2");
    }
}
