using System.Collections.Concurrent;
using System.Security.Cryptography;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartOB.Infrastructure.Integrations;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.Orders.Domain;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Common.Results;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.Orders.Application;

public sealed record UploadItemPhotoCommand(
    Guid OrderId,
    Guid ItemId,
    string FileName,
    string ContentType,
    byte[] Content) : IRequest<Result<OrderItemResponse>>;

internal sealed class UploadItemPhotoValidator : AbstractValidator<UploadItemPhotoCommand>
{
    private const int MaxPhotoBytes = 10 * 1024 * 1024; // 10 MB

    public UploadItemPhotoValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.ItemId).NotEmpty();
        RuleFor(x => x.FileName).NotEmpty().MaximumLength(260);
        RuleFor(x => x.ContentType)
            .NotEmpty()
            .Must(ct => FileSignatureValidator.AllowedImageContentTypes.Contains(ct))
            .WithMessage("Only image/jpeg, image/png, and image/webp photos are allowed.");
        RuleFor(x => x.Content)
            .NotNull()
            .Must(c => c.Length > 0 && c.Length <= MaxPhotoBytes)
            .WithMessage("Photo must be between 1 byte and 10 MB.");
    }
}

public sealed class UploadItemPhotoHandler : IRequestHandler<UploadItemPhotoCommand, Result<OrderItemResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly IVirusScanner _scanner;
    private readonly IEncryptionService _encryption;
    private readonly IFileStorage _storage;

    public UploadItemPhotoHandler(
        SmartObDbContext db,
        IVirusScanner scanner,
        IEncryptionService encryption,
        IFileStorage storage)
    {
        _db = db;
        _scanner = scanner;
        _encryption = encryption;
        _storage = storage;
    }

    public async Task<Result<OrderItemResponse>> Handle(UploadItemPhotoCommand request, CancellationToken cancellationToken)
    {
        // 1. Magic-byte verification (never trust client Content-Type header alone)
        if (!FileSignatureValidator.Matches(request.ContentType, request.Content))
        {
            return Result.Failure<OrderItemResponse>("invalid_file_signature", "Uploaded file bytes do not match the declared image MIME type.");
        }

        // 2. Tenant-scoped parent lookup (protected by EF global filter + PostgreSQL RLS)
        var order = await _db.Set<Order>()
            .AsSplitQuery()
            .Include(o => o.Items)
            .ThenInclude(i => i.Matches)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure<OrderItemResponse>("not_found", "Order not found.");
        }

        if (order.Status != OrderStatus.Draft)
        {
            return Result.Failure<OrderItemResponse>("invalid_state", "Photos can only be uploaded while an order is in Draft status.");
        }

        var item = order.Items.FirstOrDefault(i => i.Id == request.ItemId);
        if (item is null)
        {
            return Result.Failure<OrderItemResponse>("not_found", "Order item not found.");
        }

        // 3. Malware scan hook
        await using (var scanStream = new MemoryStream(request.Content, writable: false))
        {
            var scanResult = await _scanner.ScanAsync(scanStream, request.FileName, cancellationToken);
            if (!scanResult.IsClean)
            {
                return Result.Failure<OrderItemResponse>(
                    "threat_detected",
                    $"File rejected by malware scanner: {scanResult.ThreatName ?? "threat"}.");
            }
        }

        // 4. Integrity hash + application-layer AES-256-GCM encryption
        var sha256 = Convert.ToHexString(SHA256.HashData(request.Content)).ToLowerInvariant();
        var ciphertext = _encryption.EncryptBytes(request.Content);

        // 5. Sanitized tenant-scoped S3 object key (neutralizes path traversal)
        var storageKey = BuildStorageKey(order.TenantId, order.Id, item.Id, request.FileName);
        var previousKey = item.PhotoStorageKey;

        await using (var uploadStream = new MemoryStream(ciphertext, writable: false))
        {
            await _storage.PutAsync(storageKey, uploadStream, request.ContentType, cancellationToken);
        }

        item.PhotoFileName = Path.GetFileName(request.FileName);
        item.PhotoContentType = request.ContentType.ToLowerInvariant();
        item.PhotoSizeBytes = request.Content.LongLength;
        item.PhotoStorageKey = storageKey;
        item.PhotoStorageBucket = _storage.BucketName;
        item.PhotoSha256Hash = sha256;

        await _db.SaveChangesAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(previousKey))
        {
            try
            {
                await _storage.DeleteAsync(previousKey, cancellationToken);
            }
            catch
            {
                // Best-effort cleanup of replaced photo blob.
            }
        }

        return Result.Success(item.ToResponse());
    }

    public static string BuildStorageKey(Guid tenantId, Guid orderId, Guid itemId, string fileName)
    {
        var baseName = Path.GetFileName(fileName);
        var safe = new string(baseName.Select(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' ? c : '_').ToArray());
        if (string.IsNullOrWhiteSpace(safe))
        {
            safe = "photo.bin";
        }

        return $"tenants/{tenantId}/orders/{orderId}/items/{itemId}/{Guid.NewGuid()}-{safe}";
    }
}

public sealed record DownloadItemPhotoQuery(Guid OrderId, Guid ItemId) : IRequest<Result<DownloadedPhotoResponse>>;

internal sealed class DownloadItemPhotoHandler : IRequestHandler<DownloadItemPhotoQuery, Result<DownloadedPhotoResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly IFileStorage _storage;
    private readonly IEncryptionService _encryption;
    private readonly IAuditLogger _audit;

    public DownloadItemPhotoHandler(
        SmartObDbContext db,
        IFileStorage storage,
        IEncryptionService encryption,
        IAuditLogger audit)
    {
        _db = db;
        _storage = storage;
        _encryption = encryption;
        _audit = audit;
    }

    public async Task<Result<DownloadedPhotoResponse>> Handle(DownloadItemPhotoQuery request, CancellationToken cancellationToken)
    {
        var item = await _db.Set<OrderItem>()
            .AsNoTracking()
            .FirstOrDefaultAsync(i => i.OrderId == request.OrderId && i.Id == request.ItemId, cancellationToken);

        if (item is null || string.IsNullOrWhiteSpace(item.PhotoStorageKey))
        {
            return Result.Failure<DownloadedPhotoResponse>("not_found", "Item photo not found.");
        }

        await using var cipherStream = await _storage.GetAsync(item.PhotoStorageKey, cancellationToken);
        using var mem = new MemoryStream();
        await cipherStream.CopyToAsync(mem, cancellationToken);
        var plaintext = _encryption.DecryptBytes(mem.ToArray());

        // Audit strictly with opaque metadata (never log raw filename)
        await _audit.LogAsync(
            new AuditEvent(
                Action: "Order.PhotoDownloaded",
                EntityType: nameof(OrderItem),
                EntityId: item.Id.ToString(),
                TenantId: item.TenantId,
                Details: $"orderId={item.OrderId};contentType={item.PhotoContentType};sizeBytes={item.PhotoSizeBytes}"),
            cancellationToken);

        return Result.Success(new DownloadedPhotoResponse(
            plaintext,
            item.PhotoContentType ?? "application/octet-stream",
            item.PhotoFileName ?? "item-photo"));
    }
}

public sealed record LookupOrderItemCommand(
    Guid OrderId,
    Guid ItemId,
    SecondaryMatchStrategy? SecondaryStrategyOverride = null,
    Guid? StoreConfigId = null) : IRequest<Result<OrderItemResponse>>;

internal sealed class LookupOrderItemHandler : IRequestHandler<LookupOrderItemCommand, Result<OrderItemResponse>>
{
    private static readonly ConcurrentDictionary<Guid, byte> InFlightItemLookups = new();

    private readonly SmartObDbContext _db;
    private readonly IActiveAiProviderReader _aiProviderReader;
    private readonly IStoreCatalogReader _storeCatalogReader;
    private readonly IAiProductLookupClient _aiLookupClient;
    private readonly ICatalogMatchCache _catalogCache;
    private readonly IFileStorage _storage;
    private readonly IEncryptionService _encryption;
    private readonly AiIntegrationOptions _aiOptions;

    public LookupOrderItemHandler(
        SmartObDbContext db,
        IActiveAiProviderReader aiProviderReader,
        IStoreCatalogReader storeCatalogReader,
        IAiProductLookupClient aiLookupClient,
        ICatalogMatchCache catalogCache,
        IFileStorage storage,
        IEncryptionService encryption,
        IOptions<AiIntegrationOptions> aiOptions)
    {
        _db = db;
        _aiProviderReader = aiProviderReader;
        _storeCatalogReader = storeCatalogReader;
        _aiLookupClient = aiLookupClient;
        _catalogCache = catalogCache;
        _storage = storage;
        _encryption = encryption;
        _aiOptions = aiOptions.Value;
    }

    public async Task<Result<OrderItemResponse>> Handle(LookupOrderItemCommand request, CancellationToken cancellationToken)
    {
        if (!InFlightItemLookups.TryAdd(request.ItemId, 0))
        {
            return Result.Failure<OrderItemResponse>("rate_limited", "A price lookup is already running for this item. Please wait a moment.");
        }

        try
        {
            var order = await _db.Set<Order>()
                .AsSplitQuery()
                .Include(o => o.Items)
                .ThenInclude(i => i.Matches)
                .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

            if (order is null)
            {
                return Result.Failure<OrderItemResponse>("not_found", "Order not found.");
            }

            if (order.Status != OrderStatus.Draft)
            {
                return Result.Failure<OrderItemResponse>("invalid_state", "AI product lookup can only be run on Draft orders.");
            }

            var item = order.Items.FirstOrDefault(i => i.Id == request.ItemId);
            if (item is null)
            {
                return Result.Failure<OrderItemResponse>("not_found", "Order item not found.");
            }

            var cooldownSeconds = Math.Max(0, _aiOptions.ItemLookupCooldownSeconds);
            if (cooldownSeconds > 0 && item.LastLookupAt.HasValue)
            {
                var nextAllowed = item.LastLookupAt.Value.AddSeconds(cooldownSeconds);
                var remaining = nextAllowed - DateTimeOffset.UtcNow;
                if (remaining > TimeSpan.Zero)
                {
                    var waitSec = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
                    return Result.Failure<OrderItemResponse>(
                        "rate_limited",
                        $"Price lookup for this item is on cooldown. Wait {waitSec}s before checking again.");
                }
            }

            var activeProvider = await _aiProviderReader.GetActiveAsync(cancellationToken);
            if (activeProvider is null)
            {
                return Result.Failure<OrderItemResponse>("no_active_ai_provider", "No active AI API provider is configured for your organization.");
            }

            var stores = await _storeCatalogReader.GetOrderedEnabledStoresAsync(order.CountryCode, cancellationToken);
            if (stores.Count == 0)
            {
                return Result.Failure<OrderItemResponse>("no_stores_configured", $"No enabled stores are configured for country '{order.CountryCode}'.");
            }

            if (request.StoreConfigId.HasValue)
            {
                var selectedStore = stores.FirstOrDefault(s => s.StoreConfigId == request.StoreConfigId.Value);
                if (selectedStore is null)
                {
                    return Result.Failure<OrderItemResponse>("not_found", $"Selected store is not enabled for country '{order.CountryCode}'.");
                }

                stores = [selectedStore];
            }

            var strategy = request.SecondaryStrategyOverride
                           ?? item.SecondaryMatchOverride
                           ?? order.SecondaryMatchPreference;

            // 1. Check tenant-scoped Catalog Match Cache + free live HTML price refresh (<400ms, $0.00 AI cost)
            var lookupResult = await _catalogCache.TryGetFreshAsync(
                activeProvider,
                order.CountryCode,
                strategy,
                stores,
                item.ItemName,
                item.Description,
                item.PhotoSha256Hash,
                cancellationToken);

            // 2. Cache miss (or expired/invalidated): decrypt photo if present and run live AI search
            if (lookupResult is null)
            {
                byte[]? photoBytes = null;
                if (!string.IsNullOrWhiteSpace(item.PhotoStorageKey))
                {
                    await using var cipherStream = await _storage.GetAsync(item.PhotoStorageKey, cancellationToken);
                    using var mem = new MemoryStream();
                    await cipherStream.CopyToAsync(mem, cancellationToken);
                    photoBytes = _encryption.DecryptBytes(mem.ToArray());
                }

                lookupResult = await _aiLookupClient.LookupAsync(
                    new AiProductLookupRequest(
                        Provider: activeProvider,
                        ItemName: item.ItemName,
                        Description: item.Description,
                        CountryCode: order.CountryCode,
                        PhotoBytes: photoBytes,
                        PhotoContentType: item.PhotoContentType,
                        OrderedStores: stores,
                        SecondaryStrategy: strategy),
                    cancellationToken);

                if (lookupResult.Success && lookupResult.Matches.Count > 0)
                {
                    await _catalogCache.StoreAsync(
                        activeProvider,
                        order.CountryCode,
                        strategy,
                        stores,
                        item.ItemName,
                        item.Description,
                        item.PhotoSha256Hash,
                        lookupResult.Matches,
                        cancellationToken);
                }
            }

            if (!lookupResult.Success || lookupResult.Matches.Count == 0)
            {
                // Apply a short 5s anti-spam cooldown on failed lookups so users can fix provider/model settings quickly.
                item.LastLookupAt = cooldownSeconds > 5
                    ? DateTimeOffset.UtcNow.AddSeconds(-(cooldownSeconds - 5))
                    : DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(cancellationToken);
                return Result.Failure<OrderItemResponse>("lookup_failed", lookupResult.ErrorMessage ?? "No matching products found.");
            }

            item.LastLookupAt = DateTimeOffset.UtcNow;

            // Soft-delete previous AI matches for this item while preserving any user-added ManualQuote options
            var preservedManual = item.Matches.Where(m => m.MatchCategory == "ManualQuote").ToList();
            foreach (var existing in item.Matches.Where(m => m.MatchCategory != "ManualQuote").ToList())
            {
                _db.Set<ProductMatch>().Remove(existing);
                item.Matches.Remove(existing);
            }

            var createdMatches = new List<ProductMatch>(lookupResult.Matches.Count);
            foreach (var candidate in lookupResult.Matches)
            {
                var match = new ProductMatch
                {
                    Id = Guid.NewGuid(),
                    TenantId = order.TenantId,
                    OrderItemId = item.Id,
                    StoreConfigId = candidate.StoreConfigId,
                    StoreName = candidate.StoreName,
                    StorePriority = candidate.StorePriority,
                    ProductTitle = candidate.ProductTitle,
                    ProductSku = candidate.ProductSku,
                    ProductUrl = candidate.ProductUrl,
                    Price = candidate.Price,
                    CurrencyCode = candidate.CurrencyCode,
                    MatchCategory = candidate.MatchCategory,
                    ConfidenceScore = candidate.ConfidenceScore,
                    AiReasoning = candidate.AiReasoning,
                    IsSelected = false,
                };
                createdMatches.Add(match);
                _db.Set<ProductMatch>().Add(match);
            }

            // Auto-select the cheapest option by default unless a manual quote is already selected
            var hasSelectedManual = preservedManual.Any(m => m.IsSelected);
            if (!hasSelectedManual)
            {
                var defaultSelection = createdMatches
                    .OrderBy(m => m.Price)
                    .ThenBy(m => m.StorePriority)
                    .First();
                defaultSelection.IsSelected = true;
                item.SelectedMatchId = defaultSelection.Id;
                item.UnitPrice = defaultSelection.Price;
                item.LineTotal = defaultSelection.Price * item.Quantity;
            }

            order.RecalculateTotal();
            await _db.SaveChangesAsync(cancellationToken);

            return Result.Success(item.ToResponse(cooldownSeconds));
        }
        finally
        {
            InFlightItemLookups.TryRemove(request.ItemId, out _);
        }
    }
}

public sealed record AddManualMatchCommand(
    Guid OrderId,
    Guid ItemId,
    Guid StoreConfigId,
    string ProductTitle,
    string? ProductSku,
    string ProductUrl,
    decimal Price,
    string CurrencyCode = "USD",
    string? Notes = null,
    bool SelectImmediately = true) : IRequest<Result<OrderDetailResponse>>;

internal sealed class AddManualMatchValidator : AbstractValidator<AddManualMatchCommand>
{
    public AddManualMatchValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.ItemId).NotEmpty();
        RuleFor(x => x.StoreConfigId).NotEmpty();
        RuleFor(x => x.ProductTitle).NotEmpty().MaximumLength(300);
        RuleFor(x => x.ProductSku).MaximumLength(100);
        RuleFor(x => x.ProductUrl)
            .NotEmpty()
            .MaximumLength(1000)
            .Must(AiProductLookupRouter.IsValidProductPageUrl)
            .WithMessage("Enter a valid http(s) store product page URL (not an image link).");
        RuleFor(x => x.Price).GreaterThan(0m).LessThanOrEqualTo(1_000_000m);
        RuleFor(x => x.CurrencyCode).NotEmpty().Length(3);
        RuleFor(x => x.Notes).MaximumLength(500);
    }
}

internal sealed class AddManualMatchHandler : IRequestHandler<AddManualMatchCommand, Result<OrderDetailResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly IStoreCatalogReader _storeCatalogReader;
    private readonly AiIntegrationOptions _aiOptions;

    public AddManualMatchHandler(
        SmartObDbContext db,
        IStoreCatalogReader storeCatalogReader,
        IOptions<AiIntegrationOptions> aiOptions)
    {
        _db = db;
        _storeCatalogReader = storeCatalogReader;
        _aiOptions = aiOptions.Value;
    }

    public async Task<Result<OrderDetailResponse>> Handle(AddManualMatchCommand request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>()
            .AsSplitQuery()
            .Include(o => o.Items)
            .ThenInclude(i => i.Matches)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Order not found.");
        }

        if (order.Status != OrderStatus.Draft)
        {
            return Result.Failure<OrderDetailResponse>("invalid_state", "Manual store quotes can only be added while an order is in Draft status.");
        }

        var item = order.Items.FirstOrDefault(i => i.Id == request.ItemId);
        if (item is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Order item not found.");
        }

        var stores = await _storeCatalogReader.GetOrderedEnabledStoresAsync(order.CountryCode, cancellationToken);
        var store = stores.FirstOrDefault(s => s.StoreConfigId == request.StoreConfigId);
        if (store is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", $"Selected store is not enabled for country '{order.CountryCode}'.");
        }

        var match = new ProductMatch
        {
            Id = Guid.NewGuid(),
            TenantId = order.TenantId,
            OrderItemId = item.Id,
            StoreConfigId = store.StoreConfigId,
            StoreName = store.Name,
            StorePriority = store.LookupPriority,
            ProductTitle = request.ProductTitle.Trim(),
            ProductSku = string.IsNullOrWhiteSpace(request.ProductSku) ? "N/A" : request.ProductSku.Trim(),
            ProductUrl = request.ProductUrl.Trim(),
            Price = Math.Round(request.Price, 2),
            CurrencyCode = request.CurrencyCode.Trim().ToUpperInvariant(),
            MatchCategory = "ManualQuote",
            ConfidenceScore = 1.00m,
            AiReasoning = string.IsNullOrWhiteSpace(request.Notes)
                ? $"Manually linked product quote on {store.Name}."
                : request.Notes.Trim(),
            IsSelected = request.SelectImmediately,
        };

        if (request.SelectImmediately)
        {
            foreach (var existing in item.Matches)
            {
                existing.IsSelected = false;
            }

            item.SelectedMatchId = match.Id;
            item.UnitPrice = match.Price;
            item.LineTotal = match.Price * item.Quantity;
        }

        _db.Set<ProductMatch>().Add(match);
        order.RecalculateTotal();
        await _db.SaveChangesAsync(cancellationToken);

        return Result.Success(order.ToDetailResponse(_aiOptions.ItemLookupCooldownSeconds));
    }
}
