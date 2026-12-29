using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Domain.Rules;

namespace ColdGuard.Application.Services;

public sealed class RoomService(
    IRoomRepository rooms,
    ILocationRepository locations,
    IRequirementRepository requirements,
    IStockRepository stock,
    IProductRepository products,
    IAccessScopeProvider scopes,
    IClock clock)
{
    public async Task<IReadOnlyList<RoomDto>> ListAsync(int? locationId, RoomStatus? status, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var list = await rooms.ListAsync(scope.Filter, locationId, status, ct);
        var current = await requirements.GetInForceForRoomsAsync(list.Select(r => r.Id).ToList(), clock.UtcNow, ct);
        return list.Select(r => r.ToDto(current.GetValueOrDefault(r.Id))).ToList();
    }

    public async Task<RoomDto> GetAsync(int id, CancellationToken ct)
    {
        var room = await GetVisibleAsync(id, ct);
        return room.ToDto(await requirements.GetInForceAsync(id, clock.UtcNow, ct));
    }

    public async Task<RoomDto> CreateAsync(CreateRoomRequest request, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var location = await locations.GetAsync(request.LocationId, ct) ?? throw new NotFoundException("Location", request.LocationId);
        if (scope.Role == Role.RegionalManager && scope.RegionId != location.RegionId)
            throw new ForbiddenException("You can only create rooms in your own region.");
        if (await rooms.CodeExistsAsync(request.Code, null, ct))
            throw new ConflictException($"Room code '{request.Code}' is already used.");

        var now = clock.UtcNow;
        var id = await rooms.CreateAsync(new StorageRoom
        {
            LocationId = request.LocationId,
            Code = request.Code,
            Name = request.Name.Trim(),
            CapacityM3 = request.CapacityM3,
            // A new room has no requirement yet, so it cannot be evaluated or stocked; start it in Maintenance.
            Status = RoomStatus.Maintenance,
            HeatBufferC = request.HeatBufferC,
            ColdBufferC = request.ColdBufferC,
            HumidityBufferPct = request.HumidityBufferPct,
            CreatedAt = now,
            UpdatedAt = now
        }, ct);
        return await GetAsync(id, ct);
    }

    public async Task<RoomDto> UpdateAsync(int id, UpdateRoomRequest request, CancellationToken ct)
    {
        var view = await GetVisibleAsync(id, ct);
        var used = await UsedVolumeAsync(id, ct);
        if (request.CapacityM3 < used)
            throw new ConflictException($"Capacity {request.CapacityM3} m³ is below the {used} m³ currently in use.");

        var room = view.ToEntity();
        room.Name = request.Name.Trim();
        room.CapacityM3 = request.CapacityM3;
        room.HeatBufferC = request.HeatBufferC;
        room.ColdBufferC = request.ColdBufferC;
        room.HumidityBufferPct = request.HumidityBufferPct;
        room.UpdatedAt = clock.UtcNow;
        await rooms.UpdateAsync(room, ct);
        return await GetAsync(id, ct);
    }

    public async Task<RoomDto> ChangeStatusAsync(int id, ChangeRoomStatusRequest request, CancellationToken ct)
    {
        var view = await GetVisibleAsync(id, ct);
        if (view.Status == RoomStatus.Decommissioned)
            throw new ConflictException("A decommissioned room cannot be brought back; create a new room.");
        if (request.Status == RoomStatus.Decommissioned && await UsedVolumeAsync(id, ct) > 0)
            throw new ConflictException("Move all stock out before decommissioning the room.");
        if (request.Status == RoomStatus.Active && await requirements.GetInForceAsync(id, clock.UtcNow, ct) is null)
            throw new ConflictException("Set a storage requirement before activating the room.");

        var room = view.ToEntity();
        room.Status = request.Status;
        room.UpdatedAt = clock.UtcNow;
        await rooms.UpdateAsync(room, ct);
        return await GetAsync(id, ct);
    }

    public async Task<IReadOnlyList<RequirementDto>> ListRequirementsAsync(int roomId, CancellationToken ct)
    {
        await GetVisibleAsync(roomId, ct);
        return (await requirements.ListForRoomAsync(roomId, ct)).Select(r => r.ToDto()).ToList();
    }

    /// <summary>
    /// Requirements are never edited. A change is a new row with its own effective date, so we can always
    /// answer "what limits applied on the night of …" for an audit.
    /// </summary>
    public async Task<RequirementDto> AddRequirementAsync(int roomId, AddRequirementRequest request, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        await GetVisibleAsync(roomId, ct);

        var errors = new Dictionary<string, string[]>();
        if (request.MinTempC >= request.MaxTempC) errors["maxTempC"] = new[] { "Maximum temperature must be greater than minimum." };
        if (request.MinHumidityPct >= request.MaxHumidityPct) errors["maxHumidityPct"] = new[] { "Maximum humidity must be greater than minimum." };
        var now = clock.UtcNow;
        var effective = request.EffectiveFromUtc is null ? now : TimeZones.AsUtc(request.EffectiveFromUtc.Value);
        if (effective < now.AddMinutes(-1)) errors["effectiveFromUtc"] = new[] { "A requirement cannot start in the past; history is not rewritten." };
        if (errors.Count > 0) throw new ValidationException(errors);

        var requirement = new RoomRequirement
        {
            RoomId = roomId,
            MinTempC = request.MinTempC,
            MaxTempC = request.MaxTempC,
            MinHumidityPct = request.MinHumidityPct,
            MaxHumidityPct = request.MaxHumidityPct,
            EffectiveFrom = effective,
            CreatedBy = scope.UserId,
            CreatedAt = now
        };

        // Refuse a requirement that the products already in the room cannot live with.
        var stored = await StoredProductsAsync(roomId, ct);
        var envelope = StorageEnvelope.Compute(requirement, stored);
        if (envelope.IsEmpty)
            throw new ConflictException(
                $"Products currently stored ({string.Join(", ", stored.Select(p => p.Sku))}) cannot be kept within the new requirement. Move them out first.");

        requirement.Id = await requirements.AddAsync(requirement, ct);
        return requirement.ToDto();
    }

    internal async Task<RoomView> GetVisibleAsync(int id, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var room = await rooms.GetAsync(id, ct) ?? throw new NotFoundException("Room", id);
        scope.EnsureRoom(room.Id, room.RegionId);
        return room;
    }

    private async Task<decimal> UsedVolumeAsync(int roomId, CancellationToken ct) =>
        (await stock.GetBalancesAsync(roomId, clock.UtcNow, ct)).Sum(b => b.Quantity * b.VolumePerUnitM3);

    private async Task<IReadOnlyList<Product>> StoredProductsAsync(int roomId, CancellationToken ct)
    {
        var ids = (await stock.GetBalancesAsync(roomId, clock.UtcNow, ct)).Where(b => b.Quantity > 0).Select(b => b.ProductId).ToList();
        return ids.Count == 0 ? Array.Empty<Product>() : await products.GetManyAsync(ids, ct);
    }
}

public sealed class StockService(
    IRoomRepository rooms,
    IRequirementRepository requirements,
    IStockRepository stock,
    IProductRepository products,
    IAccessScopeProvider scopes,
    IUnitOfWork uow,
    IClock clock)
{
    /// <summary>
    /// Records one movement. Current stock is never stored, only derived, so every rule below
    /// is checked against the sum of movements inside a transaction that holds a lock on the room.
    /// </summary>
    public async Task<MovementDto> RecordAsync(int roomId, RecordMovementRequest request, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var product = await products.GetAsync(request.ProductId, ct) ?? throw new NotFoundException("Product", request.ProductId);

        await using var tx = await uow.BeginAsync(ct);
        await rooms.LockAsync(roomId, ct);   // two operators booking stock into the same room now queue up here
        var room = await rooms.GetAsync(roomId, ct) ?? throw new NotFoundException("Room", roomId);
        scope.EnsureRoom(room.Id, room.RegionId);

        var now = clock.UtcNow;
        var balances = await stock.GetBalancesAsync(roomId, now, ct);

        if (request.Direction == MovementDirection.In)
        {
            if (room.Status != RoomStatus.Active)
                throw new ConflictException($"Room {room.Code} is {room.Status}; stock can only be received into an Active room.");
            if (!product.IsActive)
                throw new ConflictException($"Product {product.Sku} is inactive.");

            var requirement = await requirements.GetInForceAsync(roomId, now, ct)
                              ?? throw new ConflictException($"Room {room.Code} has no storage requirement in force.");

            var storedIds = balances.Where(b => b.Quantity > 0).Select(b => b.ProductId).ToList();
            var stored = storedIds.Count == 0 ? Array.Empty<Product>() : await products.GetManyAsync(storedIds, ct);
            var envelope = StorageEnvelope.Compute(requirement, stored).With(product);
            if (envelope.IsEmpty)
                throw new ConflictException(
                    $"{product.Sku} needs {product.MinTempC:0.##}–{product.MaxTempC:0.##} °C, which cannot be held together with the room's requirement " +
                    $"({requirement.MinTempC:0.##}–{requirement.MaxTempC:0.##} °C) and the products already stored.");

            var used = balances.Sum(b => b.Quantity * b.VolumePerUnitM3);
            var adding = request.Quantity * product.VolumePerUnitM3;
            if (used + adding > room.CapacityM3)
                throw new ConflictException(
                    $"Not enough space: {used:0.###} m³ used + {adding:0.###} m³ incoming exceeds capacity {room.CapacityM3:0.###} m³.");
        }
        else
        {
            if (room.Status == RoomStatus.Decommissioned)
                throw new ConflictException("The room is decommissioned.");
            var onHand = balances.FirstOrDefault(b => b.ProductId == product.Id)?.Quantity ?? 0;
            if (request.Quantity > onHand)
                throw new ConflictException($"Only {onHand:0.###} {product.UnitOfMeasure} of {product.Sku} is in room {room.Code}.");
        }

        var movement = new StockMovement
        {
            RoomId = roomId,
            ProductId = product.Id,
            Quantity = request.Quantity,
            Direction = request.Direction,
            OccurredAt = now,
            RecordedBy = scope.UserId,
            Reference = request.Reference,
            Note = request.Note
        };
        movement.Id = await stock.AddMovementAsync(movement, ct);
        await tx.CommitAsync(ct);

        return new MovementDto(movement.Id, roomId, product.Id, product.Sku, product.Name, movement.Quantity, movement.Direction,
            movement.OccurredAt, scope.UserId, "", movement.Reference, movement.Note);
    }

    public async Task<RoomStockDto> GetStockAsync(int roomId, DateTime? atUtc, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var room = await rooms.GetAsync(roomId, ct) ?? throw new NotFoundException("Room", roomId);
        scope.EnsureRoom(room.Id, room.RegionId);

        var at = atUtc is null ? clock.UtcNow : TimeZones.AsUtc(atUtc.Value);
        var balances = (await stock.GetBalancesAsync(roomId, at, ct)).Where(b => b.Quantity != 0).ToList();
        var lines = balances.Select(b => new StockLineDto(b.ProductId, b.Sku, b.ProductName, b.UnitOfMeasure, b.Quantity, b.Quantity * b.VolumePerUnitM3)).ToList();
        var used = lines.Sum(l => l.VolumeM3);

        EnvelopeDto? envelope = null;
        var requirement = await requirements.GetInForceAsync(roomId, at, ct);
        if (requirement is not null)
        {
            var stored = balances.Count == 0 ? Array.Empty<Product>() : await products.GetManyAsync(balances.Select(b => b.ProductId).ToList(), ct);
            envelope = StorageEnvelope.Compute(requirement, stored).ToDto();
        }

        return new RoomStockDto(roomId, room.Code, at, lines, used, room.CapacityM3, room.CapacityM3 - used, envelope);
    }

    public async Task<PagedResult<MovementDto>> ListMovementsAsync(int roomId, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var room = await rooms.GetAsync(roomId, ct) ?? throw new NotFoundException("Room", roomId);
        scope.EnsureRoom(room.Id, room.RegionId);
        var (p, size) = Paging.Normalise(page, pageSize);
        var result = await stock.ListMovementsAsync(roomId, fromUtc, toUtc, p, size, ct);
        return new PagedResult<MovementDto>(result.Items.Select(m => m.ToDto()).ToList(), result.Page, result.PageSize, result.TotalCount);
    }
}
