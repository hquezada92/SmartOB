using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.Tenancy.Domain;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Common.Results;
using SmartOB.SharedKernel.Cqrs;

namespace SmartOB.Modules.Tenancy.Application;

public sealed record TenantResponse(
    Guid Id,
    string Name,
    string Slug,
    string DefaultCountryCode,
    bool IsActive,
    DateTimeOffset CreatedAt);

public static class TenantMappings
{
    public static TenantResponse ToResponse(this Tenant t) =>
        new(t.Id, t.Name, t.Slug, t.DefaultCountryCode, t.IsActive, t.CreatedAt);
}

public sealed record CreateTenantCommand(string Name, string Slug, string DefaultCountryCode = "SV")
    : IRequest<Result<TenantResponse>>;

internal sealed class CreateTenantValidator : AbstractValidator<CreateTenantCommand>
{
    public CreateTenantValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Slug).NotEmpty().MaximumLength(100).Matches("^[a-z0-9-]+$")
            .WithMessage("Slug must contain lowercase letters, digits, or hyphens only.");
        RuleFor(x => x.DefaultCountryCode).NotEmpty().MaximumLength(8);
    }
}

internal sealed class CreateTenantHandler : IRequestHandler<CreateTenantCommand, Result<TenantResponse>>
{
    private readonly SmartObDbContext _db;

    public CreateTenantHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<TenantResponse>> Handle(CreateTenantCommand request, CancellationToken cancellationToken)
    {
        var slug = request.Slug.Trim().ToLowerInvariant();
        var exists = await _db.Set<Tenant>().AsNoTracking().AnyAsync(t => t.Slug == slug, cancellationToken);
        if (exists)
        {
            return Result.Failure<TenantResponse>("conflict", $"Tenant slug '{slug}' is already taken.");
        }

        var tenant = new Tenant
        {
            Id = Guid.NewGuid(),
            Name = request.Name.Trim(),
            Slug = slug,
            DefaultCountryCode = request.DefaultCountryCode.Trim().ToUpperInvariant(),
            IsActive = true,
        };

        _db.Set<Tenant>().Add(tenant);
        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(tenant.ToResponse());
    }
}

public sealed record ListTenantsQuery : PagedQuery, IRequest<Result<PagedResult<TenantResponse>>>;

internal sealed class ListTenantsHandler : IRequestHandler<ListTenantsQuery, Result<PagedResult<TenantResponse>>>
{
    private readonly SmartObDbContext _db;

    public ListTenantsHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<PagedResult<TenantResponse>>> Handle(ListTenantsQuery request, CancellationToken cancellationToken)
    {
        var baseQuery = _db.Set<Tenant>().AsNoTracking().OrderBy(t => t.Name);
        var total = await baseQuery.CountAsync(cancellationToken);
        var items = await baseQuery
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(t => new TenantResponse(t.Id, t.Name, t.Slug, t.DefaultCountryCode, t.IsActive, t.CreatedAt))
            .ToListAsync(cancellationToken);

        return Result.Success(new PagedResult<TenantResponse>(items, request.Page, request.PageSize, total));
    }
}

public sealed record GetCurrentTenantQuery : IRequest<Result<TenantResponse>>;

internal sealed class GetCurrentTenantHandler : IRequestHandler<GetCurrentTenantQuery, Result<TenantResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly ITenantContext _tenantContext;

    public GetCurrentTenantHandler(SmartObDbContext db, ITenantContext tenantContext)
    {
        _db = db;
        _tenantContext = tenantContext;
    }

    public async Task<Result<TenantResponse>> Handle(GetCurrentTenantQuery request, CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId is not { } tenantId)
        {
            return Result.Failure<TenantResponse>("not_found", "No tenant context is associated with the current user.");
        }

        var tenant = await _db.Set<Tenant>().AsNoTracking().FirstOrDefaultAsync(t => t.Id == tenantId, cancellationToken);
        return tenant is null
            ? Result.Failure<TenantResponse>("not_found", "Tenant not found.")
            : Result.Success(tenant.ToResponse());
    }
}

public sealed record UpdateTenantCommand(Guid Id, string Name, string DefaultCountryCode, bool IsActive)
    : IRequest<Result<TenantResponse>>;

internal sealed class UpdateTenantValidator : AbstractValidator<UpdateTenantCommand>
{
    public UpdateTenantValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(200);
        RuleFor(x => x.DefaultCountryCode).NotEmpty().MaximumLength(8);
    }
}

internal sealed class UpdateTenantHandler : IRequestHandler<UpdateTenantCommand, Result<TenantResponse>>
{
    private readonly SmartObDbContext _db;

    public UpdateTenantHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<TenantResponse>> Handle(UpdateTenantCommand request, CancellationToken cancellationToken)
    {
        var tenant = await _db.Set<Tenant>().FirstOrDefaultAsync(t => t.Id == request.Id, cancellationToken);
        if (tenant is null)
        {
            return Result.Failure<TenantResponse>("not_found", "Tenant not found.");
        }

        tenant.Name = request.Name.Trim();
        tenant.DefaultCountryCode = request.DefaultCountryCode.Trim().ToUpperInvariant();
        tenant.IsActive = request.IsActive;

        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(tenant.ToResponse());
    }
}
