using System.Reflection;

namespace SmartOB.SharedKernel.Abstractions;

public interface IModuleAssemblies
{
    IReadOnlyList<Assembly> Assemblies { get; }
}

public interface ITenantContext
{
    Guid? TenantId { get; }
    bool IgnoreTenantFilter { get; }
}

public interface ICurrentUser
{
    string? UserId { get; }
    string? Email { get; }
    bool IsAuthenticated { get; }
    IReadOnlyList<string> Roles { get; }
    bool IsInRole(string role);
}

public sealed record AuditEvent(
    string Action,
    string EntityType,
    string EntityId,
    Guid? TenantId = null,
    string? Details = null);

public interface IAuditLogger
{
    Task LogAsync(AuditEvent auditEvent, CancellationToken cancellationToken = default);
}

public interface IEncryptionService
{
    string Encrypt(string plaintext);
    string Decrypt(string ciphertext);
    byte[] EncryptBytes(byte[] plaintext);
    byte[] DecryptBytes(byte[] payload);
}

public interface IFileStorage
{
    string BucketName { get; }
    Task EnsureBucketAsync(CancellationToken cancellationToken = default);
    Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default);
    Task<Stream> GetAsync(string key, CancellationToken cancellationToken = default);
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);
}

public sealed record VirusScanResult(bool IsClean, string? ThreatName = null);

public interface IVirusScanner
{
    Task<VirusScanResult> ScanAsync(Stream content, string fileName, CancellationToken cancellationToken = default);
}

public interface IEmailSender
{
    Task SendAsync(string toEmail, string subject, string body, CancellationToken cancellationToken = default);
}

public interface ITenantCache
{
    Task<T> GetOrCreateAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default);

    Task<T> GetOrCreateGlobalAsync<T>(
        string key,
        Func<CancellationToken, Task<T>> factory,
        TimeSpan? ttl = null,
        CancellationToken cancellationToken = default);

    void RemoveGlobal(string key);
}

public interface IDomainEventPublisher
{
    Task PublishAsync<TEvent>(string eventType, TEvent payload, Guid? tenantId = null, CancellationToken cancellationToken = default);
}
