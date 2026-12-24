using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Infrastructure.Tenancy;

public sealed class HttpContextTenantContext : ITenantContext
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpContextTenantContext(IHttpContextAccessor httpContextAccessor) =>
        _httpContextAccessor = httpContextAccessor;

    public Guid? TenantId
    {
        get
        {
            var claim = _httpContextAccessor.HttpContext?.User.FindFirstValue("tenant_id");
            return Guid.TryParse(claim, out var id) ? id : null;
        }
    }

    public bool IgnoreTenantFilter =>
        _httpContextAccessor.HttpContext?.User.IsInRole(SmartObRoles.AppAdmin) == true;
}

public sealed class HttpContextCurrentUser : ICurrentUser
{
    private readonly IHttpContextAccessor _httpContextAccessor;

    public HttpContextCurrentUser(IHttpContextAccessor httpContextAccessor) =>
        _httpContextAccessor = httpContextAccessor;

    private ClaimsPrincipal? User => _httpContextAccessor.HttpContext?.User;

    public string? UserId =>
        User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? User?.FindFirstValue("sub");

    public string? Email =>
        User?.FindFirstValue(ClaimTypes.Email) ?? User?.FindFirstValue("email");

    public bool IsAuthenticated => User?.Identity?.IsAuthenticated == true;

    public IReadOnlyList<string> Roles =>
        User?.FindAll(ClaimTypes.Role).Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray()
        ?? Array.Empty<string>();

    public bool IsInRole(string role) => User?.IsInRole(role) == true;
}

public sealed class SystemTenantContext : ITenantContext
{
    public SystemTenantContext(Guid? tenantId, bool ignoreTenantFilter)
    {
        TenantId = tenantId;
        IgnoreTenantFilter = ignoreTenantFilter;
    }

    public Guid? TenantId { get; }
    public bool IgnoreTenantFilter { get; }
}

public sealed class SystemCurrentUser : ICurrentUser
{
    public SystemCurrentUser(string userId = "system") => UserId = userId;
    public string? UserId { get; }
    public string? Email => null;
    public bool IsAuthenticated => true;
    public IReadOnlyList<string> Roles => Array.Empty<string>();
    public bool IsInRole(string role) => false;
}
