using System.Text;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.IdentityModel.Tokens;
using Scalar.AspNetCore;
using SmartOB.Api.Composition;
using SmartOB.Api.Diagnostics;
using SmartOB.Api.Endpoints;
using SmartOB.Api.Security;
using SmartOB.Api.Seeding;
using SmartOB.Infrastructure.Identity;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.AiProviders;
using SmartOB.Modules.AiProviders.Infrastructure;
using SmartOB.Modules.Identity;
using SmartOB.Modules.Orders;
using SmartOB.Modules.Stores;
using SmartOB.Modules.Stores.Infrastructure;
using SmartOB.Modules.Tenancy;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;

var builder = WebApplication.CreateBuilder(args);

// Fail-closed startup validation before building host
StartupSecurityValidator.Validate(builder.Configuration, builder.Environment.IsDevelopment());

builder.AddSmartObObservability();

var moduleAssemblies = new ModuleAssemblies();
builder.Services.AddSingleton<IModuleAssemblies>(moduleAssemblies);

builder.Services.AddSmartObInfrastructure(builder.Configuration);
builder.Services.AddSmartObCqrs(moduleAssemblies.Assemblies);

// Cross-module narrow read contracts (zero cross-module project references)
builder.Services.AddScoped<IActiveAiProviderReader, ActiveAiProviderReader>();
builder.Services.AddScoped<IStoreCatalogReader, StoreCatalogReader>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter());
});

// JWT Bearer authentication
var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>() ?? new JwtOptions();
builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidateAudience = true,
            ValidAudience = jwtOptions.Audience,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.Key)),
            ClockSkew = TimeSpan.FromSeconds(30),
        };
    });

// RBAC named policies
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(SmartObPolicies.AppAdminOnly, p => p.RequireRole(SmartObRoles.AppAdmin))
    .AddPolicy(SmartObPolicies.TenantAdminOrAbove, p => p.RequireRole(SmartObRoles.AppAdmin, SmartObRoles.TenantAdmin))
    .AddPolicy(SmartObPolicies.ApproverOrAbove, p => p.RequireRole(SmartObRoles.AppAdmin, SmartObRoles.TenantAdmin, SmartObRoles.Approver))
    .AddPolicy(SmartObPolicies.TechnicianOrAbove, p => p.RequireRole(SmartObRoles.AppAdmin, SmartObRoles.TenantAdmin, SmartObRoles.Approver, SmartObRoles.Technician))
    .AddPolicy(SmartObPolicies.AnyAuthenticated, p => p.RequireAuthenticatedUser());

// Per-client-IP rate limiting (stricter partition on /api/v1/auth/*)
var authPermitLimit = builder.Configuration.GetValue("RateLimiting:AuthPermitsPerMinute", 20);
var apiPermitLimit = builder.Configuration.GetValue("RateLimiting:ApiPermitsPerMinute", 100);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var isAuth = context.Request.Path.StartsWithSegments("/api/v1/auth", StringComparison.OrdinalIgnoreCase);

        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: isAuth ? $"auth:{ip}" : $"api:{ip}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = isAuth ? authPermitLimit : apiPermitLimit,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0,
            });
    });
});

// Strict CORS origin allow-list
var allowedOrigins = builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? Array.Empty<string>();
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .WithExposedHeaders(CorrelationIdMiddleware.HeaderName);
        }
    });
});

builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();

builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"]);

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
});

var app = builder.Build();

// Strict middleware ordering (see docs/observability.md)
app.UseForwardedHeaders();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseExceptionHandler();

if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

app.UseMiddleware<SecurityHeadersMiddleware>();
app.UseRateLimiter();
app.UseCors();

app.UseAuthentication();
app.UseMiddleware<TenantTelemetryMiddleware>();
app.UseAuthorization();

// Gate OpenAPI + Scalar to Development (or explicit OpenApi:Enabled = true)
var openApiEnabled = app.Environment.IsDevelopment() || app.Configuration.GetValue("OpenApi:Enabled", false);
if (openApiEnabled)
{
    app.MapOpenApi();
    app.MapScalarApiReference("/scalar/v1");
}

// Machine-readable health & readiness probes (anonymous)
app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = HealthCheckResponseWriter.WriteJsonAsync,
}).AllowAnonymous();

app.MapHealthChecks("/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = HealthCheckResponseWriter.WriteJsonAsync,
}).AllowAnonymous();

app.MapGet("/", () => Results.Ok(new { service = "SmartOB API", version = "v1" }))
    .AllowAnonymous()
    .ExcludeFromDescription();

// Module endpoints (/api/v1/*)
app.MapTenancyEndpoints();
app.MapIdentityEndpoints();
app.MapAiProviderEndpoints();
app.MapStoreEndpoints();
app.MapOrderEndpoints();
app.MapAuditLogEndpoints();

// Strictly gate dev data seeding to Development (and opt-out via Seeding:Enabled = false)
if (app.Environment.IsDevelopment() && app.Configuration.GetValue("Seeding:Enabled", true))
{
    await DevDataSeeder.SeedAsync(app.Services);
}

app.Run();

public partial class Program;
