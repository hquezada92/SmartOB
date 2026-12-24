using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Infrastructure.Tenancy;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Infrastructure.Outbox;

public sealed class OutboxMessage
{
    public Guid Id { get; set; }
    public Guid? TenantId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ProcessedAt { get; set; }
    public int RetryCount { get; set; }
    public string? LastError { get; set; }
}

public sealed class OutboxDomainEventPublisher : IDomainEventPublisher
{
    private readonly SmartObDbContext _db;
    private readonly ITenantContext _tenantContext;

    public OutboxDomainEventPublisher(SmartObDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public Task PublishAsync<TEvent>(
        string eventType,
        TEvent payload,
        Guid? tenantId = null,
        CancellationToken cancellationToken = default)
    {
        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId ?? _tenantContext.TenantId,
            EventType = eventType,
            PayloadJson = JsonSerializer.Serialize(payload),
            OccurredAt = DateTimeOffset.UtcNow,
        };

        _db.OutboxMessages.Add(message);
        return Task.CompletedTask;
    }
}

public sealed class OutboxProcessorWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<OutboxProcessorWorker> _logger;

    public OutboxProcessorWorker(IServiceScopeFactory scopeFactory, ILogger<OutboxProcessorWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(15));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var dbFactory = scope.ServiceProvider.GetRequiredService<ISystemDbContextFactory>();
                await using var db = dbFactory.CreateSystemBypassContext(actorId: "outbox-worker");
                var pending = await db.OutboxMessages
                    .IgnoreQueryFilters()
                    .Where(m => m.ProcessedAt == null && m.RetryCount < 5)
                    .OrderBy(m => m.OccurredAt)
                    .Take(50)
                    .ToListAsync(stoppingToken);

                if (pending.Count == 0)
                {
                    continue;
                }

                foreach (var message in pending)
                {
                    _logger.LogInformation(
                        "Processed outbox event {EventType} ({MessageId}) for tenant {TenantId}",
                        message.EventType,
                        message.Id,
                        message.TenantId?.ToString() ?? "platform");
                    message.ProcessedAt = DateTimeOffset.UtcNow;
                }

                await db.SaveChangesAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "OutboxProcessorWorker batch failed.");
            }
        }
    }
}
