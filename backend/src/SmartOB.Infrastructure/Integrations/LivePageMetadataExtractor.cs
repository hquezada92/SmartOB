using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SmartOB.Infrastructure.Integrations;

public sealed record LiveProductPageMetadata(
    string? Title,
    decimal? Price,
    string? CurrencyCode,
    string? Sku,
    bool? IsInStock);

/// <summary>
/// Extracts live product metadata (title, price, currency, SKU, availability) from store HTML
/// using OpenGraph/product meta tags, microdata itemprop tags, and Schema.org Product JSON-LD.
/// </summary>
public static partial class LivePageMetadataExtractor
{
    public static LiveProductPageMetadata Extract(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return new LiveProductPageMetadata(null, null, null, null, null);
        }

        string? title = null;
        decimal? price = null;
        string? currency = null;
        string? sku = null;
        bool? isInStock = null;

        // 1. Parse JSON-LD Product blocks first (richest structured data)
        foreach (Match match in JsonLdScriptRegex().Matches(html))
        {
            var rawJson = match.Groups["json"].Value.Trim();
            if (string.IsNullOrWhiteSpace(rawJson))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(rawJson);
                InspectJsonLdElement(doc.RootElement, ref title, ref price, ref currency, ref sku, ref isInStock);
            }
            catch
            {
                // Ignore malformed JSON-LD blocks on third-party pages.
            }
        }

        // 2. Parse OpenGraph / product meta tags (used by Freund React Helmet, Vidrí, Shopify, etc.)
        foreach (Match match in MetaTagRegex().Matches(html))
        {
            var tag = match.Value;
            var key = ExtractAttribute(tag, "property")
                      ?? ExtractAttribute(tag, "name")
                      ?? ExtractAttribute(tag, "itemprop");
            var content = ExtractAttribute(tag, "content");

            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(content))
            {
                continue;
            }

            // Skip client-side template placeholders such as "{{price.USD.default}}"
            if (content.Contains("{{", StringComparison.Ordinal) || content.Contains("}}", StringComparison.Ordinal))
            {
                continue;
            }

            var decoded = WebUtility.HtmlDecode(content).Trim();
            switch (key.Trim().ToLowerInvariant())
            {
                case "og:title":
                    title ??= decoded;
                    break;
                case "product:price:amount":
                case "og:price:amount":
                case "price":
                    if (!price.HasValue && TryParsePrice(decoded, out var parsedPrice))
                    {
                        price = parsedPrice;
                    }
                    break;
                case "product:price:currency":
                case "og:price:currency":
                case "pricecurrency":
                    if (string.IsNullOrWhiteSpace(currency) && decoded.Length == 3)
                    {
                        currency = decoded.ToUpperInvariant();
                    }
                    break;
                case "product:retailer_item_id":
                case "sku":
                    sku ??= decoded;
                    break;
                case "product:availability":
                case "availability":
                    isInStock ??= ParseAvailability(decoded);
                    break;
            }
        }

        return new LiveProductPageMetadata(title, price, currency, sku, isInStock);
    }

    private static void InspectJsonLdElement(
        JsonElement element,
        ref string? title,
        ref decimal? price,
        ref string? currency,
        ref string? sku,
        ref bool? isInStock)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
            {
                InspectJsonLdElement(item, ref title, ref price, ref currency, ref sku, ref isInStock);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (element.TryGetProperty("@graph", out var graph))
        {
            InspectJsonLdElement(graph, ref title, ref price, ref currency, ref sku, ref isInStock);
        }

        if (!IsProductType(element))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(title)
            && element.TryGetProperty("name", out var nameProp)
            && nameProp.ValueKind == JsonValueKind.String)
        {
            var rawName = nameProp.GetString();
            if (!string.IsNullOrWhiteSpace(rawName))
            {
                title = WebUtility.HtmlDecode(rawName).Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(sku) && element.TryGetProperty("sku", out var skuProp))
        {
            sku = skuProp.ValueKind switch
            {
                JsonValueKind.String => skuProp.GetString()?.Trim(),
                JsonValueKind.Number => skuProp.GetRawText(),
                _ => sku,
            };
        }

        if (element.TryGetProperty("offers", out var offers))
        {
            InspectOffersElement(offers, ref price, ref currency, ref isInStock);
        }
    }

    private static void InspectOffersElement(
        JsonElement offers,
        ref decimal? price,
        ref string? currency,
        ref bool? isInStock)
    {
        if (offers.ValueKind == JsonValueKind.Array)
        {
            foreach (var offer in offers.EnumerateArray())
            {
                InspectOffersElement(offer, ref price, ref currency, ref isInStock);
                if (price.HasValue)
                {
                    break;
                }
            }

            return;
        }

        if (offers.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!price.HasValue)
        {
            if (offers.TryGetProperty("price", out var priceProp) && TryParseJsonPrice(priceProp, out var p))
            {
                price = p;
            }
            else if (offers.TryGetProperty("lowPrice", out var lowPriceProp) && TryParseJsonPrice(lowPriceProp, out var lp))
            {
                price = lp;
            }
        }

        if (string.IsNullOrWhiteSpace(currency)
            && offers.TryGetProperty("priceCurrency", out var currProp)
            && currProp.ValueKind == JsonValueKind.String)
        {
            var c = currProp.GetString()?.Trim();
            if (c is { Length: 3 })
            {
                currency = c.ToUpperInvariant();
            }
        }

        if (!isInStock.HasValue
            && offers.TryGetProperty("availability", out var availProp)
            && availProp.ValueKind == JsonValueKind.String)
        {
            isInStock = ParseAvailability(availProp.GetString());
        }
    }

    private static bool IsProductType(JsonElement element)
    {
        if (!element.TryGetProperty("@type", out var typeProp))
        {
            return false;
        }

        if (typeProp.ValueKind == JsonValueKind.String)
        {
            return string.Equals(typeProp.GetString(), "Product", StringComparison.OrdinalIgnoreCase);
        }

        if (typeProp.ValueKind == JsonValueKind.Array)
        {
            return typeProp.EnumerateArray()
                .Any(t => t.ValueKind == JsonValueKind.String
                          && string.Equals(t.GetString(), "Product", StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    private static bool TryParseJsonPrice(JsonElement element, out decimal price)
    {
        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out price) && price > 0)
        {
            price = Math.Round(price, 2);
            return true;
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return TryParsePrice(element.GetString(), out price);
        }

        price = 0;
        return false;
    }

    public static bool TryParsePrice(string? raw, out decimal price)
    {
        price = 0;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var cleaned = raw.Trim()
            .Replace("$", string.Empty, StringComparison.Ordinal)
            .Replace("USD", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(",", string.Empty, StringComparison.Ordinal)
            .Trim();

        if (decimal.TryParse(cleaned, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed)
            && parsed > 0m
            && parsed <= 1_000_000m)
        {
            price = Math.Round(parsed, 2);
            return true;
        }

        return false;
    }

    private static bool? ParseAvailability(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (value.Contains("OutOfStock", StringComparison.OrdinalIgnoreCase)
            || value.Contains("out of stock", StringComparison.OrdinalIgnoreCase)
            || value.Contains("Discontinued", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (value.Contains("InStock", StringComparison.OrdinalIgnoreCase)
            || value.Contains("in stock", StringComparison.OrdinalIgnoreCase)
            || value.Contains("LimitedAvailability", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return null;
    }

    private static string? ExtractAttribute(string tag, string attributeName)
    {
        var pattern = $@"\b{Regex.Escape(attributeName)}\s*=\s*(?:""(?<val>[^""]*)""|'(?<val>[^']*)')";
        var match = Regex.Match(tag, pattern, RegexOptions.IgnoreCase);
        return match.Success ? match.Groups["val"].Value : null;
    }

    [GeneratedRegex(@"<script[^>]*type\s*=\s*[""']application/ld\+json[""'][^>]*>(?<json>.*?)</script>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex JsonLdScriptRegex();

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex MetaTagRegex();
}
