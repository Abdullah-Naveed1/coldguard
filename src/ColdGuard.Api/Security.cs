using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using ColdGuard.Application.Abstractions;
using ColdGuard.Domain;
using ColdGuard.Infrastructure;

namespace ColdGuard.Api;

/// <summary>Reads the signed-in user from the validated JWT. Registered as scoped.</summary>
public sealed class HttpCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    public bool IsAuthenticated => Principal?.Identity?.IsAuthenticated == true;

    public int UserId => int.TryParse(Principal?.FindFirstValue(JwtRegisteredClaimNames.Sub) ?? Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)
        ? id
        : throw new InvalidOperationException("Authenticated principal has no subject claim.");

    public Role Role => Enum.TryParse<Role>(Principal?.FindFirstValue(ClaimTypes.Role), out var r)
        ? r
        : throw new InvalidOperationException("Authenticated principal has no role claim.");

    public int? RegionId => int.TryParse(Principal?.FindFirstValue(JwtOptions.Claims.Region), out var id) ? id : null;
}

/// <summary>
/// Endpoint-level authorisation: which roles may call an endpoint at all. Row-level checks
/// (which rooms / which region) happen in the application layer through AccessScope.
/// </summary>
public static class Policies
{
    public const string Admin = nameof(Admin);
    /// <summary>Administrator, RegionalManager.</summary>
    public const string Manager = nameof(Manager);
    /// <summary>Administrator, RegionalManager, RoomOperator - people working with rooms.</summary>
    public const string Staff = nameof(Staff);
    /// <summary>Staff plus the read-only Integration role.</summary>
    public const string AlertReader = nameof(AlertReader);

    public static void Configure(Microsoft.AspNetCore.Authorization.AuthorizationOptions o)
    {
        o.AddPolicy(Admin, p => p.RequireRole(nameof(Role.Administrator)));
        o.AddPolicy(Manager, p => p.RequireRole(nameof(Role.Administrator), nameof(Role.RegionalManager)));
        o.AddPolicy(Staff, p => p.RequireRole(nameof(Role.Administrator), nameof(Role.RegionalManager), nameof(Role.RoomOperator)));
        o.AddPolicy(AlertReader, p => p.RequireRole(nameof(Role.Administrator), nameof(Role.RegionalManager), nameof(Role.RoomOperator), nameof(Role.Integration)));
        // Anything not explicitly marked still requires a signed-in user.
        o.FallbackPolicy = new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
    }
}
