using SmartOB.SharedKernel.Domain;

namespace SmartOB.Modules.Stores.Domain;

public sealed class Country : BaseEntity
{
    public string Code { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string CurrencyCode { get; set; } = "USD";
    public bool IsEnabled { get; set; } = true;
}

public sealed class StoreConfig : TenantAggregateRoot
{
    public string Name { get; set; } = string.Empty;
    public string BaseUrl { get; set; } = string.Empty;
    public string CountryCode { get; set; } = "SV";
    public int LookupPriority { get; set; } = 1;
    public bool IsEnabled { get; set; } = true;
    public bool AutoPurchaseEnabled { get; set; }
    public string? AutoPurchaseEndpointUrl { get; set; }

    [Encrypted]
    public string? AccountUsername { get; set; }

    [Encrypted]
    public string? AccountSecret { get; set; }

    public bool HasCredentials { get; set; }
    public string? Notes { get; set; }
}
