using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ColdGuard.Api.Controllers;

// Controllers only translate HTTP to service calls. No business rules, no SQL.

/// <summary>Sign in and get a bearer token.</summary>
[ApiController]
[Route("api/auth")]
[Produces("application/json")]
public sealed class AuthController(AuthService auth, ICurrentUser currentUser) : ControllerBase
{
    /// <summary>Exchange username and password for a JWT. Paste the token into Swagger's "Authorize" button.</summary>
    /// <remarks>Rate-limited per client IP to slow down password guessing.</remarks>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("login")]
    [ProducesResponseType<LoginResponse>(200)]
    [ProducesResponseType<ProblemDetails>(401)]
    [ProducesResponseType(429)]
    public Task<LoginResponse> Login(LoginRequest request, CancellationToken ct) => auth.LoginAsync(request, ct);

    /// <summary>The signed-in user, with role, region and assigned rooms.</summary>
    [HttpGet("me")]
    public Task<UserDto> Me(CancellationToken ct) => auth.MeAsync(currentUser.UserId, ct);
}

/// <summary>User administration. Administrators only.</summary>
[ApiController]
[Route("api/users")]
[Authorize(Policy = Policies.Admin)]
[Produces("application/json")]
public sealed class UsersController(UserService users, ICurrentUser currentUser) : ControllerBase
{
    [HttpGet]
    public Task<IReadOnlyList<UserDto>> List(CancellationToken ct) => users.ListAsync(ct);

    /// <summary>Create a user. Regional managers must have a region.</summary>
    [HttpPost]
    [ProducesResponseType<UserDto>(201)]
    [ProducesResponseType<ValidationProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<ActionResult<UserDto>> Create(CreateUserRequest request, CancellationToken ct)
    {
        var user = await users.CreateAsync(request, ct);
        return Created($"/api/users/{user.Id}", user);
    }

    /// <summary>Change name, role, region or active flag. Deactivating is how a user is removed; history keeps their name.</summary>
    [HttpPut("{id:int}")]
    public Task<UserDto> Update(int id, UpdateUserRequest request, CancellationToken ct) =>
        users.UpdateAsync(id, request, currentUser.UserId, ct);

    /// <summary>Replace the set of rooms a room operator works in.</summary>
    [HttpPut("{id:int}/rooms")]
    public Task<UserDto> AssignRooms(int id, AssignRoomsRequest request, CancellationToken ct) =>
        users.AssignRoomsAsync(id, request, ct);
}
