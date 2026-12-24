using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.Stores.Domain;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Modules.Stores.Infrastructure;

public sealed class StoreCatalogReader : IStoreCatalogReader
{
    private readonly SmartObDbContext _db;
    private readonly ITenantCache _cache;

    public StoreCatalogReader(SmartObDbContext db, ITenantCache cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<IReadOnlyList<StoreLookupTarget>> GetOrderedEnabledStoresAsync(
        string countryCode,
        CancellationToken cancellationToken = default)
    {
        var code = countryCode.Trim().ToUpperInvariant();
        return await _db.Set<StoreConfig>()
            .AsNoTracking()
            .Where(s => s.IsEnabled && s.CountryCode == code)
            .OrderBy(s => s.LookupPriority)
            .ThenBy(s => s.Name)
            .Select(s => new StoreLookupTarget(
                s.Id,
                s.Name,
                s.BaseUrl,
                s.CountryCode,
                s.LookupPriority,
                s.AutoPurchaseEnabled,
                s.HasCredentials))
            .ToListAsync(cancellationToken);
    }

    public async Task<StoreCredentialsSnapshot?> GetCredentialsAsync(
        Guid storeConfigId,
        CancellationToken cancellationToken = default)
    {
        var store = await _db.Set<StoreConfig>()
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Id == storeConfigId, cancellationToken);

        return store is null
            ? null
            : new StoreCredentialsSnapshot(
                store.Id,
                store.Name,
                store.BaseUrl,
                store.CountryCode,
                store.AutoPurchaseEnabled,
                store.AutoPurchaseEndpointUrl,
                store.AccountUsername,
                store.AccountSecret);
    }

    public async Task<bool> IsCountryEnabledAsync(string countryCode, CancellationToken cancellationToken = default)
    {
        var code = countryCode.Trim().ToUpperInvariant();
        var codes = await _cache.GetOrCreateGlobalAsync(
            "countries:enabled-codes",
            async ct => await _db.Set<Country>()
                .AsNoTracking()
                .Where(c => c.IsEnabled)
                .Select(c => c.Code)
                .ToListAsync(ct),
            TimeSpan.FromMinutes(30),
            cancellationToken);

        return codes.Contains(code, StringComparer.OrdinalIgnoreCase);
    }
}
