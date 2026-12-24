using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using SmartOB.Api.Diagnostics;
using SmartOB.Api.Endpoints;
using SmartOB.Api.Seeding;
using SmartOB.SharedKernel.Common.Paging;
using Xunit;

namespace SmartOB.IntegrationTests;

[Collection(SmartObCollection.Name)]
public sealed class ObservabilityAndAuditTests
{
    private readonly SmartObFactory _factory;

    public ObservabilityAndAuditTests(SmartObFactory factory) => _factory = factory;

    [Fact]
    public async Task Health_and_ready_probes_return_structured_json_without_leaks()
    {
        var client = _factory.CreateClient();

        var health = await client.GetAsync("/health");
        health.StatusCode.ShouldBe(HttpStatusCode.OK);
        var healthJson = await health.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(healthJson))
        {
            doc.RootElement.GetProperty("status").GetString().ShouldBe("Healthy");
        }

        var ready = await client.GetAsync("/ready");
        ready.StatusCode.ShouldBe(HttpStatusCode.OK);
        var readyJson = await ready.Content.ReadAsStringAsync();
        readyJson.ShouldNotContain("Password=");
        using (var doc = JsonDocument.Parse(readyJson))
        {
            doc.RootElement.GetProperty("status").GetString().ShouldBe("Healthy");
            doc.RootElement.GetProperty("checks").GetProperty("database").GetProperty("status").GetString().ShouldBe("Healthy");
        }
    }

    [Fact]
    public async Task Correlation_id_header_is_echoed_when_valid_and_sanitized_when_malicious()
    {
        var client = _factory.CreateClient();

        using var validReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        validReq.Headers.Add(CorrelationIdMiddleware.HeaderName, "corr-test-123.abc");
        var validRes = await client.SendAsync(validReq);
        validRes.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single().ShouldBe("corr-test-123.abc");

        using var badReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        badReq.Headers.TryAddWithoutValidation(CorrelationIdMiddleware.HeaderName, "bad header with spaces; DROP TABLE");
        var badRes = await client.SendAsync(badReq);
        var echoed = badRes.Headers.GetValues(CorrelationIdMiddleware.HeaderName).Single();
        echoed.ShouldNotContain("DROP TABLE");
        echoed.ShouldNotContain(" ");
    }

    [Fact]
    public async Task Tenant_admin_can_read_audit_logs_and_technician_is_forbidden()
    {
        using var techClient = await _factory.CreateAuthenticatedClientAsync("tech@demo.smartob.local", DevDataSeeder.DevPassword);
        (await techClient.GetAsync("/api/v1/audit-logs")).StatusCode.ShouldBe(HttpStatusCode.Forbidden);

        using var adminClient = await _factory.CreateAuthenticatedClientAsync("admin@demo.smartob.local", DevDataSeeder.DevPassword);
        var res = await adminClient.GetAsync("/api/v1/audit-logs?page=1&pageSize=10");
        res.StatusCode.ShouldBe(HttpStatusCode.OK);
        var page = await res.Content.ReadFromJsonAsync<PagedResult<AuditLogEndpoints.AuditLogResponse>>(SmartObFactory.JsonOptions);
        page!.TotalCount.ShouldBeGreaterThan(0);
    }
}
