using ColdGuard.Application.Contracts;
using ColdGuard.Application.Services;
using ColdGuard.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ColdGuard.Api.Controllers;

/// <summary>Cold rooms, their requirements and their stock.</summary>
[ApiController]
[Route("api/rooms")]
[Produces("application/json")]
public sealed class RoomsController(RoomService rooms, StockService stock) : ControllerBase
{
    /// <summary>Rooms you can see: all (admin), your region (manager) or your assigned rooms (operator).</summary>
    [HttpGet]
    [Authorize(Policy = Policies.Staff)]
    public Task<IReadOnlyList<RoomDto>> List([FromQuery] int? locationId, [FromQuery] RoomStatus? status, CancellationToken ct) =>
        rooms.ListAsync(locationId, status, ct);

    [HttpGet("{id:int}")]
    [Authorize(Policy = Policies.Staff)]
    public Task<RoomDto> Get(int id, CancellationToken ct) => rooms.GetAsync(id, ct);

    /// <summary>Create a room. It starts in Maintenance until a requirement is set and it is activated.</summary>
    /// <remarks>Buffers are the plant's rating: how far beyond the room's own limits the outside air may go before the room is at risk.</remarks>
    [HttpPost]
    [Authorize(Policy = Policies.Manager)]
    [ProducesResponseType<RoomDto>(201)]
    [ProducesResponseType<ProblemDetails>(403)]
    public async Task<ActionResult<RoomDto>> Create(CreateRoomRequest request, CancellationToken ct)
    {
        var room = await rooms.CreateAsync(request, ct);
        return Created($"/api/rooms/{room.Id}", room);
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = Policies.Manager)]
    public Task<RoomDto> Update(int id, UpdateRoomRequest request, CancellationToken ct) => rooms.UpdateAsync(id, request, ct);

    /// <summary>Change operational status (Active, Maintenance, Offline, Decommissioned).</summary>
    [HttpPut("{id:int}/status")]
    [Authorize(Policy = Policies.Manager)]
    public Task<RoomDto> ChangeStatus(int id, ChangeRoomStatusRequest request, CancellationToken ct) => rooms.ChangeStatusAsync(id, request, ct);

    /// <summary>Requirement history, newest first. Requirements are never edited, only superseded.</summary>
    [HttpGet("{id:int}/requirements")]
    [Authorize(Policy = Policies.Staff)]
    public Task<IReadOnlyList<RequirementDto>> Requirements(int id, CancellationToken ct) => rooms.ListRequirementsAsync(id, ct);

    /// <summary>Add a new requirement taking effect now or at a future time.</summary>
    [HttpPost("{id:int}/requirements")]
    [Authorize(Policy = Policies.Manager)]
    [ProducesResponseType<RequirementDto>(201)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<ActionResult<RequirementDto>> AddRequirement(int id, AddRequirementRequest request, CancellationToken ct)
    {
        var requirement = await rooms.AddRequirementAsync(id, request, ct);
        return Created($"/api/rooms/{id}/requirements", requirement);
    }

    /// <summary>Contents of the room at a moment (default now), derived from movements, with the effective storage conditions.</summary>
    [HttpGet("{id:int}/stock")]
    [Authorize(Policy = Policies.Staff)]
    public Task<RoomStockDto> Stock(int id, [FromQuery] DateTime? atUtc, CancellationToken ct) => stock.GetStockAsync(id, atUtc, ct);

    /// <summary>Movement ledger for the room, newest first.</summary>
    [HttpGet("{id:int}/stock-movements")]
    [Authorize(Policy = Policies.Staff)]
    public Task<PagedResult<MovementDto>> Movements(int id, [FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        stock.ListMovementsAsync(id, fromUtc, toUtc, page, pageSize, ct);

    /// <summary>Record stock in or out. Rejected if it would overfill the room, take out more than is there, or mix incompatible products.</summary>
    [HttpPost("{id:int}/stock-movements")]
    [Authorize(Policy = Policies.Staff)]
    [ProducesResponseType<MovementDto>(201)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<ActionResult<MovementDto>> Record(int id, RecordMovementRequest request, CancellationToken ct)
    {
        var movement = await stock.RecordAsync(id, request, ct);
        return Created($"/api/rooms/{id}/stock-movements/{movement.Id}", movement);
    }
}
