using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.Stores.Domain;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Common.Results;
using SmartOB.SharedKernel.Cqrs;

namespace SmartOB.Modules.Stores.Application;

public sealed record CountryResponse(Guid Id, string Code, string Name, string CurrencyCode, bool IsEnabled);

public sealed record StoreResponse(
    Guid Id,
    string Name,
    string BaseUrl,
    string CountryCode,
    int LookupPriority,
    bool IsEnabled,
    bool AutoPurchaseEnabled,
    string? AutoPurchaseEndpointUrl,
    bool HasCredentials,
    string? Notes,
    DateTimeOffset CreatedAt);

public static class StoreMappings
{
    public static StoreResponse ToResponse(this StoreConfig s) =>
        new(
            s.Id,
            s.Name,
            s.BaseUrl,
            s.CountryCode,
            s.LookupPriority,
            s.IsEnabled,
            s.AutoPurchaseEnabled,
            s.AutoPurchaseEndpointUrl,
            s.HasCredentials,
            s.Notes,
            s.CreatedAt);
}

public sealed record ListCountriesQuery : IRequest<Result<IReadOnlyList<CountryResponse>>>;

internal sealed class ListCountriesHandler : IRequestHandler<ListCountriesQuery, Result<IReadOnlyList<CountryResponse>>>
{
    private readonly SmartObDbContext _db;
    private readonly ITenantCache _cache;

    public ListCountriesHandler(SmartObDbContext db, ITenantCache cache)
    {
        _db = db;
        _cache = cache;
    }

    public async Task<Result<IReadOnlyList<CountryResponse>>> Handle(ListCountriesQuery request, CancellationToken cancellationToken)
    {
        var countries = await _cache.GetOrCreateGlobalAsync<IReadOnlyList<CountryResponse>>(
            "countries:list",
            async ct => await _db.Set<Country>()
                .AsNoTracking()
                .Where(c => c.IsEnabled)
                .OrderBy(c => c.Name)
                .Select(c => new CountryResponse(c.Id, c.Code, c.Name, c.CurrencyCode, c.IsEnabled))
                .ToListAsync(ct),
            TimeSpan.FromMinutes(30),
            cancellationToken);

        return Result.Success(countries);
    }
}

public sealed record ListStoresQuery(string? CountryCode = null) : PagedQuery, IRequest<Result<PagedResult<StoreResponse>>>;

internal sealed class ListStoresHandler : IRequestHandler<ListStoresQuery, Result<PagedResult<StoreResponse>>>
{
    private readonly SmartObDbContext _db;

    public ListStoresHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<PagedResult<StoreResponse>>> Handle(ListStoresQuery request, CancellationToken cancellationToken)
    {
        var query = _db.Set<StoreConfig>().AsNoTracking();
        if (!string.IsNullOrWhiteSpace(request.CountryCode))
        {
            var code = request.CountryCode.Trim().ToUpperInvariant();
            query = query.Where(s => s.CountryCode == code);
        }

        var ordered = query
            .OrderBy(s => s.CountryCode)
            .ThenBy(s => s.LookupPriority)
            .ThenBy(s => s.Name);

        var total = await ordered.CountAsync(cancellationToken);
        var items = await ordered
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        return Result.Success(new PagedResult<StoreResponse>(
            items.Select(s => s.ToResponse()).ToArray(),
            request.Page,
            request.PageSize,
            total));
    }
}

public sealed record GetStoreQuery(Guid Id) : IRequest<Result<StoreResponse>>;

internal sealed class GetStoreHandler : IRequestHandler<GetStoreQuery, Result<StoreResponse>>
{
    private readonly SmartObDbContext _db;

    public GetStoreHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<StoreResponse>> Handle(GetStoreQuery request, CancellationToken cancellationToken)
    {
        var store = await _db.Set<StoreConfig>().AsNoTracking().FirstOrDefaultAsync(s => s.Id == request.Id, cancellationToken);
        return store is null
            ? Result.Failure<StoreResponse>("not_found", "Store configuration not found.")
            : Result.Success(store.ToResponse());
    }
}

public sealed record CreateStoreCommand(
    string Name,
    string BaseUrl,
    string CountryCode,
    int LookupPriority,
    bool IsEnabled,
    bool AutoPurchaseEnabled,
    string? AutoPurchaseEndpointUrl,
    string? AccountUsername,
    string? AccountSecret,
    string? Notes) : IRequest<Result<StoreResponse>>;

internal sealed class CreateStoreValidator : AbstractValidator<CreateStoreCommand>
{
    public CreateStoreValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.BaseUrl).NotEmpty().MaximumLength(500)
            .Must(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            .WithMessage("BaseUrl must be a valid HTTP or HTTPS URL.");
        RuleFor(x => x.CountryCode).NotEmpty().MaximumLength(8);
        RuleFor(x => x.LookupPriority).InclusiveBetween(1, 1000);
        RuleFor(x => x.AutoPurchaseEndpointUrl)
            .MaximumLength(500)
            .Must(u => string.IsNullOrWhiteSpace(u) || (Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)))
            .WithMessage("AutoPurchaseEndpointUrl must be a valid HTTP or HTTPS URL.");
        RuleFor(x => x.AccountUsername).MaximumLength(256).When(x => !string.IsNullOrWhiteSpace(x.AccountUsername));
        RuleFor(x => x.AccountSecret).MaximumLength(512).When(x => !string.IsNullOrWhiteSpace(x.AccountSecret));
        RuleFor(x => x.Notes).MaximumLength(1000).When(x => x.Notes is not null);
    }
}

internal sealed class CreateStoreHandler : IRequestHandler<CreateStoreCommand, Result<StoreResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly ITenantContext _tenantContext;

    public CreateStoreHandler(SmartObDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<Result<StoreResponse>> Handle(CreateStoreCommand request, CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId is null)
        {
            return Result.Failure<StoreResponse>("forbidden", "Tenant context is required to manage stores.");
        }

        var code = request.CountryCode.Trim().ToUpperInvariant();
        var countryExists = await _db.Set<Country>()
            .AsNoTracking()
            .AnyAsync(c => c.Code == code && c.IsEnabled, cancellationToken);
        if (!countryExists)
        {
            return Result.Failure<StoreResponse>("invalid_country", $"Country '{code}' is not supported.");
        }

        var hasCredentials = !string.IsNullOrWhiteSpace(request.AccountUsername)
                             && !string.IsNullOrWhiteSpace(request.AccountSecret);

        var entity = new StoreConfig
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            Name = request.Name.Trim(),
            BaseUrl = request.BaseUrl.Trim(),
            CountryCode = code,
            LookupPriority = request.LookupPriority,
            IsEnabled = request.IsEnabled,
            AutoPurchaseEnabled = request.AutoPurchaseEnabled,
            AutoPurchaseEndpointUrl = string.IsNullOrWhiteSpace(request.AutoPurchaseEndpointUrl)
                ? null
                : request.AutoPurchaseEndpointUrl.Trim(),
            AccountUsername = hasCredentials ? request.AccountUsername!.Trim() : null,
            AccountSecret = hasCredentials ? request.AccountSecret!.Trim() : null,
            HasCredentials = hasCredentials,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
        };

        _db.Set<StoreConfig>().Add(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(entity.ToResponse());
    }
}

public sealed record UpdateStoreCommand(
    Guid Id,
    string Name,
    string BaseUrl,
    string CountryCode,
    int LookupPriority,
    bool IsEnabled,
    bool AutoPurchaseEnabled,
    string? AutoPurchaseEndpointUrl,
    string? AccountUsername,
    string? AccountSecret,
    bool ClearCredentials,
    string? Notes) : IRequest<Result<StoreResponse>>;

internal sealed class UpdateStoreValidator : AbstractValidator<UpdateStoreCommand>
{
    public UpdateStoreValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(150);
        RuleFor(x => x.BaseUrl).NotEmpty().MaximumLength(500)
            .Must(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
            .WithMessage("BaseUrl must be a valid HTTP or HTTPS URL.");
        RuleFor(x => x.CountryCode).NotEmpty().MaximumLength(8);
        RuleFor(x => x.LookupPriority).InclusiveBetween(1, 1000);
        RuleFor(x => x.Notes).MaximumLength(1000).When(x => x.Notes is not null);
    }
}

internal sealed class UpdateStoreHandler : IRequestHandler<UpdateStoreCommand, Result<StoreResponse>>
{
    private readonly SmartObDbContext _db;

    public UpdateStoreHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<StoreResponse>> Handle(UpdateStoreCommand request, CancellationToken cancellationToken)
    {
        var entity = await _db.Set<StoreConfig>().FirstOrDefaultAsync(s => s.Id == request.Id, cancellationToken);
        if (entity is null)
        {
            return Result.Failure<StoreResponse>("not_found", "Store configuration not found.");
        }

        var code = request.CountryCode.Trim().ToUpperInvariant();
        var countryExists = await _db.Set<Country>()
            .AsNoTracking()
            .AnyAsync(c => c.Code == code && c.IsEnabled, cancellationToken);
        if (!countryExists)
        {
            return Result.Failure<StoreResponse>("invalid_country", $"Country '{code}' is not supported.");
        }

        entity.Name = request.Name.Trim();
        entity.BaseUrl = request.BaseUrl.Trim();
        entity.CountryCode = code;
        entity.LookupPriority = request.LookupPriority;
        entity.IsEnabled = request.IsEnabled;
        entity.AutoPurchaseEnabled = request.AutoPurchaseEnabled;
        entity.AutoPurchaseEndpointUrl = string.IsNullOrWhiteSpace(request.AutoPurchaseEndpointUrl)
            ? null
            : request.AutoPurchaseEndpointUrl.Trim();
        entity.Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim();

        if (request.ClearCredentials)
        {
            entity.AccountUsername = null;
            entity.AccountSecret = null;
            entity.HasCredentials = false;
        }
        else if (!string.IsNullOrWhiteSpace(request.AccountUsername) && !string.IsNullOrWhiteSpace(request.AccountSecret))
        {
            entity.AccountUsername = request.AccountUsername.Trim();
            entity.AccountSecret = request.AccountSecret.Trim();
            entity.HasCredentials = true;
        }

        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(entity.ToResponse());
    }
}

public sealed record StorePriorityItem(Guid StoreId, int LookupPriority);

public sealed record ReorderStorePrioritiesCommand(IReadOnlyList<StorePriorityItem> Items) : IRequest<Result>;

internal sealed class ReorderStorePrioritiesValidator : AbstractValidator<ReorderStorePrioritiesCommand>
{
    public ReorderStorePrioritiesValidator()
    {
        RuleFor(x => x.Items).NotEmpty();
        RuleForEach(x => x.Items).ChildRules(i =>
        {
            i.RuleFor(p => p.StoreId).NotEmpty();
            i.RuleFor(p => p.LookupPriority).InclusiveBetween(1, 1000);
        });
    }
}

internal sealed class ReorderStorePrioritiesHandler : IRequestHandler<ReorderStorePrioritiesCommand, Result>
{
    private readonly SmartObDbContext _db;

    public ReorderStorePrioritiesHandler(SmartObDbContext db) => _db = db;

    public async Task<Result> Handle(ReorderStorePrioritiesCommand request, CancellationToken cancellationToken)
    {
        var ids = request.Items.Select(i => i.StoreId).Distinct().ToArray();
        var stores = await _db.Set<StoreConfig>().Where(s => ids.Contains(s.Id)).ToListAsync(cancellationToken);
        if (stores.Count != ids.Length)
        {
            return Result.Failure("not_found", "One or more store configurations were not found.");
        }

        var map = request.Items.ToDictionary(i => i.StoreId, i => i.LookupPriority);
        foreach (var store in stores)
        {
            store.LookupPriority = map[store.Id];
        }

        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

public sealed record DeleteStoreCommand(Guid Id) : IRequest<Result>;

internal sealed class DeleteStoreHandler : IRequestHandler<DeleteStoreCommand, Result>
{
    private readonly SmartObDbContext _db;

    public DeleteStoreHandler(SmartObDbContext db) => _db = db;

    public async Task<Result> Handle(DeleteStoreCommand request, CancellationToken cancellationToken)
    {
        var entity = await _db.Set<StoreConfig>().FirstOrDefaultAsync(s => s.Id == request.Id, cancellationToken);
        if (entity is null)
        {
            return Result.Failure("not_found", "Store configuration not found.");
        }

        _db.Set<StoreConfig>().Remove(entity);
        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
