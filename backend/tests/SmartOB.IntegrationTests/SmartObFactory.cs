using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;
using SmartOB.Api.Composition;
using SmartOB.Api.Security;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Infrastructure.Security;
using SmartOB.Infrastructure.Tenancy;
using SmartOB.Modules.Identity.Application;
using SmartOB.SharedKernel.Abstractions;
using Testcontainers.PostgreSql;
using Xunit;

namespace SmartOB.IntegrationTests;

[CollectionDefinition(Name)]
public sealed class SmartObCollection : ICollectionFixture<SmartObFactory>
{
    public const string Name = "SmartOB";
}

public sealed class CapturingEmailSender : IEmailSender
{
    public ConcurrentBag<(string To, string Subject, string Body)> Sent { get; } = [];

    public Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default)
    {
        Sent.Add((toEmail, subject, body));
        return Task.CompletedTask;
    }
}

public sealed class InMemoryFileStorage : IFileStorage
{
    public ConcurrentDictionary<string, byte[]> Objects { get; } = new(StringComparer.Ordinal);
    public string BucketName => "smartob-test-bucket";

    public Task EnsureBucketAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        using var ms = new MemoryStream();
        await content.CopyToAsync(ms, cancellationToken);
        Objects[key] = ms.ToArray();
    }

    public Task<Stream> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        if (!Objects.TryGetValue(key, out var bytes))
        {
            throw new FileNotFoundException($"Blob '{key}' not found.");
        }

        return Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        Objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

public sealed class SmartObFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    public const string TestFieldKey = StartupSecurityValidator.KnownDevFieldEncryptionKey;
    public const string TestJwtKey = "integration-test-signing-key-0123456789abcdef";

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder("postgres:16-alpine")
        .WithUsername("smartob")
        .WithPassword("smartob_local_pwd")
        .WithDatabase("smartob")
        .Build();

    public CapturingEmailSender Email { get; } = new();
    public InMemoryFileStorage Storage { get; } = new();

    public string OwnerConnectionString => _db.GetConnectionString();

    public string AppRoleConnectionString
    {
        get
        {
            var csb = new NpgsqlConnectionStringBuilder(_db.GetConnectionString())
            {
                Username = "smartob_app",
                Password = "smartob_app_dev_pwd",
            };
            return csb.ConnectionString;
        }
    }

    public async Task InitializeAsync()
    {
        await _db.StartAsync();

        var options = new DbContextOptionsBuilder<SmartObDbContext>()
            .UseNpgsql(OwnerConnectionString)
            .Options;

        await using var db = new SmartObDbContext(
            options,
            new SystemTenantContext(null, ignoreTenantFilter: true),
            new SystemCurrentUser("integration-migrator"),
            new ModuleAssemblies(),
            new EncryptionService(Options.Create(new SecurityOptions { FieldEncryptionKey = TestFieldKey })));

        // Applies InitialSchema + AddRowLevelSecurity + AddApplicationRoleAndGrants
        await db.Database.MigrateAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        // Boot the real API using least-privilege non-superuser smartob_app role!
        builder.UseSetting("ConnectionStrings:SmartOB", AppRoleConnectionString);
        builder.UseSetting("Jwt:Key", TestJwtKey);
        builder.UseSetting("Security:FieldEncryptionKey", TestFieldKey);
        builder.UseSetting("RateLimiting:AuthPermitsPerMinute", "200");
        builder.UseSetting("RateLimiting:ApiPermitsPerMinute", "500");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IEmailSender>();
            services.AddSingleton<IEmailSender>(Email);
            services.RemoveAll<IFileStorage>();
            services.AddSingleton<IFileStorage>(Storage);
        });
    }

    public async Task<AuthTokenResponse> LoginAsync(HttpClient client, string email, string password)
    {
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password });
        response.EnsureSuccessStatusCode();
        var tokens = await response.Content.ReadFromJsonAsync<AuthTokenResponse>(JsonOptions);
        return tokens ?? throw new InvalidOperationException("Null auth response.");
    }

    public async Task<HttpClient> CreateAuthenticatedClientAsync(string email, string password)
    {
        var client = CreateClient();
        var tokens = await LoginAsync(client, email, password);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tokens.AccessToken);
        return client;
    }

    async Task IAsyncLifetime.DisposeAsync() => await _db.DisposeAsync();
}
