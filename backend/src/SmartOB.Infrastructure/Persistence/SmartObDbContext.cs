using System.Linq.Expressions;
using System.Reflection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SmartOB.Infrastructure.Audit;
using SmartOB.Infrastructure.Identity;
using SmartOB.Infrastructure.Integrations;
using SmartOB.Infrastructure.Outbox;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Domain;

namespace SmartOB.Infrastructure.Persistence;

public sealed class SmartObDbContext : IdentityDbContext<ApplicationUser, ApplicationRole, Guid>
{
    private readonly ITenantContext _tenantContext;
    private readonly ICurrentUser _currentUser;
    private readonly IModuleAssemblies _moduleAssemblies;
    private readonly IEncryptionService? _encryption;
    private readonly IHttpContextAccessor? _httpContextAccessor;

    public SmartObDbContext(
        DbContextOptions<SmartObDbContext> options,
        ITenantContext tenantContext,
        ICurrentUser currentUser,
        IModuleAssemblies moduleAssemblies,
        IEncryptionService? encryption = null,
        IHttpContextAccessor? httpContextAccessor = null)
        : base(options)
    {
        _tenantContext = tenantContext;
        _currentUser = currentUser;
        _moduleAssemblies = moduleAssemblies;
        _encryption = encryption;
        _httpContextAccessor = httpContextAccessor;
    }

    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<CatalogMatchCacheEntry> CatalogMatchCacheEntries => Set<CatalogMatchCacheEntry>();

    public Guid? CurrentTenantId => _tenantContext.TenantId;
    public bool IgnoreTenantFilter => _tenantContext.IgnoreTenantFilter;

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        ConfigureInfrastructureEntities(builder);

        foreach (var assembly in _moduleAssemblies.Assemblies)
        {
            builder.ApplyConfigurationsFromAssembly(assembly);
        }

        ApplyGlobalQueryFilters(builder);
        ApplyEncryptionConverters(builder);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyChangeTrackingRules();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplyChangeTrackingRules();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ApplyChangeTrackingRules()
    {
        var now = DateTimeOffset.UtcNow;
        var actor = _currentUser.UserId;
        var tenantId = _tenantContext.TenantId;
        var correlationId = _httpContextAccessor?.HttpContext?.TraceIdentifier;
        var ipAddress = _httpContextAccessor?.HttpContext?.Connection.RemoteIpAddress?.ToString();

        var auditEntries = new List<AuditLog>();

        foreach (var entry in ChangeTracker.Entries().ToList())
        {
            if (entry.State == EntityState.Added)
            {
                if (entry.Entity is BaseEntity baseEntity && baseEntity.Id == Guid.Empty)
                {
                    baseEntity.Id = Guid.NewGuid();
                }

                if (entry.Entity is ITenantEntity tenantEntity && tenantEntity.TenantId == Guid.Empty && tenantId.HasValue)
                {
                    tenantEntity.TenantId = tenantId.Value;
                }

                if (entry.Entity is AuditableEntity auditable)
                {
                    if (auditable.CreatedAt == default)
                    {
                        auditable.CreatedAt = now;
                    }

                    auditable.CreatedBy ??= actor;
                }
            }
            else if (entry.State == EntityState.Modified)
            {
                if (entry.Entity is AuditableEntity auditable)
                {
                    auditable.UpdatedAt = now;
                    auditable.UpdatedBy = actor;
                }
            }
            else if (entry.State == EntityState.Deleted && entry.Entity is ISoftDeletable soft)
            {
                entry.State = EntityState.Modified;
                soft.IsDeleted = true;
                soft.DeletedAt = now;
                if (entry.Entity is AuditableEntity auditable)
                {
                    auditable.UpdatedAt = now;
                    auditable.UpdatedBy = actor;
                }
            }

            var audit = AuditEntryFactory.FromEntityEntry(entry, tenantId, actor, correlationId, ipAddress);
            if (audit is not null)
            {
                auditEntries.Add(audit);
            }
        }

        if (auditEntries.Count > 0)
        {
            AuditLogs.AddRange(auditEntries);
        }
    }

    private void ConfigureInfrastructureEntities(ModelBuilder builder)
    {
        builder.Entity<ApplicationUser>(e =>
        {
            e.Property(u => u.FullName).HasMaxLength(200);
            e.HasIndex(u => u.TenantId);
        });

        builder.Entity<RefreshToken>(e =>
        {
            e.ToTable("refresh_tokens");
            e.HasKey(r => r.Id);
            e.Property(r => r.TokenHash).HasMaxLength(128).IsRequired();
            e.Property(r => r.ReplacedByHash).HasMaxLength(128);
            e.HasIndex(r => r.TokenHash).IsUnique();
            e.HasIndex(r => new { r.UserId, r.ExpiresAt });
        });

        builder.Entity<AuditLog>(e =>
        {
            e.ToTable("audit_logs");
            e.HasKey(a => a.Id);
            e.Property(a => a.Action).HasMaxLength(128).IsRequired();
            e.Property(a => a.EntityType).HasMaxLength(128).IsRequired();
            e.Property(a => a.EntityId).HasMaxLength(128).IsRequired();
            e.Property(a => a.ActorUserId).HasMaxLength(128);
            e.Property(a => a.CorrelationId).HasMaxLength(128);
            e.Property(a => a.IpAddress).HasMaxLength(64);
            e.Property(a => a.ChangedFields).HasMaxLength(2000);
            e.Property(a => a.Details).HasMaxLength(2000);
            e.HasIndex(a => a.OccurredAt);
            e.HasIndex(a => new { a.TenantId, a.OccurredAt });
            e.HasIndex(a => new { a.TenantId, a.EntityType, a.EntityId });
            e.HasQueryFilter(a => IgnoreTenantFilter || (CurrentTenantId != null && a.TenantId == CurrentTenantId));
        });

        builder.Entity<OutboxMessage>(e =>
        {
            e.ToTable("outbox_messages");
            e.HasKey(o => o.Id);
            e.Property(o => o.EventType).HasMaxLength(200).IsRequired();
            e.Property(o => o.PayloadJson).IsRequired();
            e.Property(o => o.LastError).HasMaxLength(2000);
            e.HasIndex(o => new { o.ProcessedAt, o.OccurredAt });
            e.HasIndex(o => new { o.TenantId, o.OccurredAt });
            e.HasQueryFilter(o => IgnoreTenantFilter || (CurrentTenantId != null && o.TenantId == CurrentTenantId));
        });

        builder.Entity<CatalogMatchCacheEntry>(e =>
        {
            e.ToTable("catalog_match_cache");
            e.HasKey(c => c.Id);
            e.Property(c => c.CacheKey).HasMaxLength(128).IsRequired();
            e.Property(c => c.CountryCode).HasMaxLength(8).IsRequired();
            e.Property(c => c.NormalizedItemText).HasMaxLength(300).IsRequired();
            e.Property(c => c.SecondaryStrategy).HasMaxLength(32).IsRequired();
            e.Property(c => c.MatchesJson).IsRequired();
            e.HasIndex(c => new { c.TenantId, c.CacheKey }).IsUnique();
            e.HasIndex(c => new { c.TenantId, c.ExpiresAt });
        });
    }

    private void ApplyGlobalQueryFilters(ModelBuilder builder)
    {
        foreach (var entityType in builder.Model.GetEntityTypes())
        {
            if (entityType.BaseType is not null || entityType.IsOwned())
            {
                continue;
            }

            var clrType = entityType.ClrType;
            var isSoftDeletable = typeof(ISoftDeletable).IsAssignableFrom(clrType);
            var isTenantEntity = typeof(ITenantEntity).IsAssignableFrom(clrType);
            if (!isSoftDeletable && !isTenantEntity)
            {
                continue;
            }

            var param = Expression.Parameter(clrType, "e");
            Expression? body = null;

            if (isSoftDeletable)
            {
                var notDeleted = Expression.Not(Expression.Property(param, nameof(ISoftDeletable.IsDeleted)));
                body = Combine(body, notDeleted);
            }

            if (isTenantEntity)
            {
                var tenantProp = Expression.Property(param, nameof(ITenantEntity.TenantId));
                var currentTenant = Expression.Property(Expression.Constant(this), nameof(CurrentTenantId));
                var matches = Expression.Equal(Expression.Convert(tenantProp, typeof(Guid?)), currentTenant);
                var ignore = Expression.Property(Expression.Constant(this), nameof(IgnoreTenantFilter));
                body = Combine(body, Expression.OrElse(ignore, matches));
            }

            if (body is not null)
            {
                builder.Entity(clrType).HasQueryFilter(Expression.Lambda(body, param));
            }
        }
    }

    private void ApplyEncryptionConverters(ModelBuilder builder)
    {
        if (_encryption is null)
        {
            return;
        }

        var converter = new ValueConverter<string?, string?>(
            v => v == null ? null : _encryption.Encrypt(v),
            v => v == null ? null : _encryption.Decrypt(v));

        foreach (var entityType in builder.Model.GetEntityTypes())
        {
            foreach (var prop in entityType.GetProperties())
            {
                if (prop.PropertyInfo?.GetCustomAttribute<EncryptedAttribute>() is not null
                    && prop.ClrType == typeof(string))
                {
                    prop.SetValueConverter(converter);
                }
            }
        }
    }

    private static Expression Combine(Expression? left, Expression right) =>
        left is null ? right : Expression.AndAlso(left, right);
}
