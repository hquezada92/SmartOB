using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Options;
using SmartOB.Api.Security;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Infrastructure.Security;
using SmartOB.Infrastructure.Tenancy;

namespace SmartOB.Api.Composition;

public sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<SmartObDbContext>
{
    public SmartObDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable("ConnectionStrings__SmartOB")
            ?? "Host=localhost;Port=5432;Database=smartob;Username=smartob;Password=smartob_local_pwd";

        var options = new DbContextOptionsBuilder<SmartObDbContext>()
            .UseNpgsql(connectionString, npgsql =>
                npgsql.MigrationsAssembly(typeof(SmartObDbContext).Assembly.FullName))
            .Options;

        var encryption = new EncryptionService(Options.Create(new SecurityOptions
        {
            FieldEncryptionKey = StartupSecurityValidator.KnownDevFieldEncryptionKey,
        }));

        return new SmartObDbContext(
            options,
            new SystemTenantContext(null, ignoreTenantFilter: true),
            new SystemCurrentUser("ef-design-time"),
            new ModuleAssemblies(),
            encryption);
    }
}
