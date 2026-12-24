using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using Npgsql;
using Shouldly;
using SmartOB.Api.Seeding;
using SmartOB.Modules.Orders.Application;
using SmartOB.Modules.Stores.Application;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;
using Xunit;

namespace SmartOB.IntegrationTests;

[Collection(SmartObCollection.Name)]
public sealed class SecurityReviewTests
{
    private static readonly string[] AllTenantTables =
    [
        "ai_provider_configs",
        "store_configs",
        "orders",
        "order_items",
        "product_matches",
        "audit_logs",
        "outbox_messages",
    ];

    private static readonly byte[] ValidPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
    ];

    private readonly SmartObFactory _factory;

    public SecurityReviewTests(SmartObFactory factory) => _factory = factory;

    [Fact]
    public async Task All_tenant_tables_have_enable_and_force_rls_and_default_deny_as_smartob_app()
    {
        // Trigger startup seeding so tables contain real data
        using var _ = await _factory.CreateAuthenticatedClientAsync("admin@demo.smartob.local", DevDataSeeder.DevPassword);

        await using var conn = new NpgsqlConnection(_factory.AppRoleConnectionString);
        await conn.OpenAsync();

        // Confirm smartob_app is NOT superuser and has NO BYPASSRLS
        await using (var roleCmd = new NpgsqlCommand(
            "SELECT rolsuper, rolbypassrls FROM pg_roles WHERE rolname = 'smartob_app'", conn))
        await using (var reader = await roleCmd.ExecuteReaderAsync())
        {
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.GetBoolean(0).ShouldBeFalse();
            reader.GetBoolean(1).ShouldBeFalse();
        }

        // Clear session tenant context -> must default-deny every tenant table
        await using (var resetCmd = new NpgsqlCommand(
            "SELECT set_config('app.bypass_rls', 'off', false), set_config('app.tenant_id', '00000000-0000-0000-0000-000000000000', false);", conn))
        {
            await resetCmd.ExecuteNonQueryAsync();
        }

        foreach (var table in AllTenantTables)
        {
            await using (var rlsCmd = new NpgsqlCommand("""
                SELECT c.relrowsecurity, c.relforcerowsecurity
                FROM pg_class c
                JOIN pg_namespace n ON n.oid = c.relnamespace
                WHERE n.nspname = 'public' AND c.relname = @t
                """, conn))
            {
                rlsCmd.Parameters.AddWithValue("t", table);
                await using var r = await rlsCmd.ExecuteReaderAsync();
                (await r.ReadAsync()).ShouldBeTrue($"Table {table} must exist");
                r.GetBoolean(0).ShouldBeTrue($"Table {table} must have ENABLE ROW LEVEL SECURITY");
                r.GetBoolean(1).ShouldBeTrue($"Table {table} must have FORCE ROW LEVEL SECURITY");
            }

            await using (var policyCmd = new NpgsqlCommand("""
                SELECT COUNT(*) FROM pg_policies
                WHERE schemaname = 'public' AND tablename = @t AND policyname = 'tenant_isolation'
                """, conn))
            {
                policyCmd.Parameters.AddWithValue("t", table);
                var count = Convert.ToInt64(await policyCmd.ExecuteScalarAsync());
                count.ShouldBe(1L, $"Table {table} must define tenant_isolation policy");
            }

            await using (var countCmd = new NpgsqlCommand($"""SELECT COUNT(*) FROM "{table}" """, conn))
            {
                var visibleRows = Convert.ToInt64(await countCmd.ExecuteScalarAsync());
                visibleRows.ShouldBe(0L, $"Table {table} must default-deny without tenant context");
            }
        }

        // Confirm REVOKE UPDATE ON audit_logs FROM smartob_app is enforced
        await using (var updateCmd = new NpgsqlCommand("""UPDATE audit_logs SET "Action" = 'Tampered'""", conn))
        {
            var ex = await Should.ThrowAsync<PostgresException>(() => updateCmd.ExecuteNonQueryAsync());
            ex.SqlState.ShouldBe("42501"); // insufficient_privilege
        }
    }

    [Fact]
    public async Task Sensitive_db_fields_and_uploaded_photos_are_encrypted_at_rest()
    {
        using var adminClient = await _factory.CreateAuthenticatedClientAsync("admin@demo.smartob.local", DevDataSeeder.DevPassword);
        const string plainApiKey = "sk-plaintext-secret-must-not-appear-in-pg";
        const string plainStoreSecret = "StoreCheckoutPassword!Plaintext";

        var aiRes = await adminClient.PostAsJsonAsync("/api/v1/ai-providers", new
        {
            name = "Ciphertext Check Provider",
            providerKind = AiProviderKind.OpenAi,
            modelName = "gpt-4o",
            apiKey = plainApiKey,
            setActive = false,
        });
        aiRes.StatusCode.ShouldBe(HttpStatusCode.Created);

        var storeRes = await adminClient.PostAsJsonAsync("/api/v1/stores", new
        {
            name = "Ciphertext Check Store",
            baseUrl = "https://example.com",
            countryCode = "SV",
            lookupPriority = 99,
            autoPurchaseEnabled = true,
            accountUsername = "secret-buyer-user",
            accountSecret = plainStoreSecret,
        });
        storeRes.StatusCode.ShouldBe(HttpStatusCode.Created);
        var store = (await storeRes.Content.ReadFromJsonAsync<StoreResponse>(SmartObFactory.JsonOptions))!;

        // Inspect raw PostgreSQL columns directly as DB owner
        await using var conn = new NpgsqlConnection(_factory.OwnerConnectionString);
        await conn.OpenAsync();

        await using (var cmd = new NpgsqlCommand("""SELECT "ApiKey" FROM ai_provider_configs WHERE "Name" = 'Ciphertext Check Provider'""", conn))
        {
            var raw = (string)(await cmd.ExecuteScalarAsync())!;
            raw.ShouldNotBe(plainApiKey);
            raw.ShouldNotContain("sk-plaintext");
        }

        await using (var cmd = new NpgsqlCommand("""SELECT "AccountUsername", "AccountSecret" FROM store_configs WHERE "Id" = @id""", conn))
        {
            cmd.Parameters.AddWithValue("id", store.Id);
            await using var reader = await cmd.ExecuteReaderAsync();
            (await reader.ReadAsync()).ShouldBeTrue();
            reader.GetString(0).ShouldNotContain("secret-buyer-user");
            reader.GetString(1).ShouldNotContain(plainStoreSecret);
        }

        // Upload photo and confirm raw storage bytes do NOT contain PNG magic header
        var order = (await (await adminClient.PostAsJsonAsync("/api/v1/orders", new { title = "Photo Crypto Test", countryCode = "SV" }))
            .Content.ReadFromJsonAsync<OrderDetailResponse>(SmartObFactory.JsonOptions))!;
        var item = (await (await adminClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/items", new { itemName = "Anchor Bolt", quantity = 1 }))
            .Content.ReadFromJsonAsync<OrderItemResponse>(SmartObFactory.JsonOptions))!;

        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(ValidPngBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(fileContent, "file", "bolt.png");

        var uploadRes = await adminClient.PostAsync($"/api/v1/orders/{order.Id}/items/{item.Id}/photo", form);
        uploadRes.StatusCode.ShouldBe(HttpStatusCode.OK);

        var storedBlob = _factory.Storage.Objects.Single(kv => kv.Key.Contains(item.Id.ToString())).Value;
        storedBlob.Take(8).SequenceEqual(ValidPngBytes.Take(8)).ShouldBeFalse();
    }

    [Fact]
    public async Task Spoofed_mime_magic_bytes_upload_returns_400()
    {
        using var techClient = await _factory.CreateAuthenticatedClientAsync("tech@demo.smartob.local", DevDataSeeder.DevPassword);
        var order = (await (await techClient.PostAsJsonAsync("/api/v1/orders", new { title = "Spoof Upload Test", countryCode = "SV" }))
            .Content.ReadFromJsonAsync<OrderDetailResponse>(SmartObFactory.JsonOptions))!;
        var item = (await (await techClient.PostAsJsonAsync($"/api/v1/orders/{order.Id}/items", new { itemName = "Wire", quantity = 1 }))
            .Content.ReadFromJsonAsync<OrderItemResponse>(SmartObFactory.JsonOptions))!;

        using var form = new MultipartFormDataContent();
        var htmlBytes = Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>");
        var spoofed = new ByteArrayContent(htmlBytes);
        spoofed.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(spoofed, "file", "evil.png");

        var res = await techClient.PostAsync($"/api/v1/orders/{order.Id}/items/{item.Id}/photo", form);
        res.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await res.Content.ReadAsStringAsync()).ShouldContain("invalid_file_signature");
    }

    [Fact]
    public async Task Five_failed_logins_lock_account_without_enumeration_and_write_audit_entry()
    {
        using var adminClient = await _factory.CreateAuthenticatedClientAsync("admin@demo.smartob.local", DevDataSeeder.DevPassword);
        var email = $"lockout-{Guid.NewGuid():N}@demo.smartob.local";
        var createRes = await adminClient.PostAsJsonAsync("/api/v1/users", new
        {
            email,
            fullName = "Lockout Target",
            password = DevDataSeeder.DevPassword,
            role = SmartObRoles.Technician,
        });
        createRes.StatusCode.ShouldBe(HttpStatusCode.Created);

        using var anonClient = _factory.CreateClient();
        for (var i = 0; i < 5; i++)
        {
            var fail = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "WrongPassword!999" });
            fail.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await fail.Content.ReadAsStringAsync()).ShouldContain("Invalid email or password.");
        }

        // 6th attempt with the VALID password must still fail with the exact same anti-enumeration message
        var lockedRes = await anonClient.PostAsJsonAsync("/api/v1/auth/login", new { email, password = DevDataSeeder.DevPassword });
        lockedRes.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await lockedRes.Content.ReadAsStringAsync()).ShouldContain("Invalid email or password.");

        // Verify security headers on API responses
        lockedRes.Headers.CacheControl?.NoStore.ShouldBeTrue();
        lockedRes.Headers.GetValues("X-Content-Type-Options").Single().ShouldBe("nosniff");
        lockedRes.Headers.GetValues("X-Frame-Options").Single().ShouldBe("DENY");

        // Verify audit_logs captured reason=locked_out
        await using var conn = new NpgsqlConnection(_factory.OwnerConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            SELECT COUNT(*) FROM audit_logs
            WHERE "Action" = 'Auth.LoginFailed' AND "Details" = 'reason=locked_out'
            """, conn);
        Convert.ToInt64(await cmd.ExecuteScalarAsync()).ShouldBeGreaterThan(0L);
    }
}
