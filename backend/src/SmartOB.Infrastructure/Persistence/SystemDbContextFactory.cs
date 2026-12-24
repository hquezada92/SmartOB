using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using SmartOB.Infrastructure.Tenancy;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Infrastructure.Persistence;

public interface ISystemDbContextFactory
{
    SmartObDbContext CreateSystemBypassContext(
        Guid? tenantId = null,
        string actorId = "system",
        ICurrentUser? currentUser = null,
        IHttpContextAccessor? httpContextAccessor = null);
}

public sealed class SystemDbContextFactory : ISystemDbContextFactory
{
    private readonly string _connectionString;
    private readonly IModuleAssemblies _moduleAssemblies;
    private readonly IEncryptionService _encryption;

    public SystemDbContextFactory(
        IConfiguration configuration,
        IModuleAssemblies moduleAssemblies,
        IEncryptionService encryption)
    {
        _connectionString = configuration.GetConnectionString("SmartOB")
            ?? throw new InvalidOperationException("ConnectionStrings:SmartOB is required.");
        _moduleAssemblies = moduleAssemblies;
        _encryption = encryption;
    }

    public SmartObDbContext CreateSystemBypassContext(
        Guid? tenantId = null,
        string actorId = "system",
        ICurrentUser? currentUser = null,
        IHttpContextAccessor? httpContextAccessor = null)
    {
        var systemTenant = new SystemTenantContext(tenantId, ignoreTenantFilter: true);
        var options = new DbContextOptionsBuilder<SmartObDbContext>()
            .UseNpgsql(_connectionString)
            .AddInterceptors(new TenantConnectionInterceptor(systemTenant))
            .Options;

        return new SmartObDbContext(
            options,
            systemTenant,
            currentUser ?? new SystemCurrentUser(actorId),
            _moduleAssemblies,
            _encryption,
            httpContextAccessor);
    }
}
