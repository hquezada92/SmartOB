using Microsoft.Extensions.Diagnostics.HealthChecks;
using SmartOB.Infrastructure.Persistence;

namespace SmartOB.Api.Diagnostics;

public sealed class DatabaseHealthCheck : IHealthCheck
{
    private readonly SmartObDbContext _db;

    public DatabaseHealthCheck(SmartObDbContext db) => _db = db;

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var canConnect = await _db.Database.CanConnectAsync(cancellationToken);
            return canConnect
                ? HealthCheckResult.Healthy("PostgreSQL reachable.")
                : HealthCheckResult.Unhealthy("PostgreSQL unreachable.");
        }
        catch
        {
            return HealthCheckResult.Unhealthy("Database connectivity check failed.");
        }
    }
}

public static class HealthCheckResponseWriter
{
    public static Task WriteJsonAsync(HttpContext context, HealthReport report)
    {
        context.Response.ContentType = "application/json; charset=utf-8";
        var payload = new
        {
            status = report.Status.ToString(),
            totalDurationMs = Math.Round(report.TotalDuration.TotalMilliseconds, 2),
            checks = report.Entries.ToDictionary(
                kvp => kvp.Key,
                kvp => new
                {
                    status = kvp.Value.Status.ToString(),
                    durationMs = Math.Round(kvp.Value.Duration.TotalMilliseconds, 2),
                    description = kvp.Value.Description,
                }),
        };
        return context.Response.WriteAsJsonAsync(payload);
    }
}
