using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Shouldly;
using SmartOB.Api.Seeding;
using SmartOB.Modules.AiProviders.Application;
using SmartOB.Modules.Orders.Application;
using SmartOB.Modules.Stores.Application;
using SmartOB.Modules.Tenancy.Application;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;
using Xunit;

namespace SmartOB.IntegrationTests;

[Collection(SmartObCollection.Name)]
public sealed class SmartOrderWorkflowTests
{
    private static readonly byte[] ValidPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53,
        0xDE,
    ];

    private readonly SmartObFactory _factory;

    public SmartOrderWorkflowTests(SmartObFactory factory) => _factory = factory;

    [Fact]
    public async Task End_to_end_smart_order_photo_ai_lookup_priority_approval_and_auto_purchase()
    {
        using var appAdmin = await _factory.CreateAuthenticatedClientAsync("appadmin@smartob.local", DevDataSeeder.DevPassword);
        var suffix = Guid.NewGuid().ToString("N")[..6];

        var tenant = (await (await appAdmin.PostAsJsonAsync("/api/v1/tenants", new { name = $"Constructora {suffix}", slug = $"const-{suffix}", defaultCountryCode = "SV" }))
            .Content.ReadFromJsonAsync<TenantResponse>(SmartObFactory.JsonOptions))!;

        var adminEmail = $"wf-admin-{suffix}@smartob.local";
        var techEmail = $"wf-tech-{suffix}@smartob.local";
        var approverEmail = $"wf-approver-{suffix}@smartob.local";

        await appAdmin.PostAsJsonAsync("/api/v1/users", new { email = adminEmail, fullName = "WF Admin", password = DevDataSeeder.DevPassword, role = SmartObRoles.TenantAdmin, tenantId = tenant.Id });
        await appAdmin.PostAsJsonAsync("/api/v1/users", new { email = techEmail, fullName = "WF Tech", password = DevDataSeeder.DevPassword, role = SmartObRoles.Technician, tenantId = tenant.Id });
        await appAdmin.PostAsJsonAsync("/api/v1/users", new { email = approverEmail, fullName = "WF Approver", password = DevDataSeeder.DevPassword, role = SmartObRoles.Approver, tenantId = tenant.Id });

        using var adminClient = await _factory.CreateAuthenticatedClientAsync(adminEmail, DevDataSeeder.DevPassword);
        using var techClient = await _factory.CreateAuthenticatedClientAsync(techEmail, DevDataSeeder.DevPassword);
        using var approverClient = await _factory.CreateAuthenticatedClientAsync(approverEmail, DevDataSeeder.DevPassword);

        // 1. Countries catalog includes El Salvador (SV) and United States (US)
        var countries = await techClient.GetFromJsonAsync<IReadOnlyList<CountryResponse>>("/api/v1/countries", SmartObFactory.JsonOptions);
        countries.ShouldNotBeNull();
        countries.Select(c => c.Code).ShouldContain("SV");
        countries.Select(c => c.Code).ShouldContain("US");

        // 2. Register multiple AI providers, switch active one, check status & credits
        var gemini = (await (await adminClient.PostAsJsonAsync("/api/v1/ai-providers", new
        {
            name = "Gemini Flash",
            providerKind = AiProviderKind.Gemini,
            modelName = "gemini-2.5-flash",
            apiKey = "AIzaSy-secret-gemini-key-4321",
            setActive = true,
        })).Content.ReadFromJsonAsync<AiProviderResponse>(SmartObFactory.JsonOptions))!;
        gemini.ApiKeyHint.ShouldBe("****4321");
        gemini.IsActive.ShouldBeTrue();

        var sim = (await (await adminClient.PostAsJsonAsync("/api/v1/ai-providers", new
        {
            name = "Simulated AI",
            providerKind = AiProviderKind.Simulated,
            modelName = "smartob-sim-v1",
            apiKey = "sim-key-8888",
            setActive = false,
        })).Content.ReadFromJsonAsync<AiProviderResponse>(SmartObFactory.JsonOptions))!;

        var activated = (await (await adminClient.PostAsync($"/api/v1/ai-providers/{sim.Id}/activate", null))
            .Content.ReadFromJsonAsync<AiProviderResponse>(SmartObFactory.JsonOptions))!;
        activated.IsActive.ShouldBeTrue();

        var checkedProvider = (await (await adminClient.PostAsync($"/api/v1/ai-providers/{sim.Id}/check-status", null))
            .Content.ReadFromJsonAsync<AiProviderResponse>(SmartObFactory.JsonOptions))!;
        checkedProvider.Status.ShouldBe("Healthy");
        checkedProvider.RemainingCredits.ShouldBe(100.00m);

        // 3. Configure El Salvador stores with priority & encrypted auto-purchase credentials
        var epa = (await (await adminClient.PostAsJsonAsync("/api/v1/stores", new
        {
            name = "EPA El Salvador",
            baseUrl = "https://sv.epaenlinea.com",
            countryCode = "SV",
            lookupPriority = 1,
            isEnabled = true,
            autoPurchaseEnabled = false,
        })).Content.ReadFromJsonAsync<StoreResponse>(SmartObFactory.JsonOptions))!;

        var freund = (await (await adminClient.PostAsJsonAsync("/api/v1/stores", new
        {
            name = "Freund",
            baseUrl = "https://www.freundferreteria.com",
            countryCode = "SV",
            lookupPriority = 2,
            isEnabled = true,
            autoPurchaseEnabled = true,
            accountUsername = "buyer@constructora.sv",
            accountSecret = "SuperSecretStorePass!99",
        })).Content.ReadFromJsonAsync<StoreResponse>(SmartObFactory.JsonOptions))!;
        freund.HasCredentials.ShouldBeTrue();

        var vidri = (await (await adminClient.PostAsJsonAsync("/api/v1/stores", new
        {
            name = "Vidri",
            baseUrl = "https://www.vidri.com.sv",
            countryCode = "SV",
            lookupPriority = 3,
            isEnabled = true,
        })).Content.ReadFromJsonAsync<StoreResponse>(SmartObFactory.JsonOptions))!;

        // Reorder priorities so Freund becomes priority #1!
        var reorderRes = await adminClient.PutAsJsonAsync("/api/v1/stores/priorities", new
        {
            items = new[]
            {
                new { storeId = freund.Id, lookupPriority = 1 },
                new { storeId = vidri.Id, lookupPriority = 2 },
                new { storeId = epa.Id, lookupPriority = 3 },
            },
        });
        reorderRes.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var orderedStores = await techClient.GetFromJsonAsync<PagedResult<StoreResponse>>("/api/v1/stores?countryCode=SV", SmartObFactory.JsonOptions);
        orderedStores!.Items[0].Name.ShouldBe("Freund");
        orderedStores.Items[1].Name.ShouldBe("Vidri");
        orderedStores.Items[2].Name.ShouldBe("EPA El Salvador");

        // 4. Technician creates multi-item order, uploads photo, and runs AI lookup
        var order = (await (await techClient.PostAsJsonAsync("/api/v1/orders", new
        {
            title = "Job Site #12 Plumbing & Fasteners",
            countryCode = "SV",
            secondaryMatchPreference = SecondaryMatchStrategy.Both,
            autoPurchaseOnApproval = true,
        })).Content.ReadFromJsonAsync<OrderDetailResponse>(SmartObFactory.JsonOptions))!;

        var item1 = (await (await techClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/items", new
        {
            itemName = "1/2 PVC Ball Valve",
            description = "Heavy duty brass stem",
            quantity = 3,
        })).Content.ReadFromJsonAsync<OrderItemResponse>(SmartObFactory.JsonOptions))!;

        var item2 = (await (await techClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/items", new
        {
            itemName = "Teflon Thread Tape",
            quantity = 5,
        })).Content.ReadFromJsonAsync<OrderItemResponse>(SmartObFactory.JsonOptions))!;

        // Upload valid PNG photo for item 1
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(ValidPngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "valve-photo.png");

        var uploadRes = await techClient.PostAsync($"/api/v1/orders/{order.Id}/items/{item1.Id}/photo", form);
        uploadRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var afterUpload = (await uploadRes.Content.ReadFromJsonAsync<OrderItemResponse>(SmartObFactory.JsonOptions))!;
        afterUpload.HasPhoto.ShouldBeTrue();

        // Download photo via app-mediated endpoint and verify plaintext round-trip + Cache-Control
        var dlRes = await techClient.GetAsync($"/api/v1/orders/{order.Id}/items/{item1.Id}/photo");
        dlRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        dlRes.Headers.CacheControl?.NoStore.ShouldBeTrue();
        (await dlRes.Content.ReadAsByteArrayAsync()).ShouldBe(ValidPngBytes);

        // Run AI lookups for both items
        var lookup1 = (await (await techClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/items/{item1.Id}/lookup", new { }))
            .Content.ReadFromJsonAsync<OrderItemResponse>(SmartObFactory.JsonOptions))!;
        lookup1.Matches.Count.ShouldBe(3);
        lookup1.Matches.Single(m => m.MatchCategory == "PrimaryPriority").StoreName.ShouldBe("Freund");
        lookup1.Matches.ShouldContain(m => m.MatchCategory == "Cheapest" && m.ProductUrl.StartsWith("https://www.vidri.com.sv/"));
        lookup1.Matches.ShouldContain(m => m.MatchCategory == "BestQuality" && m.ProductUrl.StartsWith("https://sv.epaenlinea.com/"));
        lookup1.SelectedMatchId.ShouldNotBeNull();
        lookup1.NextLookupAllowedAt.ShouldNotBeNull();

        // Immediate repeat lookup on the SAME item must be rate-limited (429 Too Many Requests)
        var repeatLookupRes = await techClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/items/{item1.Id}/lookup", new { });
        repeatLookupRes.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await repeatLookupRes.Content.ReadAsStringAsync()).ShouldContain("rate_limited");

        var lookup2 = (await (await techClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/items/{item2.Id}/lookup", new { }))
            .Content.ReadFromJsonAsync<OrderItemResponse>(SmartObFactory.JsonOptions))!;
        lookup2.SelectedMatchId.ShouldNotBeNull();

        // Submit order for approval
        var submitted = (await (await techClient.PostAsync($"/api/v1/orders/{order.Id}/submit", null))
            .Content.ReadFromJsonAsync<OrderDetailResponse>(SmartObFactory.JsonOptions))!;
        submitted.Status.ShouldBe("Submitted");
        submitted.TotalAmount.ShouldBeGreaterThan(0m);

        // Technician cannot approve their own order (403 Forbidden)
        (await techClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/approve", new { reviewNotes = "Trying" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // 5. Cheapest option is auto-selected by default; approver can switch items to PrimaryPriority (Freund) for auto-purchase
        var cheapestMatch = lookup1.Matches.Single(m => m.MatchCategory == "Cheapest");
        var primaryMatch = lookup1.Matches.Single(m => m.MatchCategory == "PrimaryPriority");
        var primaryMatch2 = lookup2.Matches.Single(m => m.MatchCategory == "PrimaryPriority");
        lookup1.SelectedMatchId.ShouldBe(cheapestMatch.Id);

        var switchedPrimary = (await (await approverClient.PostAsJsonAsync(
            $"/api/v1/orders/{order.Id}/items/{item1.Id}/select-match",
            new { matchId = primaryMatch.Id }))
            .Content.ReadFromJsonAsync<OrderDetailResponse>(SmartObFactory.JsonOptions))!;
        switchedPrimary.TotalAmount.ShouldBeGreaterThan(submitted.TotalAmount);

        await approverClient.PostAsJsonAsync(
            $"/api/v1/orders/{order.Id}/items/{item2.Id}/select-match",
            new { matchId = primaryMatch2.Id });

        // Approve -> triggers automatic purchase on Freund (autoPurchaseEnabled + credentials)
        var approvedRes = await approverClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/approve", new { reviewNotes = "Approved for site #12" });
        approvedRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var approved = (await approvedRes.Content.ReadFromJsonAsync<OrderDetailResponse>(SmartObFactory.JsonOptions))!;

        approved.Status.ShouldBe("PurchaseSubmitted");
        approved.Items.All(i => i.PurchaseStatus == "Succeeded").ShouldBeTrue();
        approved.Items.All(i => !string.IsNullOrWhiteSpace(i.ExternalPurchaseReference)).ShouldBeTrue();
    }
}
