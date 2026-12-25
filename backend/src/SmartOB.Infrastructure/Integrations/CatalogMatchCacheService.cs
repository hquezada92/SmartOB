using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using SmartOB.Infrastructure.Persistence;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Infrastructure.Integrations;

public static class CatalogCacheKeyBuilder
{
    private static readonly HashSet<string> StopWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "de", "del", "la", "las", "el", "los", "para", "con", "sin", "en", "un", "una", "y", "o",
        "the", "for", "with", "without", "of", "in", "a", "an", "and", "or",
    };

    public static (string CacheKey, string NormalizedItemText) Build(
        string countryCode,
        SecondaryMatchStrategy strategy,
        IReadOnlyList<StoreLookupTarget> orderedStores,
        string itemName,
        string? description,
        string? photoSha256Hash)
    {
        var normalizedItem = NormalizeItemText(itemName, description);
        var normalizedCountry = countryCode.Trim().ToUpperInvariant();
        var storeFingerprint = string.Join(
            ",",
            orderedStores
                .OrderBy(s => s.LookupPriority)
                .ThenBy(s => s.StoreConfigId)
                .Select(s => $"{s.StoreConfigId:N}:{s.LookupPriority}"));

        // When a photo is attached, bind the cache key to PhotoSha256Hash so two different photos
        // sharing a vague label (e.g. "Lampara") can NEVER collide.
        var photoPart = string.IsNullOrWhiteSpace(photoSha256Hash)
            ? "photo:none"
            : $"photo:{photoSha256Hash.Trim().ToLowerInvariant()}";

        var rawMaterial = $"v1|{normalizedCountry}|{strategy}|{storeFingerprint}|{normalizedItem}|{photoPart}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawMaterial))).ToLowerInvariant();
        var displayNormalized = normalizedItem.Length > 300 ? normalizedItem[..300] : normalizedItem;
        return (hash, displayNormalized);
    }

    public static string NormalizeItemText(string itemName, string? description)
    {
        var combined = string.IsNullOrWhiteSpace(description)
            ? itemName
            : $"{itemName} {description}";

        // Strip diacritics (e.g. lámpara -> lampara, cédula -> cedula)
        var decomposed = combined.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            // Preserve letters, digits, fractions (1/2), and decimals (12.7)
            if (char.IsLetterOrDigit(ch) || ch is '/' or '.')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append(' ');
            }
        }

        var tokens = sb.ToString()
            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => t.Trim('.', '/'))
            .Where(t => t.Length > 0 && !StopWords.Contains(t))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(t => t, StringComparer.Ordinal);

        return string.Join(' ', tokens);
    }
}

public sealed class CatalogMatchCacheService : ICatalogMatchCache
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly SmartObDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<CatalogMatchCacheService> _logger;

    public CatalogMatchCacheService(
        SmartObDbContext db,
        ITenantContext tenantContext,
        IHttpClientFactory httpClientFactory,
        ILogger<CatalogMatchCacheService> logger)
    {
        _db = db;
        _tenantContext = tenantContext;
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<AiProductLookupResult?> TryGetFreshAsync(
        ActiveAiProviderSnapshot provider,
        string countryCode,
        SecondaryMatchStrategy strategy,
        IReadOnlyList<StoreLookupTarget> orderedStores,
        string itemName,
        string? description,
        string? photoSha256Hash,
        CancellationToken cancellationToken = default)
    {
        if (provider.ProviderKind == AiProviderKind.Simulated
            || provider.CatalogCacheTtlHours <= 0
            || _tenantContext.TenantId is null
            || orderedStores.Count == 0)
        {
            return null;
        }

        var totalSw = Stopwatch.StartNew();
        var (cacheKey, normalizedText) = CatalogCacheKeyBuilder.Build(
            countryCode,
            strategy,
            orderedStores,
            itemName,
            description,
            photoSha256Hash);

        var now = DateTimeOffset.UtcNow;
        var entry = await _db.CatalogMatchCacheEntries
            .FirstOrDefaultAsync(e => e.CacheKey == cacheKey && e.ExpiresAt > now, cancellationToken);

        if (entry is null)
        {
            return null;
        }

        List<AiProductMatchCandidate>? cached;
        try
        {
            cached = JsonSerializer.Deserialize<List<AiProductMatchCandidate>>(entry.MatchesJson, JsonOptions);
        }
        catch
        {
            cached = null;
        }

        if (cached is null || cached.Count == 0)
        {
            _db.CatalogMatchCacheEntries.Remove(entry);
            await _db.SaveChangesAsync(cancellationToken);
            return null;
        }

        var activeStoreMap = orderedStores.ToDictionary(s => s.StoreConfigId);
        var eligible = cached
            .Where(m => activeStoreMap.ContainsKey(m.StoreConfigId))
            .ToList();

        if (eligible.Count == 0)
        {
            return null;
        }

        // Refresh live prices directly from store HTML in parallel ($0.00 AI cost, ~150-350 ms)
        var verifySw = Stopwatch.StartNew();
        var livePriceVerifiedCount = 0;
        var tasks = eligible.Select(async candidate =>
        {
            var store = activeStoreMap[candidate.StoreConfigId];
            var (isValid, liveMeta) = await RefreshLiveStorePageAsync(candidate.ProductUrl, cancellationToken);
            if (!isValid)
            {
                return null;
            }

            if (liveMeta?.IsInStock == false)
            {
                return null;
            }

            var updatedPrice = candidate.Price;
            var updatedCurrency = candidate.CurrencyCode;
            if (liveMeta?.Price is > 0)
            {
                Interlocked.Increment(ref livePriceVerifiedCount);
                updatedPrice = liveMeta.Price.Value;
                if (!string.IsNullOrWhiteSpace(liveMeta.CurrencyCode))
                {
                    updatedCurrency = liveMeta.CurrencyCode;
                }
            }

            return candidate with
            {
                StoreName = store.Name,
                StorePriority = store.LookupPriority,
                Price = updatedPrice,
                CurrencyCode = updatedCurrency,
            };
        });

        var refreshed = (await Task.WhenAll(tasks))
            .Where(m => m is not null)
            .Cast<AiProductMatchCandidate>()
            .ToList();
        verifySw.Stop();

        if (refreshed.Count == 0)
        {
            // All cached links went dead or out of stock: invalidate and fall back to live AI lookup
            _logger.LogInformation(
                "Catalog cache entry invalidated after live refresh (0 live URLs remained) for \"{Item}\"",
                normalizedText);
            _db.CatalogMatchCacheEntries.Remove(entry);
            await _db.SaveChangesAsync(cancellationToken);
            return null;
        }

        var selected = AiProductLookupRouter.SelectFinalMatches(refreshed, strategy);

        entry.HitCount++;
        entry.LastHitAt = now;
        entry.MatchesJson = JsonSerializer.Serialize(selected, JsonOptions);
        await _db.SaveChangesAsync(cancellationToken);

        totalSw.Stop();
        var diagnostics = new AiLookupDiagnostics(
            PipelineMode: "CatalogCacheHit",
            ModelName: provider.ModelName,
            VisionMs: 0,
            SearchMs: 0,
            ExtractMs: 0,
            VerifyMs: verifySw.ElapsedMilliseconds,
            TotalMs: totalSw.ElapsedMilliseconds,
            PromptTokens: 0,
            ThoughtTokens: 0,
            OutputTokens: 0,
            SearchQueriesCount: 0,
            GroundedChunksCount: 0,
            StoresSearchedCount: selected.Select(m => m.StoreConfigId).Distinct().Count(),
            LivePriceVerifiedCount: livePriceVerifiedCount,
            ImageBytesSent: 0,
            SearchQueries: Array.Empty<string>());

        _logger.LogInformation(
            "CatalogCacheHit ($0.00 AI) for \"{Item}\" ({Country}): {Count} match(es), livePriceRefreshed={LivePrice}, hits={Hits}, totalMs={TotalMs}ms (verify={VerifyMs}ms)",
            normalizedText,
            countryCode,
            selected.Count,
            livePriceVerifiedCount,
            entry.HitCount,
            diagnostics.TotalMs,
            diagnostics.VerifyMs);

        return new AiProductLookupResult(true, selected, Diagnostics: diagnostics);
    }

    public async Task StoreAsync(
        ActiveAiProviderSnapshot provider,
        string countryCode,
        SecondaryMatchStrategy strategy,
        IReadOnlyList<StoreLookupTarget> orderedStores,
        string itemName,
        string? description,
        string? photoSha256Hash,
        IReadOnlyList<AiProductMatchCandidate> matches,
        CancellationToken cancellationToken = default)
    {
        if (provider.ProviderKind == AiProviderKind.Simulated
            || provider.CatalogCacheTtlHours <= 0
            || _tenantContext.TenantId is null
            || matches.Count == 0)
        {
            return;
        }

        var ttlHours = Math.Clamp(provider.CatalogCacheTtlHours, 1, 168);
        var (cacheKey, normalizedText) = CatalogCacheKeyBuilder.Build(
            countryCode,
            strategy,
            orderedStores,
            itemName,
            description,
            photoSha256Hash);

        var now = DateTimeOffset.UtcNow;
        var serialized = JsonSerializer.Serialize(matches, JsonOptions);

        var existing = await _db.CatalogMatchCacheEntries
            .FirstOrDefaultAsync(e => e.CacheKey == cacheKey, cancellationToken);

        if (existing is null)
        {
            _db.CatalogMatchCacheEntries.Add(new CatalogMatchCacheEntry
            {
                Id = Guid.NewGuid(),
                TenantId = _tenantContext.TenantId.Value,
                CacheKey = cacheKey,
                CountryCode = countryCode.Trim().ToUpperInvariant(),
                NormalizedItemText = normalizedText,
                SecondaryStrategy = strategy.ToString(),
                MatchesJson = serialized,
                CreatedAt = now,
                ExpiresAt = now.AddHours(ttlHours),
                HitCount = 0,
            });
        }
        else
        {
            existing.NormalizedItemText = normalizedText;
            existing.MatchesJson = serialized;
            existing.CreatedAt = now;
            existing.ExpiresAt = now.AddHours(ttlHours);
        }

        await _db.SaveChangesAsync(cancellationToken);
    }

    private async Task<(bool IsValid, LiveProductPageMetadata? Metadata)> RefreshLiveStorePageAsync(
        string url,
        CancellationToken cancellationToken)
    {
        if (!AiProductLookupRouter.IsValidProductPageUrl(url))
        {
            return (false, null);
        }

        try
        {
            using var client = _httpClientFactory.CreateClient("StoreVerifier");
            client.Timeout = TimeSpan.FromSeconds(5);

            var current = new Uri(url);
            for (var hop = 0; hop < 3; hop++)
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, current);
                req.Headers.UserAgent.ParseAdd("Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
                using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                var status = (int)res.StatusCode;

                if (status is 404 or 410 || status >= 500)
                {
                    return (false, null);
                }

                if (status is >= 300 and < 400 && res.Headers.Location is { } loc)
                {
                    var nextUri = loc.IsAbsoluteUri ? loc : new Uri(current, loc);
                    if (AiProductLookupRouter.IsDeadRedirectTarget(nextUri))
                    {
                        return (false, null);
                    }

                    current = nextUri;
                    continue;
                }

                if (status is 403 or 429)
                {
                    // WAF-shielded store that was previously grounded: allow with cached price
                    return (true, null);
                }

                if (status is >= 200 and < 300)
                {
                    var mediaType = res.Content.Headers.ContentType?.MediaType;
                    if (!string.IsNullOrWhiteSpace(mediaType)
                        && mediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                    {
                        return (false, null);
                    }

                    await using var stream = await res.Content.ReadAsStreamAsync(cancellationToken);
                    const int maxBytes = 131_072;
                    var buffer = new byte[16_384];
                    using var mem = new MemoryStream();
                    int read;
                    while (mem.Length < maxBytes
                           && (read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, maxBytes - mem.Length)), cancellationToken)) > 0)
                    {
                        mem.Write(buffer, 0, read);
                    }

                    var html = Encoding.UTF8.GetString(mem.ToArray());
                    return (true, LivePageMetadataExtractor.Extract(html));
                }

                return (false, null);
            }

            return (false, null);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "Live HTML refresh timed out for cached URL {Url}; preserving cached entry", url);
            return (true, null);
        }
    }
}
