using System.Diagnostics;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Api.Diagnostics;

public sealed class TenantTelemetryMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<TenantTelemetryMiddleware> _logger;

    public TenantTelemetryMiddleware(RequestDelegate next, ILogger<TenantTelemetryMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context, ITenantContext tenant, ICurrentUser user)
    {
        var tenantTag = tenant.TenantId?.ToString() ?? (tenant.IgnoreTenantFilter ? "platform" : null);
        var actorTag = user.UserId;

        if (tenantTag is not null)
        {
            Activity.Current?.SetTag("smartob.tenant_id", tenantTag);
        }

        if (actorTag is not null)
        {
            Activity.Current?.SetTag("smartob.actor_user_id", actorTag);
        }

        if (tenantTag is null && actorTag is null)
        {
            await _next(context);
            return;
        }

        using var scope = _logger.BeginScope(new Dictionary<string, object?>
        {
            ["TenantId"] = tenantTag,
            ["ActorUserId"] = actorTag,
        });

        await _next(context);
    }
}
