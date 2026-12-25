using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.AiProviders.Domain;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Common.Results;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Integrations;

using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.AiProviders.Application;

public sealed record AiProviderResponse(
    Guid Id,
    Guid TenantId,
    string Name,
    string ProviderKind,
    string? BaseUrl,
    string ModelName,
    string ApiKeyHint,
    int MaxParallelStores,
    int CatalogCacheTtlHours,
    bool IsActive,
    string Status,
    decimal? RemainingCredits,
    string? CreditsCurrency,
    DateTimeOffset? LastCheckedAt,
    string? LastStatusMessage,
    DateTimeOffset CreatedAt);

public static class AiProviderMappings
{
    public static AiProviderResponse ToResponse(this AiProviderConfig p) =>
        new(
            p.Id,
            p.TenantId,
            p.Name,
            p.ProviderKind.ToString(),
            p.BaseUrl,
            p.ModelName,
            p.ApiKeyHint,
            p.MaxParallelStores,
            p.CatalogCacheTtlHours,
            p.IsActive,
            p.Status,
            p.RemainingCredits,
            p.CreditsCurrency,
            p.LastCheckedAt,
            p.LastStatusMessage,
            p.CreatedAt);
}

public sealed record ListAiProvidersQuery : PagedQuery, IRequest<Result<PagedResult<AiProviderResponse>>>;

internal sealed class ListAiProvidersHandler : IRequestHandler<ListAiProvidersQuery, Result<PagedResult<AiProviderResponse>>>
{
    private readonly SmartObDbContext _db;

    public ListAiProvidersHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<PagedResult<AiProviderResponse>>> Handle(ListAiProvidersQuery request, CancellationToken cancellationToken)
    {
        var baseQuery = _db.Set<AiProviderConfig>()
            .AsNoTracking()
            .OrderByDescending(p => p.IsActive)
            .ThenBy(p => p.Name);

        var total = await baseQuery.CountAsync(cancellationToken);
        var items = await baseQuery
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        return Result.Success(new PagedResult<AiProviderResponse>(
            items.Select(p => p.ToResponse()).ToArray(),
            request.Page,
            request.PageSize,
            total));
    }
}

public sealed record GetAiProviderQuery(Guid Id) : IRequest<Result<AiProviderResponse>>;

internal sealed class GetAiProviderHandler : IRequestHandler<GetAiProviderQuery, Result<AiProviderResponse>>
{
    private readonly SmartObDbContext _db;

    public GetAiProviderHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<AiProviderResponse>> Handle(GetAiProviderQuery request, CancellationToken cancellationToken)
    {
        var provider = await _db.Set<AiProviderConfig>()
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);

        return provider is null
            ? Result.Failure<AiProviderResponse>("not_found", "AI provider configuration not found.")
            : Result.Success(provider.ToResponse());
    }
}

public sealed record CreateAiProviderCommand(
    string Name,
    AiProviderKind ProviderKind,
    string? BaseUrl,
    string ModelName,
    string ApiKey,
    bool SetActive,
    int? MaxParallelStores = null,
    int? CatalogCacheTtlHours = null) : IRequest<Result<AiProviderResponse>>;

internal sealed class CreateAiProviderValidator : AbstractValidator<CreateAiProviderCommand>
{
    public CreateAiProviderValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.ProviderKind).IsInEnum();
        RuleFor(x => x.ModelName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.ApiKey).NotEmpty().MaximumLength(512);
        RuleFor(x => x.MaxParallelStores)
            .InclusiveBetween(1, 5)
            .When(x => x.MaxParallelStores.HasValue)
            .WithMessage("MaxParallelStores must be between 1 and 5.");
        RuleFor(x => x.CatalogCacheTtlHours)
            .InclusiveBetween(0, 168)
            .When(x => x.CatalogCacheTtlHours.HasValue)
            .WithMessage("CatalogCacheTtlHours must be between 0 (disabled) and 168 (7 days).");
        RuleFor(x => x.BaseUrl)
            .MaximumLength(500)
            .Must(url => string.IsNullOrWhiteSpace(url) || (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)))
            .WithMessage("BaseUrl must be a valid HTTP or HTTPS URL.");
    }
}

internal sealed class CreateAiProviderHandler : IRequestHandler<CreateAiProviderCommand, Result<AiProviderResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly ICurrentUser _currentUser;

    public CreateAiProviderHandler(SmartObDbContext db, ITenantContext tenantContext, ICurrentUser currentUser)
    {
        _db = db;
        _tenantContext = tenantContext;
        _currentUser = currentUser;
    }

    public async Task<Result<AiProviderResponse>> Handle(CreateAiProviderCommand request, CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId is null)
        {
            return Result.Failure<AiProviderResponse>("forbidden", "Tenant context is required to manage AI providers.");
        }

        var existingActive = await _db.Set<AiProviderConfig>().Where(p => p.IsActive).ToListAsync(cancellationToken);
        var shouldBeActive = request.SetActive || existingActive.Count == 0;
        if (shouldBeActive)
        {
            foreach (var other in existingActive)
            {
                other.IsActive = false;
            }
        }

        var isAppAdmin = _currentUser.IsInRole(SmartObRoles.AppAdmin);
        var maxParallelStores = isAppAdmin && request.MaxParallelStores.HasValue
            ? Math.Clamp(request.MaxParallelStores.Value, 1, 5)
            : 2;
        var cacheTtlHours = isAppAdmin && request.CatalogCacheTtlHours.HasValue
            ? Math.Clamp(request.CatalogCacheTtlHours.Value, 0, 168)
            : 48;

        var entity = new AiProviderConfig
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            Name = request.Name.Trim(),
            ProviderKind = request.ProviderKind,
            BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? null : request.BaseUrl.Trim(),
            ModelName = request.ModelName.Trim(),
            ApiKey = request.ApiKey.Trim(),
            ApiKeyHint = AiProviderConfig.MaskKey(request.ApiKey),
            MaxParallelStores = maxParallelStores,
            CatalogCacheTtlHours = cacheTtlHours,
            IsActive = shouldBeActive,
            Status = request.ProviderKind == AiProviderKind.Simulated ? "Healthy" : "Unknown",
        };

        _db.Set<AiProviderConfig>().Add(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(entity.ToResponse());
    }
}

public sealed record UpdateAiProviderCommand(
    Guid Id,
    string Name,
    AiProviderKind ProviderKind,
    string? BaseUrl,
    string ModelName,
    string? ApiKey,
    int? MaxParallelStores = null,
    int? CatalogCacheTtlHours = null) : IRequest<Result<AiProviderResponse>>;

internal sealed class UpdateAiProviderValidator : AbstractValidator<UpdateAiProviderCommand>
{
    public UpdateAiProviderValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.ProviderKind).IsInEnum();
        RuleFor(x => x.ModelName).NotEmpty().MaximumLength(150);
        RuleFor(x => x.ApiKey).MaximumLength(512).When(x => !string.IsNullOrWhiteSpace(x.ApiKey));
        RuleFor(x => x.MaxParallelStores)
            .InclusiveBetween(1, 5)
            .When(x => x.MaxParallelStores.HasValue)
            .WithMessage("MaxParallelStores must be between 1 and 5.");
        RuleFor(x => x.CatalogCacheTtlHours)
            .InclusiveBetween(0, 168)
            .When(x => x.CatalogCacheTtlHours.HasValue)
            .WithMessage("CatalogCacheTtlHours must be between 0 (disabled) and 168 (7 days).");
        RuleFor(x => x.BaseUrl)
            .MaximumLength(500)
            .Must(url => string.IsNullOrWhiteSpace(url) || (Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)))
            .WithMessage("BaseUrl must be a valid HTTP or HTTPS URL.");
    }
}

internal sealed class UpdateAiProviderHandler : IRequestHandler<UpdateAiProviderCommand, Result<AiProviderResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly ICurrentUser _currentUser;

    public UpdateAiProviderHandler(SmartObDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<AiProviderResponse>> Handle(UpdateAiProviderCommand request, CancellationToken cancellationToken)
    {
        var entity = await _db.Set<AiProviderConfig>().FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);
        if (entity is null)
        {
            return Result.Failure<AiProviderResponse>("not_found", "AI provider configuration not found.");
        }

        entity.Name = request.Name.Trim();
        entity.ProviderKind = request.ProviderKind;
        entity.BaseUrl = string.IsNullOrWhiteSpace(request.BaseUrl) ? null : request.BaseUrl.Trim();
        entity.ModelName = request.ModelName.Trim();

        if (!string.IsNullOrWhiteSpace(request.ApiKey))
        {
            entity.ApiKey = request.ApiKey.Trim();
            entity.ApiKeyHint = AiProviderConfig.MaskKey(request.ApiKey);
        }

        // Only AppAdmin can tune per-provider parallel store fan-out and catalog cache TTL (governs API cost per tenant)
        if (_currentUser.IsInRole(SmartObRoles.AppAdmin))
        {
            if (request.MaxParallelStores.HasValue)
            {
                entity.MaxParallelStores = Math.Clamp(request.MaxParallelStores.Value, 1, 5);
            }

            if (request.CatalogCacheTtlHours.HasValue)
            {
                entity.CatalogCacheTtlHours = Math.Clamp(request.CatalogCacheTtlHours.Value, 0, 168);
            }
        }

        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(entity.ToResponse());
    }
}

public sealed record UpdateAiProviderSearchSettingsCommand(
    Guid Id,
    int MaxParallelStores,
    int? CatalogCacheTtlHours = null) : IRequest<Result<AiProviderResponse>>;

internal sealed class UpdateAiProviderSearchSettingsValidator : AbstractValidator<UpdateAiProviderSearchSettingsCommand>
{
    public UpdateAiProviderSearchSettingsValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.MaxParallelStores)
            .InclusiveBetween(1, 5)
            .WithMessage("MaxParallelStores must be between 1 and 5.");
        RuleFor(x => x.CatalogCacheTtlHours)
            .InclusiveBetween(0, 168)
            .When(x => x.CatalogCacheTtlHours.HasValue)
            .WithMessage("CatalogCacheTtlHours must be between 0 (disabled) and 168 (7 days).");
    }
}

internal sealed class UpdateAiProviderSearchSettingsHandler : IRequestHandler<UpdateAiProviderSearchSettingsCommand, Result<AiProviderResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly IAuditLogger _audit;

    public UpdateAiProviderSearchSettingsHandler(SmartObDbContext db, IAuditLogger audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<Result<AiProviderResponse>> Handle(UpdateAiProviderSearchSettingsCommand request, CancellationToken cancellationToken)
    {
        var entity = await _db.Set<AiProviderConfig>().FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);
        if (entity is null)
        {
            return Result.Failure<AiProviderResponse>("not_found", "AI provider configuration not found.");
        }

        var prevParallel = entity.MaxParallelStores;
        var prevCacheTtl = entity.CatalogCacheTtlHours;
        entity.MaxParallelStores = Math.Clamp(request.MaxParallelStores, 1, 5);
        if (request.CatalogCacheTtlHours.HasValue)
        {
            entity.CatalogCacheTtlHours = Math.Clamp(request.CatalogCacheTtlHours.Value, 0, 168);
        }

        await _db.SaveChangesAsync(cancellationToken);

        await _audit.LogAsync(
            new AuditEvent(
                "AiProvider.SearchSettingsUpdated",
                nameof(AiProviderConfig),
                entity.Id.ToString(),
                entity.TenantId,
                $"maxParallelStores={prevParallel}->{entity.MaxParallelStores};catalogCacheTtlHours={prevCacheTtl}->{entity.CatalogCacheTtlHours}"),
            cancellationToken);

        return Result.Success(entity.ToResponse());
    }
}

public sealed record ActivateAiProviderCommand(Guid Id) : IRequest<Result<AiProviderResponse>>;

internal sealed class ActivateAiProviderHandler : IRequestHandler<ActivateAiProviderCommand, Result<AiProviderResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly IAuditLogger _audit;

    public ActivateAiProviderHandler(SmartObDbContext db, IAuditLogger audit)
    {
        _db = db;
        _audit = audit;
    }

    public async Task<Result<AiProviderResponse>> Handle(ActivateAiProviderCommand request, CancellationToken cancellationToken)
    {
        var all = await _db.Set<AiProviderConfig>().ToListAsync(cancellationToken);
        var target = all.FirstOrDefault(p => p.Id == request.Id);
        if (target is null)
        {
            return Result.Failure<AiProviderResponse>("not_found", "AI provider configuration not found.");
        }

        foreach (var item in all)
        {
            item.IsActive = item.Id == target.Id;
        }

        await _db.SaveChangesAsync(cancellationToken);
        await _audit.LogAsync(
            new AuditEvent("AiProvider.Activated", nameof(AiProviderConfig), target.Id.ToString(), target.TenantId, $"kind={target.ProviderKind}"),
            cancellationToken);

        return Result.Success(target.ToResponse());
    }
}

public sealed record CheckAiProviderStatusCommand(Guid Id) : IRequest<Result<AiProviderResponse>>;

internal sealed class CheckAiProviderStatusHandler : IRequestHandler<CheckAiProviderStatusCommand, Result<AiProviderResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly IAiProviderHealthClient _healthClient;

    public CheckAiProviderStatusHandler(SmartObDbContext db, IAiProviderHealthClient healthClient)
    {
        _db = db;
        _healthClient = healthClient;
    }

    public async Task<Result<AiProviderResponse>> Handle(CheckAiProviderStatusCommand request, CancellationToken cancellationToken)
    {
        var entity = await _db.Set<AiProviderConfig>().FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);
        if (entity is null)
        {
            return Result.Failure<AiProviderResponse>("not_found", "AI provider configuration not found.");
        }

        var snapshot = new ActiveAiProviderSnapshot(
            entity.Id, entity.Name, entity.ProviderKind, entity.BaseUrl, entity.ModelName, entity.ApiKey);

        var health = await _healthClient.CheckHealthAsync(snapshot, cancellationToken);
        entity.Status = health.Status;
        entity.RemainingCredits = health.RemainingCredits;
        entity.CreditsCurrency = health.CreditsCurrency;
        entity.LastStatusMessage = health.Message;
        entity.LastCheckedAt = DateTimeOffset.UtcNow;

        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(entity.ToResponse());
    }
}

public sealed record ListAiProviderModelsQuery(Guid Id) : IRequest<Result<IReadOnlyList<string>>>;

internal sealed class ListAiProviderModelsHandler : IRequestHandler<ListAiProviderModelsQuery, Result<IReadOnlyList<string>>>
{
    private readonly SmartObDbContext _db;
    private readonly IAiProviderHealthClient _healthClient;

    public ListAiProviderModelsHandler(SmartObDbContext db, IAiProviderHealthClient healthClient)
    {
        _db = db;
        _healthClient = healthClient;
    }

    public async Task<Result<IReadOnlyList<string>>> Handle(ListAiProviderModelsQuery request, CancellationToken cancellationToken)
    {
        var entity = await _db.Set<AiProviderConfig>().AsNoTracking().FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);
        if (entity is null)
        {
            return Result.Failure<IReadOnlyList<string>>("not_found", "AI provider configuration not found.");
        }

        var snapshot = new ActiveAiProviderSnapshot(
            entity.Id, entity.Name, entity.ProviderKind, entity.BaseUrl, entity.ModelName, entity.ApiKey);

        var models = await _healthClient.ListModelsAsync(snapshot, cancellationToken);
        return Result.Success(models);
    }
}

public sealed record DeleteAiProviderCommand(Guid Id) : IRequest<Result>;

internal sealed class DeleteAiProviderHandler : IRequestHandler<DeleteAiProviderCommand, Result>
{
    private readonly SmartObDbContext _db;

    public DeleteAiProviderHandler(SmartObDbContext db) => _db = db;

    public async Task<Result> Handle(DeleteAiProviderCommand request, CancellationToken cancellationToken)
    {
        var entity = await _db.Set<AiProviderConfig>().FirstOrDefaultAsync(p => p.Id == request.Id, cancellationToken);
        if (entity is null)
        {
            return Result.Failure("not_found", "AI provider configuration not found.");
        }

        entity.IsActive = false;
        _db.Set<AiProviderConfig>().Remove(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
