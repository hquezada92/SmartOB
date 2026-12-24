using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using SmartOB.Modules.Identity.Application;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Http;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.Identity;

public static class IdentityModule;

public static class IdentityEndpoints
{
    public sealed record LoginRequest(string Email, string Password);
    public sealed record RefreshRequest(string RefreshToken);
    public sealed record LogoutRequest(string RefreshToken);
    public sealed record CreateUserRequest(string Email, string FullName, string Password, string Role, Guid? TenantId = null);
    public sealed record SetUserStatusRequest(bool IsActive);

    public static IEndpointRouteBuilder MapIdentityEndpoints(this IEndpointRouteBuilder app)
    {
        var auth = app.MapGroup("/api/v1/auth").WithTags("Auth");

        auth.MapPost("/login", async (LoginRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new LoginCommand(req.Email, req.Password), ct)).ToHttp())
            .AllowAnonymous()
            .WithSummary("Authenticate with email and password")
            .Produces<AuthTokenResponse>(StatusCodes.Status200OK);

        auth.MapPost("/refresh", async (RefreshRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new RefreshTokenCommand(req.RefreshToken), ct)).ToHttp())
            .AllowAnonymous()
            .WithSummary("Rotate refresh token and obtain a new JWT access token")
            .Produces<AuthTokenResponse>(StatusCodes.Status200OK);

        auth.MapPost("/logout", async (LogoutRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new LogoutCommand(req.RefreshToken), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.AnyAuthenticated)
            .WithSummary("Revoke refresh token and log out")
            .Produces(StatusCodes.Status204NoContent);

        auth.MapGet("/me", async (ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new GetCurrentUserQuery(), ct)).ToHttp())
            .RequireAuthorization(SmartObPolicies.AnyAuthenticated)
            .WithSummary("Get current authenticated user profile")
            .Produces<UserProfileResponse>(StatusCodes.Status200OK);

        var users = app.MapGroup("/api/v1/users")
            .WithTags("Users")
            .RequireAuthorization(SmartObPolicies.TenantAdminOrAbove);

        users.MapGet("/", async (int? page, int? pageSize, Guid? tenantId, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new ListUsersQuery(tenantId) { Page = page ?? 1, PageSize = pageSize ?? 20 }, ct)).ToHttp())
            .WithSummary("List users within tenant scope")
            .Produces<PagedResult<UserProfileResponse>>(StatusCodes.Status200OK);

        users.MapPost("/", async (CreateUserRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new CreateUserCommand(req.Email, req.FullName, req.Password, req.Role, req.TenantId), ct))
                .ToHttp(StatusCodes.Status201Created, u => $"/api/v1/users/{u.Id}"))
            .WithSummary("Create a new user (TenantAdmin or AppAdmin)")
            .Produces<UserProfileResponse>(StatusCodes.Status201Created);

        users.MapPatch("/{id:guid}/status", async (Guid id, SetUserStatusRequest req, ISender sender, CancellationToken ct) =>
            (await sender.SendAsync(new SetUserStatusCommand(id, req.IsActive), ct)).ToHttp())
            .WithSummary("Activate or deactivate a tenant user")
            .Produces<UserProfileResponse>(StatusCodes.Status200OK);

        return app;
    }
}
