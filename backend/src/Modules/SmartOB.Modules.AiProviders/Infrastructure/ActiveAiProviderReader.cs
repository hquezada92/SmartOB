using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.AiProviders.Domain;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Modules.AiProviders.Infrastructure;

public sealed class ActiveAiProviderReader : IActiveAiProviderReader
{
    private readonly SmartObDbContext _db;

    public ActiveAiProviderReader(SmartObDbContext db) => _db = db;

    public async Task<ActiveAiProviderSnapshot?> GetActiveAsync(CancellationToken cancellationToken = default)
    {
        var active = await _db.Set<AiProviderConfig>()
            .AsNoTracking()
            .Where(p => p.IsActive)
            .OrderByDescending(p => p.UpdatedAt ?? p.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        return active is null
            ? null
            : new ActiveAiProviderSnapshot(
                active.Id,
                active.Name,
                active.ProviderKind,
                active.BaseUrl,
                active.ModelName,
                active.ApiKey,
                active.MaxParallelStores,
                active.CatalogCacheTtlHours);
    }
}
