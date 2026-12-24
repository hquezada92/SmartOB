using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;
using SmartOB.Infrastructure.Integrations;
using SmartOB.Modules.AiProviders.Domain;
using SmartOB.Modules.Orders.Domain;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Integrations;
using Xunit;

namespace SmartOB.UnitTests;

public sealed class AiSimulationAndDomainTests
{
    private sealed class DummyHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed record TestPagedQuery : PagedQuery;

    [Fact]
    public async Task Simulated_ai_lookup_respects_store_priority_and_returns_secondary_matches_with_links()
    {
        var router = new AiProductLookupRouter(
            new DummyHttpClientFactory(),
            Options.Create(new AiIntegrationOptions { EnableSimulatorFallback = true }),
            NullLogger<AiProductLookupRouter>.Instance);

        var store1 = new StoreLookupTarget(Guid.NewGuid(), "Freund", "https://www.freundferreteria.com", "SV", 1, true, true);
        var store2 = new StoreLookupTarget(Guid.NewGuid(), "Vidri", "https://www.vidri.com.sv", "SV", 2, false, false);
        var store3 = new StoreLookupTarget(Guid.NewGuid(), "EPA", "https://sv.epaenlinea.com", "SV", 3, false, false);

        var provider = new ActiveAiProviderSnapshot(Guid.NewGuid(), "Sim", AiProviderKind.Simulated, null, "sim-v1", "key");
        var result = await router.LookupAsync(new AiProductLookupRequest(
            provider,
            "1/2 inch PVC Elbow",
            "Schedule 40 pressure elbow",
            "SV",
            null,
            null,
            [store3, store1, store2],
            SecondaryMatchStrategy.Both));

        result.Success.ShouldBeTrue();
        result.Matches.Count.ShouldBe(3);

        var primary = result.Matches.Single(m => m.MatchCategory == "PrimaryPriority");
        primary.StoreName.ShouldBe("Freund");
        primary.StorePriority.ShouldBe(1);
        primary.ProductUrl.ShouldStartWith("https://www.freundferreteria.com/");

        var cheapest = result.Matches.Single(m => m.MatchCategory == "Cheapest");
        cheapest.Price.ShouldBeLessThan(primary.Price);
        cheapest.ProductUrl.ShouldStartWith("https://www.vidri.com.sv/");

        var bestQuality = result.Matches.Single(m => m.MatchCategory == "BestQuality");
        bestQuality.Price.ShouldBeGreaterThan(primary.Price);
        bestQuality.ProductUrl.ShouldStartWith("https://sv.epaenlinea.com/");
    }

    [Fact]
    public void Order_recalculate_total_and_paging_bounds_and_key_masking_work()
    {
        var order = new Order
        {
            Items =
            [
                new OrderItem { LineTotal = 25.50m },
                new OrderItem { LineTotal = 14.50m },
                new OrderItem { LineTotal = 99.00m, IsDeleted = true },
            ],
        };
        order.RecalculateTotal();
        order.TotalAmount.ShouldBe(40.00m);

        var query = new TestPagedQuery { Page = -5, PageSize = 500 };
        query.Page.ShouldBe(1);
        query.PageSize.ShouldBe(100);

        AiProviderConfig.MaskKey("sk-abc123456789").ShouldBe("****6789");
        AiProviderConfig.MaskKey("123").ShouldBe("****");

        var fenced = "Here is the grounded result:\n```json\n{\"matches\":[{\"price\":12.5}]}\n```";
        AiProductLookupRouter.ExtractJsonObject(fenced).ShouldBe("{\"matches\":[{\"price\":12.5}]}");
    }

    [Fact]
    public void Product_url_resolver_rejects_image_urls_and_uses_grounded_store_page_or_search_fallback()
    {
        var vidri = new StoreLookupTarget(Guid.NewGuid(), "Vidrí", "https://www.vidri.com.sv", "SV", 2, false, false);
        const string imageUrl = "https://ferreteriavidri.com/images/items/large/448993.jpg?v=126934";

        AiProductLookupRouter.IsValidProductPageUrl(imageUrl).ShouldBeFalse();
        AiProductLookupRouter.IsValidProductPageUrl("https://www.vidri.com.sv/producto/448993/lampara-techo").ShouldBeTrue();

        var grounded = new[]
        {
            new GroundedWebSource("https://www.vidri.com.sv/categoria/iluminacion", "vidri.com.sv"),
            new GroundedWebSource("https://www.vidri.com.sv/producto/448993/lampara-plafon-led-18w", "vidri.com.sv"),
        };

        var resolvedWithGrounding = AiProductLookupRouter.ResolveProductPageUrl(
            imageUrl,
            vidri,
            "Lámpara de techo plafón led 18w",
            "N/A",
            grounded);
        resolvedWithGrounding.ShouldBe("https://www.vidri.com.sv/producto/448993/lampara-plafon-led-18w");

        var resolvedFallback = AiProductLookupRouter.ResolveProductPageUrl(
            imageUrl,
            vidri,
            "Lámpara plafón led",
            "N/A",
            Array.Empty<GroundedWebSource>());
        resolvedFallback.ShouldStartWith("https://www.vidri.com.sv/busqueda?q=");

        AiProductLookupRouter.IsDeadRedirectTarget(new Uri("https://www.freundferreteria.com/404")).ShouldBeTrue();
        AiProductLookupRouter.IsDeadRedirectTarget(new Uri("https://www.freundferreteria.com/")).ShouldBeTrue();
        AiProductLookupRouter.IsDeadRedirectTarget(new Uri("https://www.vidri.com.sv/producto/448993/lampara")).ShouldBeFalse();
        AiProductLookupRouter.LooksLikeProductPage("https://www.vidri.com.sv/producto/448993/lampara").ShouldBeTrue();
        AiProductLookupRouter.LooksLikeProductPage("https://www.freundferreteria.com/producto/755683").ShouldBeTrue();
        AiProductLookupRouter.LooksLikeProductPage("https://www.freundferreteria.com/iluminacion").ShouldBeFalse();
        AiProductLookupRouter.LooksLikeProductPage("https://www.freundferreteria.com/ideas-y-soluciones/detalle/41").ShouldBeFalse();
        AiProductLookupRouter.LooksLikeProductPage("https://www.freundferreteria.com/grupo-productos/LLPPCM-06040-0305-2026").ShouldBeFalse();

        // Strict SKU-to-URL conflict check prevents linking SKU 629006 to SKU 603189's page
        AiProductLookupRouter.HasConflictingProductId(
            "https://www.freundferreteria.com/producto/lampara-plafon-1-luz-e27-vidrio-diseno/603189",
            "629006").ShouldBeTrue();
        AiProductLookupRouter.HasConflictingProductId(
            "https://www.freundferreteria.com/producto/LaMPARA-PLAFON-1-LUZ-E27-SATINADO-DIFUSOR-BLANCO/629006",
            "629006").ShouldBeFalse();

        var selected = AiProductLookupRouter.SelectFinalMatches(
            [
                new AiProductMatchCandidate(vidri.StoreConfigId, "Vidrí", 2, "Lamp Mid", "1", "https://www.vidri.com.sv/producto/1", 24.95m, "USD", "PrimaryPriority", 0.92m, "mid"),
                new AiProductMatchCandidate(vidri.StoreConfigId, "Vidrí", 2, "Lamp Value", "2", "https://www.vidri.com.sv/producto/2", 19.95m, "USD", "PrimaryPriority", 0.88m, "cheap"),
                new AiProductMatchCandidate(vidri.StoreConfigId, "Vidrí", 2, "Lamp Pro", "3", "https://www.vidri.com.sv/producto/3", 41.95m, "USD", "PrimaryPriority", 0.90m, "pro"),
            ],
            SecondaryMatchStrategy.Both);

        selected.Count.ShouldBe(3);
        selected.Single(m => m.MatchCategory == "PrimaryPriority").ProductTitle.ShouldBe("Lamp Mid");
        selected.Single(m => m.MatchCategory == "Cheapest").Price.ShouldBe(19.95m);
        selected.Single(m => m.MatchCategory == "BestQuality").Price.ShouldBe(41.95m);

        // When PrimaryPriority is already the cheapest ($19.95), a pricier option ($21.95) must be labeled BestQuality, never Cheapest
        var twoItems = AiProductLookupRouter.SelectFinalMatches(
            [
                new AiProductMatchCandidate(vidri.StoreConfigId, "Vidrí", 2, "Lamp Base", "1", "https://www.vidri.com.sv/producto/1", 19.95m, "USD", "PrimaryPriority", 0.95m, "base"),
                new AiProductMatchCandidate(vidri.StoreConfigId, "Vidrí", 2, "Lamp Plus", "2", "https://www.vidri.com.sv/producto/2", 21.95m, "USD", "PrimaryPriority", 0.92m, "plus"),
            ],
            SecondaryMatchStrategy.Both);

        twoItems.Count.ShouldBe(2);
        twoItems.ShouldNotContain(m => m.MatchCategory == "Cheapest");
        twoItems.Single(m => m.MatchCategory == "BestQuality").Price.ShouldBe(21.95m);

        var extractedUrls = AiProductLookupRouter.ExtractUrlsFromText(
            "Found on Freund: https://www.freundferreteria.com/producto/LaMPARA-PLAFON-1-LUZ-E27-SATINADO-DIFUSOR-BLANCO/629006. Also see (https://www.vidri.com.sv/producto/448993/lampara).");
        extractedUrls.Count.ShouldBe(2);
        extractedUrls[0].ShouldBe("https://www.freundferreteria.com/producto/LaMPARA-PLAFON-1-LUZ-E27-SATINADO-DIFUSOR-BLANCO/629006");
        extractedUrls[1].ShouldBe("https://www.vidri.com.sv/producto/448993/lampara");
    }
}
