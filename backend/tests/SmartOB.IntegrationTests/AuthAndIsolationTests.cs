using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Shouldly;
using SmartOB.Api.Seeding;
using SmartOB.Modules.AiProviders.Application;
using SmartOB.Modules.Identity.Application;
using SmartOB.Modules.Orders.Application;
using SmartOB.Modules.Stores.Application;
using SmartOB.Modules.Tenancy.Application;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;
using Xunit;

namespace SmartOB.IntegrationTests;

[Collection(SmartObCollection.Name)]
public sealed class AuthAndIsolationTests
{
    private readonly SmartObFactory _factory;

    public AuthAndIsolationTests(SmartObFactory factory) => _factory = factory;

    [Fact]
    public async Task Login_refresh_rotation_and_logout_revocation_work()
    {
        var client = _factory.CreateClient();
        var login = await _factory.LoginAsync(client, "tech@demo.smartob.local", DevDataSeeder.DevPassword);
        login.AccessToken.ShouldNotBeNullOrWhiteSpace();
        login.RefreshToken.ShouldNotBeNullOrWhiteSpace();
        login.Roles.ShouldContain(SmartObRoles.Technician);

        // Rotate refresh token
        var refreshRes = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = login.RefreshToken });
        refreshRes.StatusCode.ShouldBe(HttpStatusCode.OK);
        var rotated = await refreshRes.Content.ReadFromJsonAsync<AuthTokenResponse>(SmartObFactory.JsonOptions);
        rotated!.RefreshToken.ShouldNotBe(login.RefreshToken);

        // Replaying old refresh token must fail with 401
        var replayRes = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = login.RefreshToken });
        replayRes.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);

        // Logout revokes the new token
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", rotated.AccessToken);
        var logoutRes = await client.PostAsJsonAsync("/api/v1/auth/logout", new { refreshToken = rotated.RefreshToken });
        logoutRes.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        var afterLogout = await client.PostAsJsonAsync("/api/v1/auth/refresh", new { refreshToken = rotated.RefreshToken });
        afterLogout.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Cross_tenant_isolation_and_rbac_prevent_unauthorized_access()
    {
        using var appAdmin = await _factory.CreateAuthenticatedClientAsync("appadmin@smartob.local", DevDataSeeder.DevPassword);
        var suffix = Guid.NewGuid().ToString("N")[..6];

        // Create two independent tenants
        var t1Res = await appAdmin.PostAsJsonAsync("/api/v1/tenants", new { name = $"Alpha Corp {suffix}", slug = $"alpha-{suffix}", defaultCountryCode = "SV" });
        t1Res.StatusCode.ShouldBe(HttpStatusCode.Created);
        var tenantA = (await t1Res.Content.ReadFromJsonAsync<TenantResponse>(SmartObFactory.JsonOptions))!;

        var t2Res = await appAdmin.PostAsJsonAsync("/api/v1/tenants", new { name = $"Beta Corp {suffix}", slug = $"beta-{suffix}", defaultCountryCode = "US" });
        t2Res.StatusCode.ShouldBe(HttpStatusCode.Created);
        var tenantB = (await t2Res.Content.ReadFromJsonAsync<TenantResponse>(SmartObFactory.JsonOptions))!;

        // Create TenantAdmin & Technician in Tenant A, and TenantAdmin in Tenant B
        var adminAEmail = $"admin-a-{suffix}@smartob.local";
        var techAEmail = $"tech-a-{suffix}@smartob.local";
        var adminBEmail = $"admin-b-{suffix}@smartob.local";

        (await appAdmin.PostAsJsonAsync("/api/v1/users", new { email = adminAEmail, fullName = "Admin A", password = DevDataSeeder.DevPassword, role = SmartObRoles.TenantAdmin, tenantId = tenantA.Id }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        (await appAdmin.PostAsJsonAsync("/api/v1/users", new { email = techAEmail, fullName = "Tech A", password = DevDataSeeder.DevPassword, role = SmartObRoles.Technician, tenantId = tenantA.Id }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);
        (await appAdmin.PostAsJsonAsync("/api/v1/users", new { email = adminBEmail, fullName = "Admin B", password = DevDataSeeder.DevPassword, role = SmartObRoles.TenantAdmin, tenantId = tenantB.Id }))
            .StatusCode.ShouldBe(HttpStatusCode.Created);

        using var clientAdminA = await _factory.CreateAuthenticatedClientAsync(adminAEmail, DevDataSeeder.DevPassword);
        using var clientTechA = await _factory.CreateAuthenticatedClientAsync(techAEmail, DevDataSeeder.DevPassword);
        using var clientAdminB = await _factory.CreateAuthenticatedClientAsync(adminBEmail, DevDataSeeder.DevPassword);

        // TenantAdmin A cannot escalate to AppAdmin or create user in Tenant B
        var escalate = await clientAdminA.PostAsJsonAsync("/api/v1/users", new { email = $"esc-{suffix}@smartob.local", fullName = "Esc", password = DevDataSeeder.DevPassword, role = SmartObRoles.AppAdmin });
        escalate.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        var crossCreate = await clientAdminA.PostAsJsonAsync("/api/v1/users", new { email = $"cross-{suffix}@smartob.local", fullName = "Cross", password = DevDataSeeder.DevPassword, role = SmartObRoles.Technician, tenantId = tenantB.Id });
        crossCreate.StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Technician cannot create AI provider or store
        (await clientTechA.PostAsJsonAsync("/api/v1/ai-providers", new { name = "Blocked", providerKind = AiProviderKind.Simulated, modelName = "sim", apiKey = "k" }))
            .StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        // Tenant A creates AI provider, store, and order
        var aiRes = await clientAdminA.PostAsJsonAsync("/api/v1/ai-providers", new { name = "Tenant A Gemini", providerKind = AiProviderKind.Simulated, modelName = "sim-a", apiKey = "sk-tenant-a-9999", setActive = true });
        aiRes.StatusCode.ShouldBe(HttpStatusCode.Created);
        var aiA = (await aiRes.Content.ReadFromJsonAsync<AiProviderResponse>(SmartObFactory.JsonOptions))!;

        var storeRes = await clientAdminA.PostAsJsonAsync("/api/v1/stores", new { name = "Freund A", baseUrl = "https://www.freundferreteria.com", countryCode = "SV", lookupPriority = 1 });
        storeRes.StatusCode.ShouldBe(HttpStatusCode.Created);
        var storeA = (await storeRes.Content.ReadFromJsonAsync<StoreResponse>(SmartObFactory.JsonOptions))!;

        var orderRes = await clientTechA.PostAsJsonAsync("/api/v1/orders", new { title = "Tenant A Electrical Materials", countryCode = "SV" });
        orderRes.StatusCode.ShouldBe(HttpStatusCode.Created);
        var orderA = (await orderRes.Content.ReadFromJsonAsync<OrderDetailResponse>(SmartObFactory.JsonOptions))!;

        // Tenant B MUST NOT see any of Tenant A's records (RLS + EF global filters)
        (await clientAdminB.GetAsync($"/api/v1/ai-providers/{aiA.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await clientAdminB.GetAsync($"/api/v1/stores/{storeA.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await clientAdminB.GetAsync($"/api/v1/orders/{orderA.Id}")).StatusCode.ShouldBe(HttpStatusCode.NotFound);

        var ordersB = await clientAdminB.GetFromJsonAsync<PagedResult<OrderSummaryResponse>>("/api/v1/orders", SmartObFactory.JsonOptions);
        ordersB!.TotalCount.ShouldBe(0);
    }
}
