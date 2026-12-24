using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Infrastructure.Tenancy;
using SmartOB.SharedKernel.Abstractions;

namespace SmartOB.Infrastructure.Audit;

public sealed class AuditRetentionOptions
{
    public const string SectionName = "AuditRetention";

    public int AuditLogRetentionDays { get; set; } = 2555;
    public bool EnableAutomaticPruning { get; set; }
    public int BatchSize { get; set; } = 500;
    public int IntervalHours { get; set; } = 24;
}

public sealed class AuditRetentionWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IOptions<AuditRetentionOptions> _options;
    private readonly ILogger<AuditRetentionWorker> _logger;

    public AuditRetentionWorker(
        IServiceScopeFactory scopeFactory,
        IOptions<AuditRetentionOptions> options,
        ILogger<AuditRetentionWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Value.EnableAutomaticPruning)
        {
            _logger.LogInformation("AuditRetentionWorker automatic pruning is disabled (opt-in).");
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromHours(Math.Max(1, _options.Value.IntervalHours)));
        while (!stoppingToken.IsCancellationRequested && await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await PruneOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "AuditRetentionWorker pruning cycle failed.");
            }
        }
    }

    public async Task<int> PruneOnceAsync(CancellationToken cancellationToken)
    {
        var opts = _options.Value;
        var cutoff = DateTimeOffset.UtcNow.AddDays(-Math.Max(1, opts.AuditLogRetentionDays));
        var batchSize = Math.Clamp(opts.BatchSize, 50, 5000);

        await using var scope = _scopeFactory.CreateAsyncScope();
        var dbFactory = scope.ServiceProvider.GetRequiredService<ISystemDbContextFactory>();
        await using var db = dbFactory.CreateSystemBypassContext(actorId: "audit-retention");

        var totalDeleted = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var ids = await db.AuditLogs
                .IgnoreQueryFilters()
                .Where(a => a.OccurredAt < cutoff)
                .OrderBy(a => a.OccurredAt)
                .Select(a => a.Id)
                .Take(batchSize)
                .ToListAsync(cancellationToken);

            if (ids.Count == 0)
            {
                break;
            }

            var deleted = await db.AuditLogs
                .IgnoreQueryFilters()
                .Where(a => ids.Contains(a.Id))
                .ExecuteDeleteAsync(cancellationToken);

            totalDeleted += deleted;
            if (deleted < batchSize)
            {
                break;
            }
        }

        if (totalDeleted > 0)
        {
            _logger.LogInformation("AuditRetentionWorker pruned {Count} audit rows older than {Cutoff:O}", totalDeleted, cutoff);
        }

        return totalDeleted;
    }
}
