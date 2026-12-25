namespace SmartOB.SharedKernel.Integrations;

public enum AiProviderKind
{
    Gemini = 1,
    OpenAi = 2,
    OpenCode = 3,
    Simulated = 4,
}

public enum SecondaryMatchStrategy
{
    Cheapest = 1,
    BestQuality = 2,
    Both = 3,
}

public sealed record ActiveAiProviderSnapshot(
    Guid Id,
    string Name,
    AiProviderKind ProviderKind,
    string? BaseUrl,
    string ModelName,
    string ApiKey,
    int MaxParallelStores = 2,
    int CatalogCacheTtlHours = 48);

public sealed record AiProviderHealthResult(
    bool IsHealthy,
    string Status,
    decimal? RemainingCredits,
    string? CreditsCurrency,
    string Message);

public sealed record StoreLookupTarget(
    Guid StoreConfigId,
    string Name,
    string BaseUrl,
    string CountryCode,
    int LookupPriority,
    bool AutoPurchaseEnabled,
    bool HasCredentials);

public sealed record StoreCredentialsSnapshot(
    Guid StoreConfigId,
    string Name,
    string BaseUrl,
    string CountryCode,
    bool AutoPurchaseEnabled,
    string? AutoPurchaseEndpointUrl,
    string? AccountUsername,
    string? AccountSecret);

public sealed record AiProductLookupRequest(
    ActiveAiProviderSnapshot Provider,
    string ItemName,
    string? Description,
    string CountryCode,
    byte[]? PhotoBytes,
    string? PhotoContentType,
    IReadOnlyList<StoreLookupTarget> OrderedStores,
    SecondaryMatchStrategy SecondaryStrategy);

public sealed record AiProductMatchCandidate(
    Guid StoreConfigId,
    string StoreName,
    int StorePriority,
    string ProductTitle,
    string ProductSku,
    string ProductUrl,
    decimal Price,
    string CurrencyCode,
    string MatchCategory,
    decimal ConfidenceScore,
    string AiReasoning);

public sealed record AiLookupDiagnostics(
    string PipelineMode,
    string ModelName,
    long VisionMs,
    long SearchMs,
    long ExtractMs,
    long VerifyMs,
    long TotalMs,
    int PromptTokens,
    int ThoughtTokens,
    int OutputTokens,
    int SearchQueriesCount,
    int GroundedChunksCount,
    int StoresSearchedCount,
    int LivePriceVerifiedCount,
    int ImageBytesSent,
    IReadOnlyList<string> SearchQueries);

public sealed record AiProductLookupResult(
    bool Success,
    IReadOnlyList<AiProductMatchCandidate> Matches,
    string? ErrorMessage = null,
    AiLookupDiagnostics? Diagnostics = null);

public sealed record StorePurchaseRequest(
    StoreCredentialsSnapshot Store,
    Guid OrderId,
    string OrderNumber,
    Guid OrderItemId,
    string ProductTitle,
    string ProductSku,
    string ProductUrl,
    int Quantity,
    decimal ApprovedUnitPrice,
    string CurrencyCode);

public sealed record StorePurchaseResult(
    bool Success,
    string? ExternalReference,
    string Message);

public interface IActiveAiProviderReader
{
    Task<ActiveAiProviderSnapshot?> GetActiveAsync(CancellationToken cancellationToken = default);
}

public interface IStoreCatalogReader
{
    Task<IReadOnlyList<StoreLookupTarget>> GetOrderedEnabledStoresAsync(
        string countryCode,
        CancellationToken cancellationToken = default);

    Task<StoreCredentialsSnapshot?> GetCredentialsAsync(
        Guid storeConfigId,
        CancellationToken cancellationToken = default);

    Task<bool> IsCountryEnabledAsync(string countryCode, CancellationToken cancellationToken = default);
}

public interface IAiProductLookupClient
{
    Task<AiProductLookupResult> LookupAsync(
        AiProductLookupRequest request,
        CancellationToken cancellationToken = default);
}

public interface ICatalogMatchCache
{
    Task<AiProductLookupResult?> TryGetFreshAsync(
        ActiveAiProviderSnapshot provider,
        string countryCode,
        SecondaryMatchStrategy strategy,
        IReadOnlyList<StoreLookupTarget> orderedStores,
        string itemName,
        string? description,
        string? photoSha256Hash,
        CancellationToken cancellationToken = default);

    Task StoreAsync(
        ActiveAiProviderSnapshot provider,
        string countryCode,
        SecondaryMatchStrategy strategy,
        IReadOnlyList<StoreLookupTarget> orderedStores,
        string itemName,
        string? description,
        string? photoSha256Hash,
        IReadOnlyList<AiProductMatchCandidate> matches,
        CancellationToken cancellationToken = default);
}

public interface IAiProviderHealthClient
{
    Task<AiProviderHealthResult> CheckHealthAsync(
        ActiveAiProviderSnapshot provider,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<string>> ListModelsAsync(
        ActiveAiProviderSnapshot provider,
        CancellationToken cancellationToken = default);
}

public interface IStorePurchaseClient
{
    Task<StorePurchaseResult> SubmitPurchaseAsync(
        StorePurchaseRequest request,
        CancellationToken cancellationToken = default);
}
