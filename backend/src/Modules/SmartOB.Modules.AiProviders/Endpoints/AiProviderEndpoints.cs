using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SmartOB.Modules.AiProviders.Application;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Http;
using SmartOB.SharedKernel.Integrations;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.AiProviders;

public static class AiProvidersModule;

public static class AiProviderEndpoints
{
    public sealed record CreateAiProviderRequest(
        string Name,
        AiProviderKind ProviderKind,
        string? BaseUrl,
        string ModelName,
        string ApiKey,
        bool SetActive = false,
        int? MaxParallelStores = null,
        int? CatalogCacheTtlHours = null);

    public sealed record UpdateAiProviderRequest(
        string Name,
        AiProviderKind ProviderKind,
        string? BaseUrl,
        string ModelName,
        string? ApiKey = null,
        int? MaxParallelStores = null,
        int? CatalogCacheTtlHours = null);

    public sealed record UpdateAiProviderSearchSettingsRequest(
        int MaxParallelStores,
        int? CatalogCacheTtlHours = null);

    public static IEndpointRouteBuilder MapAiProviderEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/ai-providers").WithTags("AI Providers");

        group.MapGet("/", async (int? page, int? pageSize, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ListAiProvidersQuery { Page = page ?? 1, PageSize = pageSize ?? 20 }, ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("List configured AI APIs for the current tenant (API keys masked)")
            .Produces<PagedResult<AiProviderResponse>>(StatusCodes.Status200OK);

        group.MapGet("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new GetAiProviderQuery(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TechnicianOrAbove)
            .WithSummary("Get a configured AI provider")
            .Produces<AiProviderResponse>(StatusCodes.Status200OK);

        group.MapPost("/", async (CreateAiProviderRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(
                new CreateAiProviderCommand(req.Name, req.ProviderKind, req.BaseUrl, req.ModelName, req.ApiKey, req.SetActive, req.MaxParallelStores, req.CatalogCacheTtlHours), ct))
                .ToHttp(StatusCodes.Status201Created, p => $"/api/v1/ai-providers/{p.Id}"))
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Register a new AI API configuration (Gemini, OpenAI, OpenCode, or Simulated)")
            .Produces<AiProviderResponse>(StatusCodes.Status201Created);

        group.MapPut("/{id:guid}", async (Guid id, UpdateAiProviderRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(
                new UpdateAiProviderCommand(id, req.Name, req.ProviderKind, req.BaseUrl, req.ModelName, req.ApiKey, req.MaxParallelStores, req.CatalogCacheTtlHours), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Update an AI API configuration")
            .Produces<AiProviderResponse>(StatusCodes.Status200OK);

        group.MapPatch("/{id:guid}/search-settings", async (Guid id, UpdateAiProviderSearchSettingsRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(
                new UpdateAiProviderSearchSettingsCommand(id, req.MaxParallelStores, req.CatalogCacheTtlHours), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.AppAdminOnly)
            .WithSummary("Configure per-provider parallel store concurrency and catalog cache TTL (AppAdmin only)")
            .Produces<AiProviderResponse>(StatusCodes.Status200OK);

        group.MapPost("/{id:guid}/activate", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ActivateAiProviderCommand(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Set this AI provider as the active provider for product lookups")
            .Produces<AiProviderResponse>(StatusCodes.Status200OK);

        group.MapPost("/{id:guid}/check-status", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new CheckAiProviderStatusCommand(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Check live provider health and remaining credits/quota")
            .Produces<AiProviderResponse>(StatusCodes.Status200OK);

        group.MapGet("/{id:guid}/models", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ListAiProviderModelsQuery(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Fetch live available model IDs directly from this AI provider")
            .Produces<IReadOnlyList<string>>(StatusCodes.Status200OK);

        group.MapDelete("/{id:guid}", async (Guid id, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new DeleteAiProviderCommand(id), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove)
            .WithSummary("Soft-delete an AI API configuration")
            .Produces(StatusCodes.Status204NoContent);

        return app;
    }
}
