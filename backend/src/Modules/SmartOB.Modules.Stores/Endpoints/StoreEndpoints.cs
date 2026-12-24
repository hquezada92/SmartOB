using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SmartOB.Modules.Stores.Application;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Http;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.Stores;

public static class StoresModule;

public static class StoreEndpoints
{
    public sealed record CreateStoreRequest(
        string Name,
        string BaseUrl,
        string CountryCode,
        int LookupPriority = 1,
        bool IsEnabled = true,
        bool AutoPurchaseEnabled = false,
        string? AutoPurchaseEndpointUrl = null,
        string? AccountUsername = null,
        string? AccountSecret = null,
        string? Notes = null);

    public sealed record UpdateStoreRequest(
        string Name,
        string BaseUrl,
        string CountryCode,
        int LookupPriority,
        bool IsEnabled,
        bool AutoPurchaseEnabled,
        string? AutoPurchaseEndpointUrl = null,
        string? AccountUsername = null,
        string? AccountSecret = null,
        bool ClearCredentials = false,
        string? Notes = null);

    public sealed record ReorderPrioritiesRequest(IReadOnlyList<StorePriorityItem> Items);

    public static IEndpointRouteBuilder MapStoreEndpoints(this IEndpointRouteBuilder app)
    {
        var countries = app.MapGroup("/api/v1/countries")
            .WithTags("Countries")
            .RequireAuthorization(SmartObPolicies.AnyAuthenticated);

        countries.MapGet("/", async (ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ListCountriesQuery(), ct)).ToHttp())
            .WithSummary("List supported countries (initially El Salvador & US)")
            .Produces<IReadOnlyList<CountryResponse>>(StatusCodes.Status200OK);

        var stores = app.MapGroup("/api/v1/stores").WithTags("Stores");

        stores.MapGet("/", async (string? countryCode, int? page, int? pageSize, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ListStoresQuery(countryCode) { Page = page ?? 1, PageSize = pageSize ?? 20 }, ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("List configured stores ordered by lookup priority")
            .Produces<PagedResult<StoreResponse>>(StatusCodes.Status200OK);

        stores.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new GetStoreQuery(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Get a configured store (credentials never returned)")
            .Produces<StoreResponse>(StatusCodes.Status200OK);

        stores.MapPost("/", async (CreateStoreRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new CreateStoreCommand(
                req.Name,
                req.BaseUrl,
                req.CountryCode,
                req.LookupPriority,
                req.IsEnabled,
                req.AutoPurchaseEnabled,
                req.AutoPurchaseEndpointUrl,
                req.AccountUsername,
                req.AccountSecret,
                req.Notes), ct))
                .ToHttp(StatusCodes.Status201Created, s => $"/api/v1/stores/{s.Id}"))
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Add a store URL, country, lookup priority, and optional encrypted auto-purchase credentials")
            .Produces<StoreResponse>(StatusCodes.Status201Created);

        stores.MapPut("/{id:guid}", async (Guid id, UpdateStoreRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new UpdateStoreCommand(
                id,
                req.Name,
                req.BaseUrl,
                req.CountryCode,
                req.LookupPriority,
                req.IsEnabled,
                req.AutoPurchaseEnabled,
                req.AutoPurchaseEndpointUrl,
                req.AccountUsername,
                req.AccountSecret,
                req.ClearCredentials,
                req.Notes), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Update store URL, priority, or encrypted auto-purchase credentials")
            .Produces<StoreResponse>(StatusCodes.Status200OK);

        stores.MapPut("/priorities", async (ReorderPrioritiesRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ReorderStorePrioritiesCommand(req.Items), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Bulk update store lookup priority order")
            .Produces(StatusCodes.Status204NoContent);

        stores.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new DeleteStoreCommand(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Soft-delete a store configuration")
            .Produces(StatusCodes.Status204NoContent);

        return app;
    }
}
