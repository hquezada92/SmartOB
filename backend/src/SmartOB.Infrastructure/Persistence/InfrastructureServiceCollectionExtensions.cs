using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SmartOB.Infrastructure.Audit;
using SmartOB.Infrastructure.Email;
using SmartOB.Infrastructure.Identity;
using SmartOB.Infrastructure.Integrations;
using SmartOB.Infrastructure.Outbox;
using SmartOB.Infrastructure.Security;
using SmartOB.Infrastructure.Storage;
using SmartOB.Infrastructure.Tenancy;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Infrastructure.Persistence;

public static class InfrastructureServiceCollectionExtensions
{
    public static IServiceCollection AddSmartObInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.AddHttpContextAccessor();
        services.AddMemoryCache();

        services.Configure<JwtOptions>(configuration.GetSection(JwtOptions.SectionName));
        services.Configure<SecurityOptions>(configuration.GetSection(SecurityOptions.SectionName));
        services.Configure<FileStorageOptions>(configuration.GetSection(FileStorageOptions.SectionName));
        services.Configure<EmailOptions>(configuration.GetSection(EmailOptions.SectionName));
        services.Configure<AuditRetentionOptions>(configuration.GetSection(AuditRetentionOptions.SectionName));
        services.Configure<AiIntegrationOptions>(configuration.GetSection(AiIntegrationOptions.SectionName));

        // Singleton tenant/user contexts backed by AsyncLocal IHttpContextAccessor
        services.AddSingleton<ITenantContext, HttpContextTenantContext>();
        services.AddSingleton<ICurrentUser, HttpContextCurrentUser>();
        services.AddSingleton<TenantConnectionInterceptor>();
        services.AddSingleton<IEncryptionService, EncryptionService>();
        services.AddSingleton<ITenantCache, MemoryTenantCache>();
        services.AddSingleton<IFileStorage, S3FileStorage>();
        services.AddSingleton<IVirusScanner, NoOpVirusScanner>();
        services.AddSingleton<IEmailSender, SmtpEmailSender>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();

        var connectionString = configuration.GetConnectionString("SmartOB")
            ?? throw new InvalidOperationException("ConnectionStrings:SmartOB is required.");

        services.AddDbContext<SmartObDbContext>((sp, options) =>
        {
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsAssembly(typeof(SmartObDbContext).Assembly.FullName);
            });
            options.AddInterceptors(sp.GetRequiredService<TenantConnectionInterceptor>());
        });

        services.AddIdentityCore<ApplicationUser>(options =>
            {
                options.User.RequireUniqueEmail = true;
                options.Password.RequiredLength = 8;
                options.Password.RequireDigit = true;
                options.Password.RequireLowercase = true;
                options.Password.RequireUppercase = true;
                options.Password.RequireNonAlphanumeric = true;
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            })
            .AddRoles<ApplicationRole>()
            .AddEntityFrameworkStores<SmartObDbContext>()
            .AddDefaultTokenProviders();

        services.AddSingleton<ISystemDbContextFactory, SystemDbContextFactory>();
        services.AddScoped<IAuditLogger, AuditLogger>();
        services.AddScoped<IDomainEventPublisher, OutboxDomainEventPublisher>();

        services.AddHttpClient("AiProviders");
        services.AddHttpClient("StorePurchase");
        services.AddHttpClient("StoreVerifier")
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
            {
                AllowAutoRedirect = false,
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate,
            });
        services.AddScoped<AiProductLookupRouter>();
        services.AddScoped<IAiProductLookupClient>(sp => sp.GetRequiredService<AiProductLookupRouter>());
        services.AddScoped<IAiProviderHealthClient>(sp => sp.GetRequiredService<AiProductLookupRouter>());
        services.AddScoped<ICatalogMatchCache, CatalogMatchCacheService>();
        services.AddScoped<IStorePurchaseClient, StorePurchaseClient>();

        services.AddHostedService<OutboxProcessorWorker>();
        services.AddHostedService<AuditRetentionWorker>();

        return services;
    }
}
