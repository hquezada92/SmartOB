using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Persistence;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Api.Endpoints;

public static class AuditLogEndpoints
{
    public sealed record AuditLogResponse(
        Guid Id,
        Guid? TenantId,
        DateTimeOffset OccurredAt,
        string Action,
        string EntityType,
        string EntityId,
        string? ActorUserId,
        string? CorrelationId,
        string? IpAddress,
        string? ChangedFields,
        string? Details);

    public static IEndpointRouteBuilder MapAuditLogEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/audit-logs")
            .WithTags("Audit Logs")
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove);

        group.MapGet("/", async (
                string? entityType,
                string? action,
                int? page,
                int? pageSize,
                SmartObDbContext db,
                CancellationToken ct) =>
            {
                var p = Math.Max(1, page ?? 1);
                var ps = Math.Clamp(pageSize ?? 20, 1, 100);

                var query = db.AuditLogs.AsNoTracking();
                if (!string.IsNullOrWhiteSpace(entityType))
                {
                    query = query.Where(a => a.EntityType == entityType);
                }

                if (!string.IsNullOrWhiteSpace(action))
                {
                    query = query.Where(a => a.Action == action);
                }

                var ordered = query.OrderByDescending(a => a.OccurredAt);
                var total = await ordered.CountAsync(ct);
                var items = await ordered
                    .Skip((p - 1) * ps)
                    .Take(ps)
                    .Select(a => new AuditLogResponse(
                        a.Id,
                        a.TenantId,
                        a.OccurredAt,
                        a.Action,
                        a.EntityType,
                        a.EntityId,
                        a.ActorUserId,
                        a.CorrelationId,
                        a.IpAddress,
                        a.ChangedFields,
                        a.Details))
                    .ToListAsync(ct);

                return Results.Ok(new PagedResult<AuditLogResponse>(items, p, ps, total));
            })
            .WithSummary("Query append-only PII-free tenant audit logs (read-only)")
            .Produces<PagedResult<AuditLogResponse>>(StatusCodes.Status200OK);

        return app;
    }
}
