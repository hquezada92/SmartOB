using SmartOB.SharedKernel.Domain;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Modules.Orders.Domain;

public enum OrderStatus
{
    Draft = 1,
    Submitted = 2,
    Approved = 3,
    Rejected = 4,
    PurchaseSubmitted = 5,
    PartiallyPurchased = 6,
    PurchaseFailed = 7,
    Completed = 8,
}

public enum ItemPurchaseStatus
{
    NotRequested = 0,
    Submitted = 1,
    Succeeded = 2,
    Failed = 3,
}

public sealed class Order : TenantAggregateRoot
{
    public string OrderNumber { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string CountryCode { get; set; } = "SV";
    public string? Notes { get; set; }
    public OrderStatus Status { get; set; } = OrderStatus.Draft;
    public SecondaryMatchStrategy SecondaryMatchPreference { get; set; } = SecondaryMatchStrategy.Cheapest;
    public bool AutoPurchaseOnApproval { get; set; }
    public string? RequestedByUserId { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public string? ReviewedByUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public string? ReviewNotes { get; set; }
    public decimal TotalAmount { get; set; }
    public string CurrencyCode { get; set; } = "USD";

    public ICollection<OrderItem> Items { get; set; } = new List<OrderItem>();

    public void RecalculateTotal()
    {
        TotalAmount = Items
            .Where(i => !i.IsDeleted)
            .Sum(i => i.LineTotal ?? 0m);
    }
}

public sealed class OrderItem : TenantAggregateRoot
{
    public Guid OrderId { get; set; }
    public Order? Order { get; set; }

    public string ItemName { get; set; } = string.Empty;
    public string? Description { get; set; }
    public int Quantity { get; set; } = 1;
    public SecondaryMatchStrategy? SecondaryMatchOverride { get; set; }

    // Encrypted photo metadata (ciphertext stored in S3 via IFileStorage)
    public string? PhotoFileName { get; set; }
    public string? PhotoContentType { get; set; }
    public long? PhotoSizeBytes { get; set; }
    public string? PhotoStorageKey { get; set; }
    public string? PhotoStorageBucket { get; set; }
    public string? PhotoSha256Hash { get; set; }

    public Guid? SelectedMatchId { get; set; }
    public decimal? UnitPrice { get; set; }
    public decimal? LineTotal { get; set; }
    public DateTimeOffset? LastLookupAt { get; set; }

    public ItemPurchaseStatus PurchaseStatus { get; set; } = ItemPurchaseStatus.NotRequested;
    public string? ExternalPurchaseReference { get; set; }
    public string? PurchaseMessage { get; set; }
    public DateTimeOffset? PurchasedAt { get; set; }

    public ICollection<ProductMatch> Matches { get; set; } = new List<ProductMatch>();
}

public sealed class ProductMatch : TenantAggregateRoot
{
    public Guid OrderItemId { get; set; }
    public OrderItem? OrderItem { get; set; }

    public Guid StoreConfigId { get; set; }
    public string StoreName { get; set; } = string.Empty;
    public int StorePriority { get; set; }
    public string ProductTitle { get; set; } = string.Empty;
    public string ProductSku { get; set; } = string.Empty;
    public string ProductUrl { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public string CurrencyCode { get; set; } = "USD";
    public string MatchCategory { get; set; } = "PrimaryPriority";
    public decimal ConfidenceScore { get; set; }
    public string? AiReasoning { get; set; }
    public bool IsSelected { get; set; }
}
