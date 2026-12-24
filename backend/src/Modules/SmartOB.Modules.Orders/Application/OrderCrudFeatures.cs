using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SmartOB.Infrastructure.Integrations;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.Orders.Domain;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Common.Results;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Integrations;

namespace SmartOB.Modules.Orders.Application;

public sealed record ListOrdersQuery(OrderStatus? Status = null, string? CountryCode = null)
    : PagedQuery, IRequest<Result<PagedResult<OrderSummaryResponse>>>;

internal sealed class ListOrdersHandler : IRequestHandler<ListOrdersQuery, Result<PagedResult<OrderSummaryResponse>>>
{
    private readonly SmartObDbContext _db;

    public ListOrdersHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<PagedResult<OrderSummaryResponse>>> Handle(ListOrdersQuery request, CancellationToken cancellationToken)
    {
        var baseQuery = _db.Set<Order>().AsNoTracking();

        if (request.Status.HasValue)
        {
            baseQuery = baseQuery.Where(o => o.Status == request.Status.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.CountryCode))
        {
            var code = request.CountryCode.Trim().ToUpperInvariant();
            baseQuery = baseQuery.Where(o => o.CountryCode == code);
        }

        var total = await baseQuery.CountAsync(cancellationToken);

        var items = await baseQuery
            .OrderByDescending(o => o.CreatedAt)
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .Select(o => new OrderSummaryResponse(
                o.Id,
                o.OrderNumber,
                o.Title,
                o.CountryCode,
                o.Status.ToString(),
                o.SecondaryMatchPreference.ToString(),
                o.AutoPurchaseOnApproval,
                o.TotalAmount,
                o.CurrencyCode,
                o.Items.Count,
                o.CreatedAt,
                o.SubmittedAt,
                o.ReviewedAt))
            .ToListAsync(cancellationToken);

        return Result.Success(new PagedResult<OrderSummaryResponse>(items, request.Page, request.PageSize, total));
    }
}

public sealed record GetOrderQuery(Guid OrderId) : IRequest<Result<OrderDetailResponse>>;

internal sealed class GetOrderHandler : IRequestHandler<GetOrderQuery, Result<OrderDetailResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly AiIntegrationOptions _aiOptions;

    public GetOrderHandler(SmartObDbContext db, IOptions<AiIntegrationOptions> aiOptions)
    {
        _db = db;
        _aiOptions = aiOptions.Value;
    }

    public async Task<Result<OrderDetailResponse>> Handle(GetOrderQuery request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>()
            .AsNoTracking()
            .AsSplitQuery()
            .Include(o => o.Items)
            .ThenInclude(i => i.Matches)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        return order is null
            ? Result.Failure<OrderDetailResponse>("not_found", "Order not found.")
            : Result.Success(order.ToDetailResponse(_aiOptions.ItemLookupCooldownSeconds));
    }
}

public sealed record CreateOrderCommand(
    string Title,
    string CountryCode,
    string? Notes,
    SecondaryMatchStrategy SecondaryMatchPreference,
    bool AutoPurchaseOnApproval) : IRequest<Result<OrderDetailResponse>>;

internal sealed class CreateOrderValidator : AbstractValidator<CreateOrderCommand>
{
    public CreateOrderValidator()
    {
        RuleFor(x => x.Title).NotEmpty().MaximumLength(200);
        RuleFor(x => x.CountryCode).NotEmpty().MaximumLength(8);
        RuleFor(x => x.Notes).MaximumLength(2000).When(x => x.Notes is not null);
        RuleFor(x => x.SecondaryMatchPreference).IsInEnum();
    }
}

internal sealed class CreateOrderHandler : IRequestHandler<CreateOrderCommand, Result<OrderDetailResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly ICurrentUser _currentUser;
    private readonly IStoreCatalogReader _storeCatalog;

    public CreateOrderHandler(
        SmartObDbContext db,
        ITenantContext tenantContext,
        ICurrentUser currentUser,
        IStoreCatalogReader storeCatalog)
    {
        _db = db;
        _tenantContext = tenantContext;
        _currentUser = currentUser;
        _storeCatalog = storeCatalog;
    }

    public async Task<Result<OrderDetailResponse>> Handle(CreateOrderCommand request, CancellationToken cancellationToken)
    {
        if (_tenantContext.TenantId is null)
        {
            return Result.Failure<OrderDetailResponse>("forbidden", "Tenant context is required to create an order.");
        }

        var code = request.CountryCode.Trim().ToUpperInvariant();
        if (!await _storeCatalog.IsCountryEnabledAsync(code, cancellationToken))
        {
            return Result.Failure<OrderDetailResponse>("invalid_country", $"Country '{code}' is not supported.");
        }

        var orderNumber = $"OB-{DateTimeOffset.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}";
        var order = new Order
        {
            Id = Guid.NewGuid(),
            TenantId = _tenantContext.TenantId.Value,
            OrderNumber = orderNumber,
            Title = request.Title.Trim(),
            CountryCode = code,
            Notes = string.IsNullOrWhiteSpace(request.Notes) ? null : request.Notes.Trim(),
            Status = OrderStatus.Draft,
            SecondaryMatchPreference = request.SecondaryMatchPreference,
            AutoPurchaseOnApproval = request.AutoPurchaseOnApproval,
            RequestedByUserId = _currentUser.UserId,
            CurrencyCode = "USD",
            TotalAmount = 0m,
        };

        _db.Set<Order>().Add(order);
        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(order.ToDetailResponse());
    }
}

public sealed record AddOrderItemCommand(
    Guid OrderId,
    string ItemName,
    string? Description,
    int Quantity,
    SecondaryMatchStrategy? SecondaryMatchOverride = null) : IRequest<Result<OrderItemResponse>>;

internal sealed class AddOrderItemValidator : AbstractValidator<AddOrderItemCommand>
{
    public AddOrderItemValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.ItemName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Description).MaximumLength(2000).When(x => x.Description is not null);
        RuleFor(x => x.Quantity).InclusiveBetween(1, 10000);
        RuleFor(x => x.SecondaryMatchOverride).IsInEnum().When(x => x.SecondaryMatchOverride.HasValue);
    }
}

internal sealed class AddOrderItemHandler : IRequestHandler<AddOrderItemCommand, Result<OrderItemResponse>>
{
    private readonly SmartObDbContext _db;

    public AddOrderItemHandler(SmartObDbContext db) => _db = db;

    public async Task<Result<OrderItemResponse>> Handle(AddOrderItemCommand request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>().FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);
        if (order is null)
        {
            return Result.Failure<OrderItemResponse>("not_found", "Order not found.");
        }

        if (order.Status != OrderStatus.Draft)
        {
            return Result.Failure<OrderItemResponse>("invalid_state", "Items can only be added while an order is in Draft status.");
        }

        var item = new OrderItem
        {
            Id = Guid.NewGuid(),
            TenantId = order.TenantId,
            OrderId = order.Id,
            ItemName = request.ItemName.Trim(),
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            Quantity = request.Quantity,
            SecondaryMatchOverride = request.SecondaryMatchOverride,
        };

        _db.Set<OrderItem>().Add(item);
        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(item.ToResponse());
    }
}

public sealed record RemoveOrderItemCommand(Guid OrderId, Guid ItemId) : IRequest<Result>;

internal sealed class RemoveOrderItemHandler : IRequestHandler<RemoveOrderItemCommand, Result>
{
    private readonly SmartObDbContext _db;
    private readonly IFileStorage _storage;

    public RemoveOrderItemHandler(SmartObDbContext db, IFileStorage storage)
    {
        _db = db;
        _storage = storage;
    }

    public async Task<Result> Handle(RemoveOrderItemCommand request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>()
            .AsSplitQuery()
            .Include(o => o.Items)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure("not_found", "Order not found.");
        }

        if (order.Status != OrderStatus.Draft)
        {
            return Result.Failure("invalid_state", "Items can only be removed while an order is in Draft status.");
        }

        var item = order.Items.FirstOrDefault(i => i.Id == request.ItemId);
        if (item is null)
        {
            return Result.Failure("not_found", "Order item not found.");
        }

        var storageKey = item.PhotoStorageKey;
        _db.Set<OrderItem>().Remove(item);
        order.Items.Remove(item);
        order.RecalculateTotal();
        await _db.SaveChangesAsync(cancellationToken);

        if (!string.IsNullOrWhiteSpace(storageKey))
        {
            try
            {
                await _storage.DeleteAsync(storageKey, cancellationToken);
            }
            catch
            {
                // Best-effort blob cleanup after soft delete.
            }
        }

        return Result.Success();
    }
}
