using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using SmartOB.Infrastructure.Identity;
using SmartOB.Infrastructure.Outbox;
using SmartOB.SharedKernel.Domain;

namespace SmartOB.Infrastructure.Audit;

public static class AuditEntryFactory
{
    private const int MaxChangedFieldsLength = 2000;
    private const int MaxCorrelationLength = 128;
    private const int MaxIpLength = 64;

    private static readonly HashSet<string> ExcludedProperties = new(StringComparer.Ordinal)
    {
        nameof(AuditableEntity.CreatedAt),
        nameof(AuditableEntity.CreatedBy),
        nameof(AuditableEntity.UpdatedAt),
        nameof(AuditableEntity.UpdatedBy),
        nameof(ISoftDeletable.IsDeleted),
        nameof(ISoftDeletable.DeletedAt),
        "ConcurrencyStamp",
        "SecurityStamp",
    };

    public static bool ShouldAudit(Type clrType)
    {
        if (!typeof(BaseEntity).IsAssignableFrom(clrType))
        {
            return false;
        }

        return clrType != typeof(AuditLog)
               && clrType != typeof(RefreshToken)
               && clrType != typeof(OutboxMessage);
    }

    public static string? FormatChangedFields(IEnumerable<string> propertyNames)
    {
        var sorted = propertyNames
            .Where(name => !string.IsNullOrWhiteSpace(name) && !ExcludedProperties.Contains(name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        if (sorted.Length == 0)
        {
            return null;
        }

        var joined = string.Join(", ", sorted);
        return joined.Length <= MaxChangedFieldsLength
            ? joined
            : joined[..MaxChangedFieldsLength];
    }

    public static AuditLog? FromEntityEntry(
        EntityEntry entry,
        Guid? ambientTenantId,
        string? actorUserId,
        string? correlationId,
        string? ipAddress)
    {
        var clrType = entry.Entity.GetType();
        if (!ShouldAudit(clrType))
        {
            return null;
        }

        var entity = (BaseEntity)entry.Entity;
        var tenantId = entry.Entity is ITenantEntity tenantEntity && tenantEntity.TenantId != Guid.Empty
            ? tenantEntity.TenantId
            : ambientTenantId;

        string action;
        string? changedFields = null;

        if (entry.State == EntityState.Added)
        {
            action = "Entity.Created";
            changedFields = FormatChangedFields(entry.Properties.Select(p => p.Metadata.Name));
        }
        else if (entry.State == EntityState.Modified)
        {
            var isSoftDelete = entry.Entity is ISoftDeletable soft && soft.IsDeleted
                               && entry.Property(nameof(ISoftDeletable.IsDeleted)).IsModified;
            action = isSoftDelete ? "Entity.SoftDeleted" : "Entity.Updated";
            changedFields = FormatChangedFields(entry.Properties
                .Where(p => p.IsModified)
                .Select(p => p.Metadata.Name));
        }
        else if (entry.State == EntityState.Deleted)
        {
            action = "Entity.Deleted";
        }
        else
        {
            return null;
        }

        return new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            OccurredAt = DateTimeOffset.UtcNow,
            Action = action,
            EntityType = clrType.Name,
            EntityId = entity.Id.ToString(),
            ActorUserId = actorUserId,
            CorrelationId = Truncate(correlationId, MaxCorrelationLength),
            IpAddress = Truncate(ipAddress, MaxIpLength),
            ChangedFields = changedFields,
        };
    }

    public static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Length <= maxLength ? value : value[..maxLength];
    }
}
