using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;

namespace ColdGuard.Application.Services;

public sealed class AuthService(IUserRepository users, IPasswordHasher hasher, ITokenService tokens)
{
    public async Task<LoginResponse> LoginAsync(LoginRequest request, CancellationToken ct)
    {
        var user = await users.GetByUsernameAsync(request.Username.Trim().ToLowerInvariant(), ct);

        // Same error for "no such user", "wrong password" and "disabled" so the endpoint
        // does not tell an attacker which usernames exist.
        if (user is null || !user.IsActive || !hasher.Verify(user.PasswordHash, request.Password))
            throw new InvalidCredentialsException();

        var (token, expires) = tokens.Issue(user);
        var rooms = await users.GetAssignedRoomIdsAsync(user.Id, ct);
        return new LoginResponse(token, expires, "Bearer", user.ToDto(rooms));
    }

    public async Task<UserDto> MeAsync(int userId, CancellationToken ct)
    {
        var user = await users.GetAsync(userId, ct) ?? throw new NotFoundException("User", userId);
        return user.ToDto(await users.GetAssignedRoomIdsAsync(user.Id, ct));
    }
}

public sealed class UserService(
    IUserRepository users,
    IRegionRepository regions,
    IRoomRepository rooms,
    IPasswordHasher hasher,
    IUnitOfWork uow,
    IClock clock)
{
    public async Task<IReadOnlyList<UserDto>> ListAsync(CancellationToken ct)
    {
        var list = await users.ListAsync(ct);
        var result = new List<UserDto>(list.Count);
        foreach (var u in list) result.Add(u.ToDto(await users.GetAssignedRoomIdsAsync(u.Id, ct)));
        return result;
    }

    public async Task<UserDto> CreateAsync(CreateUserRequest request, CancellationToken ct)
    {
        var username = request.Username.Trim().ToLowerInvariant();
        if (await users.GetByUsernameAsync(username, ct) is not null)
            throw new ConflictException($"Username '{username}' is already taken.");
        await ValidateRegionAsync(request.Role, request.RegionId, ct);

        var user = new User
        {
            Username = username,
            DisplayName = request.DisplayName.Trim(),
            PasswordHash = hasher.Hash(request.Password),
            Role = request.Role,
            RegionId = request.Role == Role.RegionalManager ? request.RegionId : null,
            IsActive = true,
            CreatedAt = clock.UtcNow
        };
        user.Id = await users.CreateAsync(user, ct);
        return user.ToDto(Array.Empty<int>());
    }

    public async Task<UserDto> UpdateAsync(int id, UpdateUserRequest request, int actingUserId, CancellationToken ct)
    {
        var user = await users.GetAsync(id, ct) ?? throw new NotFoundException("User", id);
        if (id == actingUserId && (!request.IsActive || request.Role != Role.Administrator))
            throw new ConflictException("You cannot deactivate or demote your own account.");
        await ValidateRegionAsync(request.Role, request.RegionId, ct);

        user.DisplayName = request.DisplayName.Trim();
        user.Role = request.Role;
        user.RegionId = request.Role == Role.RegionalManager ? request.RegionId : null;
        user.IsActive = request.IsActive;

        await using var tx = await uow.BeginAsync(ct);
        await users.UpdateAsync(user, ct);
        if (user.Role != Role.RoomOperator) await users.SetAssignedRoomsAsync(user.Id, Array.Empty<int>(), ct);
        await tx.CommitAsync(ct);
        return user.ToDto(await users.GetAssignedRoomIdsAsync(user.Id, ct));
    }

    public async Task<UserDto> AssignRoomsAsync(int id, AssignRoomsRequest request, CancellationToken ct)
    {
        var user = await users.GetAsync(id, ct) ?? throw new NotFoundException("User", id);
        if (user.Role != Role.RoomOperator)
            throw new ConflictException("Only room operators are assigned to rooms; managers see their whole region.");

        var distinct = request.RoomIds.Distinct().ToList();
        foreach (var roomId in distinct)
            if (await rooms.GetAsync(roomId, ct) is null) throw new NotFoundException("Room", roomId);

        await using var tx = await uow.BeginAsync(ct);
        await users.SetAssignedRoomsAsync(id, distinct, ct);
        await tx.CommitAsync(ct);
        return user.ToDto(distinct);
    }

    private async Task ValidateRegionAsync(Role role, int? regionId, CancellationToken ct)
    {
        if (role != Role.RegionalManager) return;
        if (regionId is null) throw new ValidationException("regionId", "A regional manager must belong to a region.");
        if (await regions.GetAsync(regionId.Value, ct) is null) throw new NotFoundException("Region", regionId.Value);
    }
}
