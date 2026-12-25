using SmartOB.SharedKernel.Domain;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Modules.AiProviders.Domain;

public sealed class AiProviderConfig : TenantAggregateRoot
{
    public string Name { get; set; } = string.Empty;
    public AiProviderKind ProviderKind { get; set; }
    public string? BaseUrl { get; set; }
    public string ModelName { get; set; } = string.Empty;

    [Encrypted]
    public string ApiKey { get; set; } = string.Empty;

    public string ApiKeyHint { get; set; } = string.Empty;
    public int MaxParallelStores { get; set; } = 2;
    public int CatalogCacheTtlHours { get; set; } = 48;
    public bool IsActive { get; set; }
    public string Status { get; set; } = "Unknown";
    public decimal? RemainingCredits { get; set; }
    public string? CreditsCurrency { get; set; }
    public DateTimeOffset? LastCheckedAt { get; set; }
    public string? LastStatusMessage { get; set; }

    public static string MaskKey(string rawKey)
    {
        if (string.IsNullOrWhiteSpace(rawKey))
        {
            return "****";
        }

        var trimmed = rawKey.Trim();
        return trimmed.Length <= 4 ? "****" : $"****{trimmed[^4..]}";
    }
}
