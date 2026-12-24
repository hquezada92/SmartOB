using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Identity;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Infrastructure.Tenancy;
using SmartOB.Modules.AiProviders.Domain;
using SmartOB.Modules.Stores.Domain;
using SmartOB.Modules.Tenancy.Domain;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Api.Seeding;

public static class DevDataSeeder
{
    public const string DevPassword = "SmartOB!Dev123";

    public static async Task SeedAsync(IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var dbFactory = scope.ServiceProvider.GetRequiredService<ISystemDbContextFactory>();
        await using var db = dbFactory.CreateSystemBypassContext(actorId: "dev-seeder");

        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        foreach (var roleName in SmartObRoles.All)
        {
            if (!await roleManager.RoleExistsAsync(roleName))
            {
                await roleManager.CreateAsync(new ApplicationRole(roleName));
            }
        }

        // Seed demo tenant
        var demoTenant = await db.Set<Tenant>().IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Slug == "demo-builders", cancellationToken);
        if (demoTenant is null)
        {
            demoTenant = new Tenant
            {
                Id = Guid.Parse("22222222-2222-2222-2222-222222222201"),
                Name = "Demo Builders El Salvador",
                Slug = "demo-builders",
                DefaultCountryCode = "SV",
                IsActive = true,
            };
            db.Set<Tenant>().Add(demoTenant);
            await db.SaveChangesAsync(cancellationToken);
        }

        // Seed dev users across all 4 roles
        await EnsureUserAsync(userManager, "appadmin@smartob.local", "Platform Admin", null, SmartObRoles.AppAdmin);
        await EnsureUserAsync(userManager, "admin@demo.smartob.local", "Demo Tenant Admin", demoTenant.Id, SmartObRoles.TenantAdmin);
        await EnsureUserAsync(userManager, "approver@demo.smartob.local", "Demo Order Approver", demoTenant.Id, SmartObRoles.Approver);
        await EnsureUserAsync(userManager, "tech@demo.smartob.local", "Demo Field Technician", demoTenant.Id, SmartObRoles.Technician);

        // Seed default Simulated AI provider for Demo tenant
        var hasProvider = await db.Set<AiProviderConfig>()
            .IgnoreQueryFilters()
            .AnyAsync(p => p.TenantId == demoTenant.Id, cancellationToken);
        if (!hasProvider)
        {
            db.Set<AiProviderConfig>().Add(new AiProviderConfig
            {
                Id = Guid.NewGuid(),
                TenantId = demoTenant.Id,
                Name = "Dev Simulator (Local)",
                ProviderKind = AiProviderKind.Simulated,
                ModelName = "smartob-sim-v1",
                ApiKey = "sim-local-dev-key-0001",
                ApiKeyHint = "****0001",
                IsActive = true,
                Status = "Healthy",
                RemainingCredits = 100.00m,
                CreditsCurrency = "USD",
                LastCheckedAt = DateTimeOffset.UtcNow,
                LastStatusMessage = "Ready for local development.",
            });
        }

        // Seed initial El Salvador & US hardware stores for Demo tenant
        var hasStores = await db.Set<StoreConfig>()
            .IgnoreQueryFilters()
            .AnyAsync(s => s.TenantId == demoTenant.Id, cancellationToken);
        if (!hasStores)
        {
            db.Set<StoreConfig>().AddRange(
                new StoreConfig
                {
                    Id = Guid.NewGuid(),
                    TenantId = demoTenant.Id,
                    Name = "Freund",
                    BaseUrl = "https://www.freundferreteria.com",
                    CountryCode = "SV",
                    LookupPriority = 1,
                    IsEnabled = true,
                    AutoPurchaseEnabled = true,
                    AccountUsername = "demo-buyer@freund.local",
                    AccountSecret = "demo-store-secret-sv1",
                    HasCredentials = true,
                    Notes = "Primary hardware store in El Salvador",
                },
                new StoreConfig
                {
                    Id = Guid.NewGuid(),
                    TenantId = demoTenant.Id,
                    Name = "Vidrí",
                    BaseUrl = "https://www.vidri.com.sv",
                    CountryCode = "SV",
                    LookupPriority = 2,
                    IsEnabled = true,
                    AutoPurchaseEnabled = false,
                    HasCredentials = false,
                    Notes = "Secondary hardware store in El Salvador",
                },
                new StoreConfig
                {
                    Id = Guid.NewGuid(),
                    TenantId = demoTenant.Id,
                    Name = "EPA El Salvador",
                    BaseUrl = "https://sv.epaenlinea.com",
                    CountryCode = "SV",
                    LookupPriority = 3,
                    IsEnabled = true,
                    AutoPurchaseEnabled = false,
                    HasCredentials = false,
                    Notes = "Third-priority building store in El Salvador",
                },
                new StoreConfig
                {
                    Id = Guid.NewGuid(),
                    TenantId = demoTenant.Id,
                    Name = "The Home Depot",
                    BaseUrl = "https://www.homedepot.com",
                    CountryCode = "US",
                    LookupPriority = 1,
                    IsEnabled = true,
                    AutoPurchaseEnabled = false,
                    HasCredentials = false,
                    Notes = "Primary US hardware store",
                });
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private static async Task EnsureUserAsync(
        UserManager<ApplicationUser> userManager,
        string email,
        string fullName,
        Guid? tenantId,
        string role)
    {
        var user = await userManager.FindByEmailAsync(email);
        if (user is not null)
        {
            return;
        }

        user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = email,
            Email = email,
            EmailConfirmed = true,
            FullName = fullName,
            TenantId = tenantId,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        var result = await userManager.CreateAsync(user, DevPassword);
        if (result.Succeeded)
        {
            await userManager.AddToRoleAsync(user, role);
        }
    }
}
