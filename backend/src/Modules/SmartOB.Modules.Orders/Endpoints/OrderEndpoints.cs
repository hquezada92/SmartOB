using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SmartOB.Modules.Orders.Application;
using SmartOB.Modules.Orders.Domain;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Http;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.Orders;

public static class OrdersModule;

public static class OrderEndpoints
{
    public sealed record CreateOrderRequest(
        string Title,
        string CountryCode = "SV",
        string? Notes = null,
        SecondaryMatchStrategy SecondaryMatchPreference = SecondaryMatchStrategy.Cheapest,
        bool AutoPurchaseOnApproval = false);

    public sealed record AddOrderItemRequest(
        string ItemName,
        string? Description = null,
        int Quantity = 1,
        SecondaryMatchStrategy? SecondaryMatchOverride = null);

    public sealed record LookupOrderItemRequest(
        SecondaryMatchStrategy? SecondaryStrategyOverride = null,
        Guid? StoreConfigId = null);
    public sealed record SelectMatchRequest(Guid MatchId);
    public sealed record AddManualMatchRequest(
        Guid StoreConfigId,
        string ProductTitle,
        string? ProductSku,
        string ProductUrl,
        decimal Price,
        string CurrencyCode = "USD",
        string? Notes = null,
        bool SelectImmediately = true);
    public sealed record ApproveOrderRequest(string? ReviewNotes = null, bool? ExecuteAutoPurchase = null);
    public sealed record RejectOrderRequest(string ReviewNotes);

    public static IEndpointRouteBuilder MapOrderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/orders").WithTags("Orders");

        group.MapGet("/", async (OrderStatus? status, string? countryCode, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ListOrdersQuery(status, countryCode) { Page = page ?? 1, PageSize = pageSize ?? 20 }, ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("List tenant orders with optional status and country filters")
            .Produces<PagedResult<OrderSummaryResponse>>(StatusCodes.Status200OK);

        group.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new GetOrderQuery(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Get order details, items, AI store matches, direct product links, and total")
            .Produces<OrderDetailResponse>(StatusCodes.Status200OK);

        group.MapPost("/", async (CreateOrderRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new CreateOrderCommand(
                req.Title,
                req.CountryCode,
                req.Notes,
                req.SecondaryMatchPreference,
                req.AutoPurchaseOnApproval), ct))
                .ToHttp(StatusCodes.Status201Created, o => $"/api/v1/orders/{o.Id}"))
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Create a new draft order")
            .Produces<OrderDetailResponse>(StatusCodes.Status201Created);

        group.MapPost("/{id:guid}/items", async (Guid id, AddOrderItemRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new AddOrderItemCommand(id, req.ItemName, req.Description, req.Quantity, req.SecondaryMatchOverride), ct))
                .ToHttp(StatusCodes.Status201Created, i => $"/api/v1/orders/{id}/items/{i.Id}"))
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Add an item to a draft order")
            .Produces<OrderItemResponse>(StatusCodes.Status201Created);

        group.MapDelete("/{id:guid}/items/{itemId:guid}", async (Guid id, Guid itemId, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new RemoveOrderItemCommand(id, itemId), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Remove an item from a draft order")
            .Produces(StatusCodes.Status204NoContent);

        group.MapPost("/{id:guid}/items/{itemId:guid}/photo", async (Guid id, Guid itemId, IFormFile file, ISender sender, CancellationToken ct) =>
            {
                using var ms = new MemoryStream();
                await file.CopyToAsync(ms, ct);
                var result = await sender.SendAsync(
                    new UploadItemPhotoCommand(id, itemId, file.FileName, file.ContentType, ms.ToArray()),
                    ct);
                return result.ToHttp();
            })
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .DisableAntiforgery()
            .WithSummary("Upload an encrypted item photo (JPEG, PNG, WebP; magic-byte validated)")
            .Produces<OrderItemResponse>(StatusCodes.Status200OK);

        group.MapGet("/{id:guid}/items/{itemId:guid}/photo", async (Guid id, Guid itemId, HttpContext http, ISender sender, CancellationToken ct) =>
            {
                var result = await sender.SendAsync(new DownloadItemPhotoQuery(id, itemId), ct);
                if (result.IsFailure || result.Value is null)
                {
                    return result.ToHttp();
                }

                http.Response.Headers.CacheControl = "no-store";
                http.Response.Headers.Pragma = "no-cache";
                return Results.File(result.Value.Content, result.Value.ContentType, result.Value.FileName);
            })
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Download decrypted item photo via app-mediated endpoint")
            .Produces(StatusCodes.Status200OK);

        group.MapPost("/{id:guid}/items/{itemId:guid}/lookup", async (Guid id, Guid itemId, LookupOrderItemRequest? req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new LookupOrderItemCommand(id, itemId, req?.SecondaryStrategyOverride, req?.StoreConfigId), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Run AI product & price lookup across prioritized country stores or a specific selected store")
            .Produces<OrderItemResponse>(StatusCodes.Status200OK);

        group.MapPost("/{id:guid}/items/{itemId:guid}/select-match", async (Guid id, Guid itemId, SelectMatchRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new SelectItemMatchCommand(id, itemId, req.MatchId), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Select a matched store option (Primary, Cheapest, BestQuality, or ManualQuote) and recalculate total")
            .Produces<OrderDetailResponse>(StatusCodes.Status200OK);

        group.MapPost("/{id:guid}/items/{itemId:guid}/matches/manual", async (Guid id, Guid itemId, AddManualMatchRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new AddManualMatchCommand(
                id,
                itemId,
                req.StoreConfigId,
                req.ProductTitle,
                req.ProductSku,
                req.ProductUrl,
                req.Price,
                req.CurrencyCode,
                req.Notes,
                req.SelectImmediately), ct)).ToHttp(StatusCodes.Status201Created))
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Manually attach a store product URL and verified price quote to an order item")
            .Produces<OrderDetailResponse>(StatusCodes.Status201Created);

        group.MapPost("/{id:guid}/submit", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new SubmitOrderCommand(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Submit a draft order for approval")
            .Produces<OrderDetailResponse>(StatusCodes.Status200OK);

        group.MapPost("/{id:guid}/approve", async (Guid id, ApproveOrderRequest? req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ApproveOrderCommand(id, req?.ReviewNotes, req?.ExecuteAutoPurchase), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.ApproverOrAbove)
            .WithSummary("Approve a submitted order and optionally trigger automated store purchase")
            .Produces<OrderDetailResponse>(StatusCodes.Status200OK);

        group.MapPost("/{id:guid}/reject", async (Guid id, RejectOrderRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new RejectOrderCommand(id, req.ReviewNotes), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.ApproverOrAbove)
            .WithSummary("Reject a submitted order with review notes")
            .Produces<OrderDetailResponse>(StatusCodes.Status200OK);

        group.MapPost("/{id:guid}/purchase", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new TriggerOrderPurchaseCommand(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.ApproverOrAbove)
            .WithSummary("Execute or retry automated store purchase for an approved order")
            .Produces<OrderDetailResponse>(StatusCodes.Status200OK);

        return app;
    }
}
