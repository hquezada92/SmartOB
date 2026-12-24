using Microsoft.AspNetCore.Http;
using SmartOB.Infrastructure.Persistence;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Infrastructure.Audit;

public sealed class AuditLogger : IAuditLogger
{
    private readonly ISystemDbContextFactory _dbFactory;
    private readonly ITenantContext _tenantContext;
    private readonly ICurrentUser _currentUser;
    private readonly IHttpContextAccessor _httpContextAccessor;

    public AuditLogger(
        ISystemDbContextFactory dbFactory,
        ITenantContext tenantContext,
        ICurrentUser currentUser,
        IHttpContextAccessor httpContextAccessor)
    {
        _dbFactory = dbFactory;
        _tenantContext = tenantContext;
        _currentUser = currentUser;
        _httpContextAccessor = httpContextAccessor;
    }

    public async Task LogAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        var http = _httpContextAccessor.HttpContext;
        var targetTenantId = auditEvent.TenantId ?? _tenantContext.TenantId;
        var entry = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = targetTenantId,
            OccurredAt = DateTimeOffset.UtcNow,
            Action = auditEvent.Action,
            EntityType = auditEvent.EntityType,
            EntityId = auditEvent.EntityId,
            ActorUserId = _currentUser.UserId,
            CorrelationId = AuditEntryFactory.Truncate(http?.TraceIdentifier, 128),
            IpAddress = AuditEntryFactory.Truncate(http?.Connection.RemoteIpAddress?.ToString(), 64),
            Details = AuditEntryFactory.Truncate(auditEvent.Details, 2000),
        };

        await using var db = _dbFactory.CreateSystemBypassContext(
            tenantId: targetTenantId,
            currentUser: _currentUser,
            httpContextAccessor: _httpContextAccessor);

        db.AuditLogs.Add(entry);
        await db.SaveChangesAsync(cancellationToken);
    }
}
