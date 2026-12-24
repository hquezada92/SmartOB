using SmartOB.Modules.Orders.Domain;

namespace SmartOB.Modules.Orders.Application;

public sealed record ProductMatchResponse(
    Guid Id,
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
    string? AiReasoning,
    bool IsSelected);

public sealed record OrderItemResponse(
    Guid Id,
    Guid OrderId,
    string ItemName,
    string? Description,
    int Quantity,
    string? SecondaryMatchOverride,
    bool HasPhoto,
    string? PhotoContentType,
    long? PhotoSizeBytes,
    Guid? SelectedMatchId,
    decimal? UnitPrice,
    decimal? LineTotal,
    DateTimeOffset? LastLookupAt,
    DateTimeOffset? NextLookupAllowedAt,
    string PurchaseStatus,
    string? ExternalPurchaseReference,
    string? PurchaseMessage,
    DateTimeOffset? PurchasedAt,
    IReadOnlyList<ProductMatchResponse> Matches);

public sealed record OrderSummaryResponse(
    Guid Id,
    string OrderNumber,
    string Title,
    string CountryCode,
    string Status,
    string SecondaryMatchPreference,
    bool AutoPurchaseOnApproval,
    decimal TotalAmount,
    string CurrencyCode,
    int ItemCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset? SubmittedAt,
    DateTimeOffset? ReviewedAt);

public sealed record OrderDetailResponse(
    Guid Id,
    string OrderNumber,
    string Title,
    string CountryCode,
    string? Notes,
    string Status,
    string SecondaryMatchPreference,
    bool AutoPurchaseOnApproval,
    string? RequestedByUserId,
    DateTimeOffset? SubmittedAt,
    string? ReviewedByUserId,
    DateTimeOffset? ReviewedAt,
    string? ReviewNotes,
    decimal TotalAmount,
    string CurrencyCode,
    DateTimeOffset CreatedAt,
    IReadOnlyList<OrderItemResponse> Items);

public sealed record DownloadedPhotoResponse(byte[] Content, string ContentType, string FileName);

public static class OrderMappings
{
    public static ProductMatchResponse ToResponse(this ProductMatch m) =>
        new(
            m.Id,
            m.StoreConfigId,
            m.StoreName,
            m.StorePriority,
            m.ProductTitle,
            m.ProductSku,
            m.ProductUrl,
            m.Price,
            m.CurrencyCode,
            m.MatchCategory,
            m.ConfidenceScore,
            m.AiReasoning,
            m.IsSelected);

    public static OrderItemResponse ToResponse(this OrderItem i, int lookupCooldownSeconds = 60) =>
        new(
            i.Id,
            i.OrderId,
            i.ItemName,
            i.Description,
            i.Quantity,
            i.SecondaryMatchOverride?.ToString(),
            !string.IsNullOrWhiteSpace(i.PhotoStorageKey),
            i.PhotoContentType,
            i.PhotoSizeBytes,
            i.SelectedMatchId,
            i.UnitPrice,
            i.LineTotal,
            i.LastLookupAt,
            i.LastLookupAt.HasValue && lookupCooldownSeconds > 0
                ? i.LastLookupAt.Value.AddSeconds(lookupCooldownSeconds)
                : null,
            i.PurchaseStatus.ToString(),
            i.ExternalPurchaseReference,
            i.PurchaseMessage,
            i.PurchasedAt,
            i.Matches
                .OrderBy(m => m.MatchCategory switch
                {
                    "ManualQuote" => 0,
                    "PrimaryPriority" => 1,
                    "Cheapest" => 2,
                    _ => 3,
                })
                .ThenBy(m => m.StorePriority)
                .Select(m => m.ToResponse())
                .ToArray());

    public static OrderDetailResponse ToDetailResponse(this Order o, int lookupCooldownSeconds = 60) =>
        new(
            o.Id,
            o.OrderNumber,
            o.Title,
            o.CountryCode,
            o.Notes,
            o.Status.ToString(),
            o.SecondaryMatchPreference.ToString(),
            o.AutoPurchaseOnApproval,
            o.RequestedByUserId,
            o.SubmittedAt,
            o.ReviewedByUserId,
            o.ReviewedAt,
            o.ReviewNotes,
            o.TotalAmount,
            o.CurrencyCode,
            o.CreatedAt,
            o.Items.OrderBy(i => i.CreatedAt).Select(i => i.ToResponse(lookupCooldownSeconds)).ToArray());
}
