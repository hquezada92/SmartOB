using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SmartOB.Modules.Tenancy.Application;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Http;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.Tenancy;

public static class TenancyModule;

public static class TenancyEndpoints
{
    public sealed record CreateTenantRequest(string Name, string Slug, string DefaultCountryCode = "SV");
    public sealed record UpdateTenantRequest(string Name, string DefaultCountryCode, bool IsActive);

    public static IEndpointRouteBuilder MapTenancyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/tenants").WithTags("Tenancy");

        group.MapGet("/current", async (ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new GetCurrentTenantQuery(), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.AnyAuthenticated)
            .WithSummary("Get the authenticated user's organization")
            .Produces<TenantResponse>(StatusCodes.Status200OK);

        group.MapGet("/", async (int? page, int? pageSize, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ListTenantsQuery { Page = page ?? 1, PageSize = pageSize ?? 20 }, ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.AppAdminOnly)
            .WithSummary("List all tenants (AppAdmin only)")
            .Produces<PagedResult<TenantResponse>>(StatusCodes.Status200OK);

        group.MapPost("/", async (CreateTenantRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new CreateTenantCommand(req.Name, req.Slug, req.DefaultCountryCode), ct))
                .ToHttp(StatusCodes.Status201Created, t => $"/api/v1/tenants/{t.Id}"))
            .RequireAuthorization(SmartObPolicies.AppAdminOnly)
            .WithSummary("Create a new tenant (AppAdmin only)")
            .Produces<TenantResponse>(StatusCodes.Status201Created);

        group.MapPut("/{id:guid}", async (Guid id, UpdateTenantRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new UpdateTenantCommand(id, req.Name, req.DefaultCountryCode, req.IsActive), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.AppAdminOnly)
            .WithSummary("Update tenant settings (AppAdmin only)")
            .Produces<TenantResponse>(StatusCodes.Status200OK);

        return app;
    }
}
