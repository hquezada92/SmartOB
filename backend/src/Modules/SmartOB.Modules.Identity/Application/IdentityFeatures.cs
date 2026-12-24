using FluentValidation;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SmartOB.Infrastructure.Identity;
using SmartOB.Infrastructure.Persistence;
using SmartOB.SharedKernel.Abstractions;
using SmartOB.SharedKernel.Common.Paging;
using SmartOB.SharedKernel.Common.Results;
using SmartOB.SharedKernel.Cqrs;
using SmartOB.SharedKernel.Security;

namespace SmartOB.Modules.Identity.Application;

public sealed record AuthTokenResponse(
    string AccessToken,
    DateTimeOffset AccessTokenExpiresAt,
    string RefreshToken,
    DateTimeOffset RefreshTokenExpiresAt,
    Guid UserId,
    string Email,
    string FullName,
    Guid? TenantId,
    IReadOnlyList<string> Roles);

public sealed record UserProfileResponse(
    Guid Id,
    string Email,
    string FullName,
    Guid? TenantId,
    bool IsActive,
    IReadOnlyList<string> Roles,
    DateTimeOffset CreatedAt);

public sealed record LoginCommand(string Email, string Password) : IRequest<Result<AuthTokenResponse>>;

internal sealed class LoginValidator : AbstractValidator<LoginCommand>
{
    public LoginValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(256);
    }
}

internal sealed class LoginHandler : IRequestHandler<LoginCommand, Result<AuthTokenResponse>>
{
    private const string InvalidCredentialsMessage = "Invalid email or password.";

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SmartObDbContext _db;
    private readonly IJwtTokenService _jwt;
    private readonly IAuditLogger _audit;

    public LoginHandler(
        UserManager<ApplicationUser> userManager,
        SmartObDbContext db,
        IJwtTokenService jwt,
        IAuditLogger audit)
    {
        _userManager = userManager;
        _db = db;
        _jwt = jwt;
        _audit = audit;
    }

    public async Task<Result<AuthTokenResponse>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var user = await _userManager.FindByEmailAsync(request.Email.Trim());
        if (user is null)
        {
            await _audit.LogAsync(new AuditEvent("Auth.LoginFailed", "ApplicationUser", "unknown", null, "reason=unknown"), cancellationToken);
            return Result.Failure<AuthTokenResponse>("invalid_credentials", InvalidCredentialsMessage);
        }

        if (!user.IsActive)
        {
            await _audit.LogAsync(new AuditEvent("Auth.LoginFailed", "ApplicationUser", user.Id.ToString(), user.TenantId, "reason=inactive"), cancellationToken);
            return Result.Failure<AuthTokenResponse>("invalid_credentials", InvalidCredentialsMessage);
        }

        if (await _userManager.IsLockedOutAsync(user))
        {
            await _audit.LogAsync(new AuditEvent("Auth.LoginFailed", "ApplicationUser", user.Id.ToString(), user.TenantId, "reason=locked_out"), cancellationToken);
            return Result.Failure<AuthTokenResponse>("invalid_credentials", InvalidCredentialsMessage);
        }

        var passwordValid = await _userManager.CheckPasswordAsync(user, request.Password);
        if (!passwordValid)
        {
            await _userManager.AccessFailedAsync(user);
            var isNowLocked = await _userManager.IsLockedOutAsync(user);
            var reason = isNowLocked ? "reason=invalid_password_locked" : "reason=invalid_password";
            await _audit.LogAsync(new AuditEvent("Auth.LoginFailed", "ApplicationUser", user.Id.ToString(), user.TenantId, reason), cancellationToken);
            return Result.Failure<AuthTokenResponse>("invalid_credentials", InvalidCredentialsMessage);
        }

        await _userManager.ResetAccessFailedCountAsync(user);
        var roles = (await _userManager.GetRolesAsync(user)).ToArray();

        var (accessToken, accessExp) = _jwt.CreateAccessToken(user, roles);
        var (refreshPlain, refreshHash, refreshExp) = _jwt.CreateRefreshToken();

        _db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TenantId = user.TenantId,
            TokenHash = refreshHash,
            ExpiresAt = refreshExp,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await _db.SaveChangesAsync(cancellationToken);

        await _audit.LogAsync(new AuditEvent("Auth.LoginSucceeded", "ApplicationUser", user.Id.ToString(), user.TenantId), cancellationToken);

        return Result.Success(new AuthTokenResponse(
            accessToken,
            accessExp,
            refreshPlain,
            refreshExp,
            user.Id,
            user.Email ?? string.Empty,
            user.FullName,
            user.TenantId,
            roles));
    }
}

public sealed record RefreshTokenCommand(string RefreshToken) : IRequest<Result<AuthTokenResponse>>;

internal sealed class RefreshTokenValidator : AbstractValidator<RefreshTokenCommand>
{
    public RefreshTokenValidator()
    {
        RuleFor(x => x.RefreshToken).NotEmpty().MaximumLength(512);
    }
}

internal sealed class RefreshTokenHandler : IRequestHandler<RefreshTokenCommand, Result<AuthTokenResponse>>
{
    private readonly SmartObDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IJwtTokenService _jwt;
    private readonly IAuditLogger _audit;

    public RefreshTokenHandler(
        SmartObDbContext db,
        UserManager<ApplicationUser> userManager,
        IJwtTokenService jwt,
        IAuditLogger audit)
    {
        _db = db;
        _userManager = userManager;
        _jwt = jwt;
        _audit = audit;
    }

    public async Task<Result<AuthTokenResponse>> Handle(RefreshTokenCommand request, CancellationToken cancellationToken)
    {
        var hash = _jwt.HashRefreshToken(request.RefreshToken);
        var existing = await _db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
        if (existing is null || !existing.IsActive)
        {
            return Result.Failure<AuthTokenResponse>("unauthorized", "Invalid or expired refresh token.");
        }

        var user = await _userManager.FindByIdAsync(existing.UserId.ToString());
        if (user is null || !user.IsActive || await _userManager.IsLockedOutAsync(user))
        {
            existing.RevokedAt = DateTimeOffset.UtcNow;
            await _db.SaveChangesAsync(cancellationToken);
            return Result.Failure<AuthTokenResponse>("unauthorized", "Account is unavailable.");
        }

        var roles = (await _userManager.GetRolesAsync(user)).ToArray();
        var (accessToken, accessExp) = _jwt.CreateAccessToken(user, roles);
        var (newPlain, newHash, newExp) = _jwt.CreateRefreshToken();

        existing.RevokedAt = DateTimeOffset.UtcNow;
        existing.ReplacedByHash = newHash;

        _db.RefreshTokens.Add(new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TenantId = user.TenantId,
            TokenHash = newHash,
            ExpiresAt = newExp,
            CreatedAt = DateTimeOffset.UtcNow,
        });
        await _db.SaveChangesAsync(cancellationToken);

        await _audit.LogAsync(new AuditEvent("Auth.TokenRefreshed", "ApplicationUser", user.Id.ToString(), user.TenantId), cancellationToken);

        return Result.Success(new AuthTokenResponse(
            accessToken,
            accessExp,
            newPlain,
            newExp,
            user.Id,
            user.Email ?? string.Empty,
            user.FullName,
            user.TenantId,
            roles));
    }
}

public sealed record LogoutCommand(string RefreshToken) : IRequest<Result>;

internal sealed class LogoutHandler : IRequestHandler<LogoutCommand, Result>
{
    private readonly SmartObDbContext _db;
    private readonly IJwtTokenService _jwt;
    private readonly ICurrentUser _currentUser;
    private readonly ITenantContext _tenantContext;
    private readonly IAuditLogger _audit;

    public LogoutHandler(
        SmartObDbContext db,
        IJwtTokenService jwt,
        ICurrentUser currentUser,
        ITenantContext tenantContext,
        IAuditLogger audit)
    {
        _db = db;
        _jwt = jwt;
        _currentUser = currentUser;
        _tenantContext = tenantContext;
        _audit = audit;
    }

    public async Task<Result> Handle(LogoutCommand request, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(request.RefreshToken))
        {
            var hash = _jwt.HashRefreshToken(request.RefreshToken);
            var token = await _db.RefreshTokens.FirstOrDefaultAsync(t => t.TokenHash == hash, cancellationToken);
            if (token is not null && token.RevokedAt is null)
            {
                token.RevokedAt = DateTimeOffset.UtcNow;
                await _db.SaveChangesAsync(cancellationToken);
            }
        }

        await _audit.LogAsync(
            new AuditEvent("Auth.LoggedOut", "ApplicationUser", _currentUser.UserId ?? "unknown", _tenantContext.TenantId),
            cancellationToken);

        return Result.Success();
    }
}

public sealed record GetCurrentUserQuery : IRequest<Result<UserProfileResponse>>;

internal sealed class GetCurrentUserHandler : IRequestHandler<GetCurrentUserQuery, Result<UserProfileResponse>>
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ICurrentUser _currentUser;

    public GetCurrentUserHandler(UserManager<ApplicationUser> userManager, ICurrentUser currentUser)
    {
        _userManager = userManager;
        _currentUser = currentUser;
    }

    public async Task<Result<UserProfileResponse>> Handle(GetCurrentUserQuery request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_currentUser.UserId))
        {
            return Result.Failure<UserProfileResponse>("unauthorized", "User is not authenticated.");
        }

        var user = await _userManager.FindByIdAsync(_currentUser.UserId);
        if (user is null)
        {
            return Result.Failure<UserProfileResponse>("not_found", "User not found.");
        }

        var roles = (await _userManager.GetRolesAsync(user)).ToArray();
        return Result.Success(new UserProfileResponse(
            user.Id, user.Email ?? string.Empty, user.FullName, user.TenantId, user.IsActive, roles, user.CreatedAt));
    }
}

public sealed record ListUsersQuery(Guid? TenantIdFilter = null) : PagedQuery, IRequest<Result<PagedResult<UserProfileResponse>>>;

internal sealed class ListUsersHandler : IRequestHandler<ListUsersQuery, Result<PagedResult<UserProfileResponse>>>
{
    private readonly SmartObDbContext _db;
    private readonly ITenantContext _tenantContext;
    private readonly UserManager<ApplicationUser> _userManager;

    public ListUsersHandler(
        SmartObDbContext db,
        ITenantContext tenantContext,
        UserManager<ApplicationUser> userManager)
    {
        _db = db;
        _tenantContext = tenantContext;
        _userManager = userManager;
    }

    public async Task<Result<PagedResult<UserProfileResponse>>> Handle(ListUsersQuery request, CancellationToken cancellationToken)
    {
        var query = _db.Users.AsNoTracking();

        if (_tenantContext.IgnoreTenantFilter)
        {
            if (request.TenantIdFilter.HasValue)
            {
                query = query.Where(u => u.TenantId == request.TenantIdFilter.Value);
            }
        }
        else if (_tenantContext.TenantId is { } tenantId)
        {
            query = query.Where(u => u.TenantId == tenantId);
        }
        else
        {
            return Result.Failure<PagedResult<UserProfileResponse>>("forbidden", "Tenant scope required.");
        }

        var ordered = query.OrderBy(u => u.FullName).ThenBy(u => u.Email);
        var total = await ordered.CountAsync(cancellationToken);
        var users = await ordered
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToListAsync(cancellationToken);

        var responses = new List<UserProfileResponse>(users.Count);
        foreach (var user in users)
        {
            var roles = (await _userManager.GetRolesAsync(user)).ToArray();
            responses.Add(new UserProfileResponse(
                user.Id, user.Email ?? string.Empty, user.FullName, user.TenantId, user.IsActive, roles, user.CreatedAt));
        }

        return Result.Success(new PagedResult<UserProfileResponse>(responses, request.Page, request.PageSize, total));
    }
}

public sealed record CreateUserCommand(
    string Email,
    string FullName,
    string Password,
    string Role,
    Guid? TenantId = null) : IRequest<Result<UserProfileResponse>>;

internal sealed class CreateUserValidator : AbstractValidator<CreateUserCommand>
{
    public CreateUserValidator()
    {
        RuleFor(x => x.Email).NotEmpty().EmailAddress().MaximumLength(256);
        RuleFor(x => x.FullName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Password).NotEmpty().MinimumLength(8).MaximumLength(128);
        RuleFor(x => x.Role).NotEmpty().Must(r => SmartObRoles.All.Contains(r))
            .WithMessage($"Role must be one of: {string.Join(", ", SmartObRoles.All)}.");
    }
}

internal sealed class CreateUserHandler : IRequestHandler<CreateUserCommand, Result<UserProfileResponse>>
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ITenantContext _tenantContext;
    private readonly ICurrentUser _currentUser;
    private readonly IAuditLogger _audit;

    public CreateUserHandler(
        UserManager<ApplicationUser> userManager,
        ITenantContext tenantContext,
        ICurrentUser currentUser,
        IAuditLogger audit)
    {
        _userManager = userManager;
        _tenantContext = tenantContext;
        _currentUser = currentUser;
        _audit = audit;
    }

    public async Task<Result<UserProfileResponse>> Handle(CreateUserCommand request, CancellationToken cancellationToken)
    {
        var isAppAdmin = _currentUser.IsInRole(SmartObRoles.AppAdmin);
        if (!isAppAdmin && string.Equals(request.Role, SmartObRoles.AppAdmin, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<UserProfileResponse>("forbidden", "Only AppAdmin may assign the AppAdmin role.");
        }

        Guid? targetTenantId;
        if (isAppAdmin)
        {
            targetTenantId = string.Equals(request.Role, SmartObRoles.AppAdmin, StringComparison.OrdinalIgnoreCase)
                ? null
                : request.TenantId ?? _tenantContext.TenantId;
        }
        else
        {
            if (_tenantContext.TenantId is not { } currentTenantId)
            {
                return Result.Failure<UserProfileResponse>("forbidden", "Tenant context is required.");
            }

            if (request.TenantId.HasValue && request.TenantId.Value != currentTenantId)
            {
                return Result.Failure<UserProfileResponse>("forbidden", "Cannot create users in another tenant.");
            }

            targetTenantId = currentTenantId;
        }

        if (!string.Equals(request.Role, SmartObRoles.AppAdmin, StringComparison.OrdinalIgnoreCase) && targetTenantId is null)
        {
            return Result.Failure<UserProfileResponse>("validation_error", "TenantId is required for tenant-scoped roles.");
        }

        var normalizedEmail = request.Email.Trim();
        if (await _userManager.FindByEmailAsync(normalizedEmail) is not null)
        {
            return Result.Failure<UserProfileResponse>("conflict", "A user with that email already exists.");
        }

        var user = new ApplicationUser
        {
            Id = Guid.NewGuid(),
            UserName = normalizedEmail,
            Email = normalizedEmail,
            EmailConfirmed = true,
            FullName = request.FullName.Trim(),
            TenantId = targetTenantId,
            IsActive = true,
            CreatedAt = DateTimeOffset.UtcNow,
        };

        var createResult = await _userManager.CreateAsync(user, request.Password);
        if (!createResult.Succeeded)
        {
            var errors = createResult.Errors.Select(e => new ResultError(e.Code, e.Description));
            return Result.Failure<UserProfileResponse>(errors);
        }

        await _userManager.AddToRoleAsync(user, request.Role);
        await _audit.LogAsync(
            new AuditEvent("User.Created", "ApplicationUser", user.Id.ToString(), user.TenantId, $"role={request.Role}"),
            cancellationToken);

        return Result.Success(new UserProfileResponse(
            user.Id, user.Email, user.FullName, user.TenantId, user.IsActive, [request.Role], user.CreatedAt));
    }
}

public sealed record SetUserStatusCommand(Guid UserId, bool IsActive) : IRequest<Result<UserProfileResponse>>;

internal sealed class SetUserStatusHandler : IRequestHandler<SetUserStatusCommand, Result<UserProfileResponse>>
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ITenantContext _tenantContext;
    private readonly IAuditLogger _audit;

    public SetUserStatusHandler(
        UserManager<ApplicationUser> userManager,
        ITenantContext tenantContext,
        IAuditLogger audit)
    {
        _userManager = userManager;
        _tenantContext = tenantContext;
        _audit = audit;
    }

    public async Task<Result<UserProfileResponse>> Handle(SetUserStatusCommand request, CancellationToken cancellationToken)
    {
        var user = await _userManager.FindByIdAsync(request.UserId.ToString());
        if (user is null)
        {
            return Result.Failure<UserProfileResponse>("not_found", "User not found.");
        }

        if (!_tenantContext.IgnoreTenantFilter && user.TenantId != _tenantContext.TenantId)
        {
            return Result.Failure<UserProfileResponse>("not_found", "User not found.");
        }

        user.IsActive = request.IsActive;
        await _userManager.UpdateAsync(user);
        await _audit.LogAsync(
            new AuditEvent("User.StatusChanged", "ApplicationUser", user.Id.ToString(), user.TenantId, $"isActive={user.IsActive}"),
            cancellationToken);

        var roles = (await _userManager.GetRolesAsync(user)).ToArray();
        return Result.Success(new UserProfileResponse(
            user.Id, user.Email ?? string.Empty, user.FullName, user.TenantId, user.IsActive, roles, user.CreatedAt));
    }
}
