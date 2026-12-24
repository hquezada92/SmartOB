using FluentValidation;
using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Persistence;
using SmartOB.Modules.Orders.Domain;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Common.Results;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.Orders.Application;

public sealed record SelectItemMatchCommand(Guid OrderId, Guid ItemId, Guid MatchId)
    : IRequest<Result<OrderDetailResponse>>;

internal sealed class SelectItemMatchHandler : IRequestHandler<SelectItemMatchCommand, Result<OrderDetailResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly ICurrentUser _currentUser;

    public SelectItemMatchHandler(SmartObDbContext db, ICurrentUser currentUser)
    {
        _db = db;
        _currentUser = currentUser;
    }

    public async Task<Result<OrderDetailResponse>> Handle(SelectItemMatchCommand request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>()
            .AsSplitQuery()
            .Include(o => o.Items)
            .ThenInclude(i => i.Matches)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Order not found.");
        }

        var isApproverOrAbove = _currentUser.IsInRole(SmartObRoles.Approver)
                                || _currentUser.IsInRole(SmartObRoles.TenantAdmin)
                                || _currentUser.IsInRole(SmartObRoles.AppAdmin);

        if (order.Status == OrderStatus.Submitted && !isApproverOrAbove)
        {
            return Result.Failure<OrderDetailResponse>("forbidden", "Only an Approver may change selected store matches on a submitted order.");
        }

        if (order.Status is not (OrderStatus.Draft or OrderStatus.Submitted))
        {
            return Result.Failure<OrderDetailResponse>("invalid_state", "Store matches can only be changed while an order is Draft or Submitted.");
        }

        var item = order.Items.FirstOrDefault(i => i.Id == request.ItemId);
        if (item is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Order item not found.");
        }

        var selected = item.Matches.FirstOrDefault(m => m.Id == request.MatchId);
        if (selected is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Product match not found for this item.");
        }

        foreach (var match in item.Matches)
        {
            match.IsSelected = match.Id == selected.Id;
        }

        item.SelectedMatchId = selected.Id;
        item.UnitPrice = selected.Price;
        item.LineTotal = selected.Price * item.Quantity;
        order.RecalculateTotal();

        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(order.ToDetailResponse());
    }
}

public sealed record SubmitOrderCommand(Guid OrderId) : IRequest<Result<OrderDetailResponse>>;

internal sealed class SubmitOrderHandler : IRequestHandler<SubmitOrderCommand, Result<OrderDetailResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly IDomainEventPublisher _events;

    public SubmitOrderHandler(SmartObDbContext db, IDomainEventPublisher events)
    {
        _db = db;
        _events = events;
    }

    public async Task<Result<OrderDetailResponse>> Handle(SubmitOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>()
            .AsSplitQuery()
            .Include(o => o.Items)
            .ThenInclude(i => i.Matches)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Order not found.");
        }

        if (order.Status != OrderStatus.Draft)
        {
            return Result.Failure<OrderDetailResponse>("invalid_state", "Only Draft orders can be submitted for approval.");
        }

        if (order.Items.Count == 0)
        {
            return Result.Failure<OrderDetailResponse>("empty_order", "At least one item is required before submitting an order.");
        }

        order.RecalculateTotal();
        order.Status = OrderStatus.Submitted;
        order.SubmittedAt = DateTimeOffset.UtcNow;

        await _events.PublishAsync(
            "Order.Submitted",
            new { order.Id, order.OrderNumber, order.TotalAmount, ItemCount = order.Items.Count },
            order.TenantId,
            cancellationToken);

        await _db.SaveChangesAsync(cancellationToken);
        return Result.Success(order.ToDetailResponse());
    }
}

public sealed record ApproveOrderCommand(Guid OrderId, string? ReviewNotes, bool? ExecuteAutoPurchase = null)
    : IRequest<Result<OrderDetailResponse>>;

internal sealed class ApproveOrderHandler : IRequestHandler<ApproveOrderCommand, Result<OrderDetailResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IStoreCatalogReader _storeCatalog;
    private readonly IStorePurchaseClient _purchaseClient;
    private readonly IAuditLogger _audit;
    private readonly IDomainEventPublisher _events;

    public ApproveOrderHandler(
        SmartObDbContext db,
        ICurrentUser currentUser,
        IStoreCatalogReader storeCatalog,
        IStorePurchaseClient purchaseClient,
        IAuditLogger audit,
        IDomainEventPublisher events)
    {
        _db = db;
        _currentUser = currentUser;
        _storeCatalog = storeCatalog;
        _purchaseClient = purchaseClient;
        _audit = audit;
        _events = events;
    }

    public async Task<Result<OrderDetailResponse>> Handle(ApproveOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>()
            .AsSplitQuery()
            .Include(o => o.Items)
            .ThenInclude(i => i.Matches)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Order not found.");
        }

        if (order.Status != OrderStatus.Submitted)
        {
            return Result.Failure<OrderDetailResponse>("invalid_state", "Only Submitted orders can be approved.");
        }

        if (order.Items.Any(i => i.SelectedMatchId is null))
        {
            return Result.Failure<OrderDetailResponse>("unmatched_items", "Every order item must have a selected store match before approval.");
        }

        order.RecalculateTotal();
        order.Status = OrderStatus.Approved;
        order.ReviewedByUserId = _currentUser.UserId;
        order.ReviewedAt = DateTimeOffset.UtcNow;
        order.ReviewNotes = string.IsNullOrWhiteSpace(request.ReviewNotes) ? null : request.ReviewNotes.Trim();

        await _events.PublishAsync(
            "Order.Approved",
            new { order.Id, order.OrderNumber, order.TotalAmount },
            order.TenantId,
            cancellationToken);

        var runAutoPurchase = request.ExecuteAutoPurchase ?? order.AutoPurchaseOnApproval;
        if (runAutoPurchase)
        {
            await ExecuteOrderPurchasesAsync(order, _storeCatalog, _purchaseClient, cancellationToken);
        }

        await _db.SaveChangesAsync(cancellationToken);

        await _audit.LogAsync(
            new AuditEvent(
                "Order.Approved",
                nameof(Order),
                order.Id.ToString(),
                order.TenantId,
                $"status={order.Status};total={order.TotalAmount:F2};autoPurchase={runAutoPurchase}"),
            cancellationToken);

        return Result.Success(order.ToDetailResponse());
    }

    internal static async Task ExecuteOrderPurchasesAsync(
        Order order,
        IStoreCatalogReader storeCatalog,
        IStorePurchaseClient purchaseClient,
        CancellationToken cancellationToken)
    {
        var attempted = 0;
        var succeeded = 0;

        foreach (var item in order.Items)
        {
            if (item.PurchaseStatus == ItemPurchaseStatus.Succeeded)
            {
                attempted++;
                succeeded++;
                continue;
            }

            var selectedMatch = item.Matches.FirstOrDefault(m => m.Id == item.SelectedMatchId);
            if (selectedMatch is null)
            {
                continue;
            }

            var storeCreds = await storeCatalog.GetCredentialsAsync(selectedMatch.StoreConfigId, cancellationToken);
            if (storeCreds is null || !storeCreds.AutoPurchaseEnabled)
            {
                item.PurchaseStatus = ItemPurchaseStatus.NotRequested;
                item.PurchaseMessage = "Store is not configured for automated purchase; purchase manually via product link.";
                continue;
            }

            attempted++;
            item.PurchaseStatus = ItemPurchaseStatus.Submitted;

            var purchaseResult = await purchaseClient.SubmitPurchaseAsync(
                new StorePurchaseRequest(
                    Store: storeCreds,
                    OrderId: order.Id,
                    OrderNumber: order.OrderNumber,
                    OrderItemId: item.Id,
                    ProductTitle: selectedMatch.ProductTitle,
                    ProductSku: selectedMatch.ProductSku,
                    ProductUrl: selectedMatch.ProductUrl,
                    Quantity: item.Quantity,
                    ApprovedUnitPrice: selectedMatch.Price,
                    CurrencyCode: selectedMatch.CurrencyCode),
                cancellationToken);

            if (purchaseResult.Success)
            {
                succeeded++;
                item.PurchaseStatus = ItemPurchaseStatus.Succeeded;
                item.ExternalPurchaseReference = purchaseResult.ExternalReference;
                item.PurchaseMessage = purchaseResult.Message;
                item.PurchasedAt = DateTimeOffset.UtcNow;
            }
            else
            {
                item.PurchaseStatus = ItemPurchaseStatus.Failed;
                item.PurchaseMessage = purchaseResult.Message;
            }
        }

        if (attempted > 0)
        {
            order.Status = succeeded == attempted
                ? OrderStatus.PurchaseSubmitted
                : succeeded > 0
                    ? OrderStatus.PartiallyPurchased
                    : OrderStatus.PurchaseFailed;
        }
    }
}

public sealed record RejectOrderCommand(Guid OrderId, string ReviewNotes) : IRequest<Result<OrderDetailResponse>>;

internal sealed class RejectOrderValidator : AbstractValidator<RejectOrderCommand>
{
    public RejectOrderValidator()
    {
        RuleFor(x => x.OrderId).NotEmpty();
        RuleFor(x => x.ReviewNotes).NotEmpty().MaximumLength(2000);
    }
}

internal sealed class RejectOrderHandler : IRequestHandler<RejectOrderCommand, Result<OrderDetailResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditLogger _audit;

    public RejectOrderHandler(SmartObDbContext db, ICurrentUser currentUser, IAuditLogger audit)
    {
        _db = db;
        _currentUser = currentUser;
        _audit = audit;
    }

    public async Task<Result<OrderDetailResponse>> Handle(RejectOrderCommand request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>()
            .AsSplitQuery()
            .Include(o => o.Items)
            .ThenInclude(i => i.Matches)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Order not found.");
        }

        if (order.Status != OrderStatus.Submitted)
        {
            return Result.Failure<OrderDetailResponse>("invalid_state", "Only Submitted orders can be rejected.");
        }

        order.Status = OrderStatus.Rejected;
        order.ReviewedByUserId = _currentUser.UserId;
        order.ReviewedAt = DateTimeOffset.UtcNow;
        order.ReviewNotes = request.ReviewNotes.Trim();

        await _db.SaveChangesAsync(cancellationToken);
        await _audit.LogAsync(
            new AuditEvent("Order.Rejected", nameof(Order), order.Id.ToString(), order.TenantId),
            cancellationToken);

        return Result.Success(order.ToDetailResponse());
    }
}

public sealed record TriggerOrderPurchaseCommand(Guid OrderId) : IRequest<Result<OrderDetailResponse>>;

internal sealed class TriggerOrderPurchaseHandler : IRequestHandler<TriggerOrderPurchaseCommand, Result<OrderDetailResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly IStoreCatalogReader _storeCatalog;
    private readonly IStorePurchaseClient _purchaseClient;
    private readonly IAuditLogger _audit;

    public TriggerOrderPurchaseHandler(
        SmartObDbContext db,
        IStoreCatalogReader storeCatalog,
        IStorePurchaseClient purchaseClient,
        IAuditLogger audit)
    {
        _db = db;
        _storeCatalog = storeCatalog;
        _purchaseClient = purchaseClient;
        _audit = audit;
    }

    public async Task<Result<OrderDetailResponse>> Handle(TriggerOrderPurchaseCommand request, CancellationToken cancellationToken)
    {
        var order = await _db.Set<Order>()
            .AsSplitQuery()
            .Include(o => o.Items)
            .ThenInclude(i => i.Matches)
            .FirstOrDefaultAsync(o => o.Id == request.OrderId, cancellationToken);

        if (order is null)
        {
            return Result.Failure<OrderDetailResponse>("not_found", "Order not found.");
        }

        if (order.Status is not (OrderStatus.Approved or OrderStatus.PartiallyPurchased or OrderStatus.PurchaseFailed))
        {
            return Result.Failure<OrderDetailResponse>("invalid_state", "Automated purchase can only run for Approved, PartiallyPurchased, or PurchaseFailed orders.");
        }

        await ApproveOrderHandler.ExecuteOrderPurchasesAsync(order, _storeCatalog, _purchaseClient, cancellationToken);
        await _db.SaveChangesAsync(cancellationToken);

        await _audit.LogAsync(
            new AuditEvent("Order.PurchaseSubmitted", nameof(Order), order.Id.ToString(), order.TenantId, $"status={order.Status}"),
            cancellationToken);

        return Result.Success(order.ToDetailResponse());
    }
}
