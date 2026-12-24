using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Infrastructure.Integrations;

public sealed class StorePurchaseClient : IStorePurchaseClient
{
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<StorePurchaseClient> _logger;

    public StorePurchaseClient(IHttpClientFactory httpClientFactory, ILogger<StorePurchaseClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public async Task<StorePurchaseResult> SubmitPurchaseAsync(
        StorePurchaseRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!request.Store.AutoPurchaseEnabled)
        {
            return new StorePurchaseResult(false, null, $"Automatic purchase is disabled for store '{request.Store.Name}'.");
        }

        if (string.IsNullOrWhiteSpace(request.Store.AccountUsername)
            || string.IsNullOrWhiteSpace(request.Store.AccountSecret))
        {
            return new StorePurchaseResult(false, null, $"Store '{request.Store.Name}' has no configured checkout credentials.");
        }

        // When no live checkout API endpoint is configured, execute deterministic simulated checkout.
        if (string.IsNullOrWhiteSpace(request.Store.AutoPurchaseEndpointUrl))
        {
            var simRef = $"SIM-{request.Store.CountryCode}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
            _logger.LogInformation(
                "Simulated automated purchase submitted for order {OrderId} item {OrderItemId} at store {StoreId} -> {Reference}",
                request.OrderId,
                request.OrderItemId,
                request.Store.StoreConfigId,
                simRef);
            return new StorePurchaseResult(true, simRef, $"Purchase submitted to '{request.Store.Name}' (simulated checkout).");
        }

        try
        {
            using var client = _httpClientFactory.CreateClient("StorePurchase");
            client.Timeout = TimeSpan.FromSeconds(30);

            using var httpReq = new HttpRequestMessage(HttpMethod.Post, request.Store.AutoPurchaseEndpointUrl)
            {
                Content = JsonContent.Create(new
                {
                    orderNumber = request.OrderNumber,
                    sku = request.ProductSku,
                    productTitle = request.ProductTitle,
                    productUrl = request.ProductUrl,
                    quantity = request.Quantity,
                    approvedUnitPrice = request.ApprovedUnitPrice,
                    currencyCode = request.CurrencyCode,
                }),
            };

            var basicToken = Convert.ToBase64String(
                Encoding.UTF8.GetBytes($"{request.Store.AccountUsername}:{request.Store.AccountSecret}"));
            httpReq.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicToken);

            using var response = await client.SendAsync(httpReq, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return new StorePurchaseResult(false, null, $"Store checkout endpoint returned HTTP {(int)response.StatusCode}.");
            }

            string? externalRef = null;
            try
            {
                using var doc = await JsonDocument.ParseAsync(
                    await response.Content.ReadAsStreamAsync(cancellationToken),
                    cancellationToken: cancellationToken);
                if (doc.RootElement.TryGetProperty("orderReference", out var prop))
                {
                    externalRef = prop.GetString();
                }
            }
            catch
            {
                // Optional JSON reference body
            }

            externalRef ??= $"EXT-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
            return new StorePurchaseResult(true, externalRef, $"Purchase submitted to '{request.Store.Name}'.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Automated purchase failed for order {OrderId} at store {StoreId}", request.OrderId, request.Store.StoreConfigId);
            return new StorePurchaseResult(false, null, "Automated store checkout request failed.");
        }
    }
}
