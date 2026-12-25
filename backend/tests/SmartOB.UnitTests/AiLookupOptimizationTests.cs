using System.Text.Json;
using Shouldly;
using SkiaSharp;
using SmartOB.Infrastructure.Integrations;
using SmartOB.SharedKernel.Integrations;
using Xunit;

namespace SmartOB.UnitTests;

public sealed class AiLookupOptimizationTests
{
    [Fact]
    public void LivePageMetadataExtractor_extracts_freund_and_vidri_opengraph_and_jsonld_and_ignores_templates()
    {
        const string freundHtml = """
            <html><head>
              <meta property="og:title" content="FOCO LED MATA MOSQUITO ROSCA E27 5 W LUZ FRIA" data-react-helmet="true" />
              <meta property="product:price:amount" content="1.95" data-react-helmet="true" />
              <meta property="product:price:currency" content="USD" data-react-helmet="true">
            </head></html>
            """;

        var freund = LivePageMetadataExtractor.Extract(freundHtml);
        freund.Title.ShouldBe("FOCO LED MATA MOSQUITO ROSCA E27 5 W LUZ FRIA");
        freund.Price.ShouldBe(1.95m);
        freund.CurrencyCode.ShouldBe("USD");

        const string jsonLdHtml = """
            <html><head>
              <meta itemprop="price" content="{{price.USD.default}}" />
              <script type="application/ld+json">
              {
                "@context": "https://schema.org",
                "@graph": [
                  { "@type": "WebSite", "name": "Store" },
                  {
                    "@type": "Product",
                    "name": "L&aacute;mpara colgante negra 3L E27",
                    "sku": "427961",
                    "offers": {
                      "@type": "Offer",
                      "price": "62.50",
                      "priceCurrency": "USD",
                      "availability": "https://schema.org/OutOfStock"
                    }
                  }
                ]
              }
              </script>
            </head></html>
            """;

        var jsonLd = LivePageMetadataExtractor.Extract(jsonLdHtml);
        jsonLd.Title.ShouldBe("Lámpara colgante negra 3L E27");
        jsonLd.Sku.ShouldBe("427961");
        jsonLd.Price.ShouldBe(62.50m);
        jsonLd.CurrencyCode.ShouldBe("USD");
        jsonLd.IsInStock.ShouldBe(false);
    }

    [Fact]
    public void AiImagePreprocessor_downscales_large_images_and_falls_back_cleanly_on_invalid_bytes()
    {
        // Create a real 2400x1600 bitmap with noisy lines/circles so raw encoded PNG exceeds 80KB
        using var bmp = new SKBitmap(2400, 1600);
        using (var canvas = new SKCanvas(bmp))
        {
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { StrokeWidth = 3, IsAntialias = true };
            var rng = new Random(42);
            for (var i = 0; i < 2500; i++)
            {
                paint.Color = new SKColor((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
                canvas.DrawLine(rng.Next(2400), rng.Next(1600), rng.Next(2400), rng.Next(1600), paint);
            }
        }

        using var img = SKImage.FromBitmap(bmp);
        using var pngData = img.Encode(SKEncodedImageFormat.Png, 100);
        var rawPng = pngData.ToArray();
        rawPng.Length.ShouldBeGreaterThan(40_000);

        var (prepared, contentType) = AiImagePreprocessor.PrepareForAi(rawPng, "image/png", maxDimensionPx: 1024, jpegQuality: 80);
        contentType.ShouldBe("image/jpeg");
        prepared.Length.ShouldBeLessThan(rawPng.Length);

        using var decoded = SKBitmap.Decode(prepared);
        decoded.ShouldNotBeNull();
        Math.Max(decoded!.Width, decoded.Height).ShouldBeLessThanOrEqualTo(1024);

        // Invalid/tiny stub bytes fall back safely without throwing
        var stub = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 };
        var (fallback, fallbackType) = AiImagePreprocessor.PrepareForAi(stub, "image/jpeg");
        fallback.ShouldBe(stub);
        fallbackType.ShouldBe("image/jpeg");
    }

    [Fact]
    public void ExtractUrlProductId_and_HasConflictingProductId_ignore_spec_numbers_in_slugs()
    {
        // Spec numbers like 3000k, 6500k, 1800w in slug must NOT falsely conflict with actual SKU 649905
        AiProductLookupRouter.ExtractUrlProductId("/producto/foco-led-3000k-1800w-rosca-e27/649905").ShouldBe("649905");
        AiProductLookupRouter.HasConflictingProductId(
            "https://www.freundferreteria.com/producto/foco-led-3000k-1800w-rosca-e27/649905",
            "649905").ShouldBeFalse();

        // Trailing slug with no product ID (only 6500k color temp) should not trigger false conflict
        AiProductLookupRouter.ExtractUrlProductId("/producto/foco-led-6500k-e27").ShouldBeNull();
        AiProductLookupRouter.HasConflictingProductId(
            "https://www.freundferreteria.com/producto/foco-led-6500k-e27",
            "649905").ShouldBeFalse();

        // Vidrí style /producto/{id}/{slug}.html
        AiProductLookupRouter.ExtractUrlProductId("/producto/427961/lampara-colgante-3000k.html").ShouldBe("427961");
        AiProductLookupRouter.HasConflictingProductId(
            "https://www.vidri.com.sv/producto/427961/lampara-colgante-3000k.html",
            "427961").ShouldBeFalse();
        AiProductLookupRouter.HasConflictingProductId(
            "https://www.vidri.com.sv/producto/427961/lampara-colgante-3000k.html",
            "999999").ShouldBeTrue();
    }

    [Fact]
    public void AiLookupPrompts_and_schemas_include_anti_drift_rules_and_valid_gemini_schema()
    {
        var spec = new ItemSpecification(
            CanonicalNameLocal: "Foco LED mata mosquitos rosca E27",
            CanonicalNameEnglish: "E27 LED bug zapper bulb",
            Category: "Lighting",
            RequiredFormFactor: "Screw-in E27 bulb (NOT freestanding lantern)",
            CriticalSpecs: ["E27", "110V", "LED"],
            VisibleBrandOrModel: "N/A",
            VisibleSkuOrPartNumber: "N/A",
            DisqualifyingSubstitutes: ["Freestanding plug-in trap lamp", "Bug zapper racket"],
            StoreSearchQueries: ["foco led mata mosquito E27"]);

        var store = new StoreLookupTarget(Guid.NewGuid(), "Freund", "https://www.freundferreteria.com", "SV", 1, false, false);
        var provider = new ActiveAiProviderSnapshot(Guid.NewGuid(), "Gemini", AiProviderKind.Gemini, null, "gemini-helium", "k");
        var req = new AiProductLookupRequest(provider, "Foco mata mosquitos", "rosca E27", "SV", null, null, [store], SecondaryMatchStrategy.Both);

        var prompt = AiLookupPrompts.BuildSingleStoreStructuredPrompt(req, store, "freundferreteria.com", "El Salvador", spec);
        prompt.ShouldContain("site:freundferreteria.com");
        prompt.ShouldContain("Screw-in E27 bulb (NOT freestanding lantern)");
        prompt.ShouldContain("Bug zapper racket");

        var sys = AiLookupPrompts.BuildStoreSearchSystemInstruction();
        sys.ShouldContain("NEVER PAD RESULTS");

        var schemaJson = JsonSerializer.Serialize(AiLookupPrompts.BuildStoreMatchesSchema());
        schemaJson.ShouldContain("\"type\":\"OBJECT\"");
        schemaJson.ShouldContain("\"formFactorMatches\"");
        schemaJson.ShouldContain("\"packQuantity\"");

        const string compactOutput = """
            MATCH: FOCO LED MATA MOSQUITO ROSCA E27 5W || SKU: 649905 || PRICE: $1.95 || CURRENCY: USD || PACK: 1 || CATEGORY: PrimaryPriority || CONF: 0.96 || URL: https://www.freundferreteria.com/producto/foco-led/649905 || REASON: Exact E27 5W bug zapper bulb
            - MATCH: Foco LED Anti-Mosquito E27 7W || SKU: 448993 || PRICE: 3.50 || CURRENCY: USD || PACK: 1 || CATEGORY: BestQuality || CONF: 0.91 || URL: NONE || REASON: Higher wattage E27 bug bulb
            """;

        var parsed = AiLookupPrompts.TryParseCompactMatchLines(compactOutput);
        parsed.Count.ShouldBe(2);
        parsed[0].ProductSku.ShouldBe("649905");
        parsed[0].Price.ShouldBe(1.95m);
        parsed[0].ProductUrl.ShouldBe("https://www.freundferreteria.com/producto/foco-led/649905");
        parsed[1].ProductUrl.ShouldBeNull();
        parsed[1].MatchCategory.ShouldBe("BestQuality");
    }

    [Fact]
    public void SelectFinalMatches_deduplicates_same_store_sku_across_alternate_urls()
    {
        var storeId = Guid.NewGuid();
        var pool = new[]
        {
            new AiProductMatchCandidate(storeId, "Freund", 1, "CODO PVC 1/2", "123456", "https://www.freundferreteria.com/producto/codo-pvc/123456", 0.25m, "USD", "PrimaryPriority", 0.95m, "slug url"),
            new AiProductMatchCandidate(storeId, "Freund", 1, "CODO PVC 1/2", "123456", "https://www.freundferreteria.com/producto/123456", 0.25m, "USD", "Cheapest", 0.90m, "canonical url"),
        };

        var selected = AiProductLookupRouter.SelectFinalMatches(pool, SecondaryMatchStrategy.Both);
        selected.Count.ShouldBe(1);
        selected[0].ProductSku.ShouldBe("123456");
    }

    [Fact]
    public void AiProviderConfig_and_options_default_MaxParallelStores_to_2_and_CacheTtl_to_48h()
    {
        var config = new SmartOB.Modules.AiProviders.Domain.AiProviderConfig();
        config.MaxParallelStores.ShouldBe(2);
        config.CatalogCacheTtlHours.ShouldBe(48);

        var options = new AiIntegrationOptions();
        options.MaxParallelStores.ShouldBe(2);

        var snapshot = new ActiveAiProviderSnapshot(Guid.NewGuid(), "Gemini", AiProviderKind.Gemini, null, "gemini-helium", "key");
        snapshot.MaxParallelStores.ShouldBe(2);
        snapshot.CatalogCacheTtlHours.ShouldBe(48);
    }

    [Fact]
    public void CatalogCacheKeyBuilder_normalizes_order_diacritics_and_isolates_photos_and_store_priorities()
    {
        var s1 = new StoreLookupTarget(Guid.Parse("11111111-1111-1111-1111-111111111101"), "Freund", "https://www.freundferreteria.com", "SV", 1, false, false);
        var s2 = new StoreLookupTarget(Guid.Parse("11111111-1111-1111-1111-111111111102"), "Vidrí", "https://www.vidri.com.sv", "SV", 2, false, false);

        // Diacritics, stop words, punctuation, and word order normalize identically
        var (k1, norm1) = CatalogCacheKeyBuilder.Build("SV", SecondaryMatchStrategy.Cheapest, [s1, s2], "Codo PVC 1/2 pulgada cédula 40", "de presión", null);
        var (k2, norm2) = CatalogCacheKeyBuilder.Build("sv", SecondaryMatchStrategy.Cheapest, [s2, s1], "1/2 pulgada cedula 40 codo pvc", "presion", null);
        k1.ShouldBe(k2);
        norm1.ShouldBe(norm2);

        // Changing store priority invalidates the key
        var s1Low = s1 with { LookupPriority = 2 };
        var s2High = s2 with { LookupPriority = 1 };
        var (kReordered, _) = CatalogCacheKeyBuilder.Build("SV", SecondaryMatchStrategy.Cheapest, [s1Low, s2High], "Codo PVC 1/2 pulgada cédula 40", "de presión", null);
        kReordered.ShouldNotBe(k1);

        // Two different photos with the same vague title NEVER collide
        var (kPhotoA, _) = CatalogCacheKeyBuilder.Build("SV", SecondaryMatchStrategy.Both, [s1, s2], "Lámpara", null, "aaaa1111");
        var (kPhotoB, _) = CatalogCacheKeyBuilder.Build("SV", SecondaryMatchStrategy.Both, [s1, s2], "Lámpara", null, "bbbb2222");
        kPhotoA.ShouldNotBe(kPhotoB);
    }
}
