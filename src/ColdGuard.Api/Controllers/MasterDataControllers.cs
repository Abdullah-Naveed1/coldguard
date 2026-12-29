using ColdGuard.Application.Contracts;
using ColdGuard.Application.Services;
using ColdGuard.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ColdGuard.Api.Controllers;

[ApiController]
[Route("api/regions")]
[Produces("application/json")]
public sealed class RegionsController(LocationService locations) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Policies.Staff)]
    public Task<IReadOnlyList<RegionDto>> List(CancellationToken ct) => locations.ListRegionsAsync(ct);

    [HttpPost]
    [Authorize(Policy = Policies.Admin)]
    [ProducesResponseType<RegionDto>(201)]
    public async Task<ActionResult<RegionDto>> Create(CreateRegionRequest request, CancellationToken ct)
    {
        var region = await locations.CreateRegionAsync(request, ct);
        return Created($"/api/regions/{region.Id}", region);
    }
}

/// <summary>Cities with cold rooms. Weather is fetched per location, shared by all its rooms.</summary>
[ApiController]
[Route("api/locations")]
[Produces("application/json")]
public sealed class LocationsController(LocationService locations, WeatherQueryService weather) : ControllerBase
{
    /// <summary>Locations visible to you, each with the health of its weather feed.</summary>
    [HttpGet]
    [Authorize(Policy = Policies.AlertReader)]
    public Task<IReadOnlyList<LocationDto>> List([FromQuery] bool includeInactive, CancellationToken ct) =>
        locations.ListAsync(includeInactive, ct);

    [HttpGet("{id:int}")]
    [Authorize(Policy = Policies.AlertReader)]
    public Task<LocationDto> Get(int id, CancellationToken ct) => locations.GetAsync(id, ct);

    /// <summary>Add a location. TimeZone must be an IANA id such as "Asia/Karachi"; it is used for display only.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.Admin)]
    [ProducesResponseType<LocationDto>(201)]
    public async Task<ActionResult<LocationDto>> Create(UpsertLocationRequest request, CancellationToken ct)
    {
        var location = await locations.CreateAsync(request, ct);
        return Created($"/api/locations/{location.Id}", location);
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public Task<LocationDto> Update(int id, UpsertLocationRequest request, CancellationToken ct) => locations.UpdateAsync(id, request, ct);

    /// <summary>Stored weather for a location: observations and every forecast revision we fetched. Times are UTC, with local time alongside.</summary>
    [HttpGet("{id:int}/weather")]
    [Authorize(Policy = Policies.AlertReader)]
    public Task<PagedResult<WeatherReadingDto>> Weather(int id, [FromQuery] ReadingKind? kind, [FromQuery] DateTime? fromUtc,
        [FromQuery] DateTime? toUtc, [FromQuery] int page = 1, [FromQuery] int pageSize = 100, CancellationToken ct = default) =>
        weather.ListAsync(id, kind, fromUtc, toUtc, page, pageSize, ct);
}

[ApiController]
[Route("api/products")]
[Produces("application/json")]
public sealed class ProductsController(ProductService products) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Policies.Staff)]
    public Task<IReadOnlyList<ProductDto>> List([FromQuery] bool includeInactive, CancellationToken ct) => products.ListAsync(includeInactive, ct);

    [HttpGet("{id:int}")]
    [Authorize(Policy = Policies.Staff)]
    public Task<ProductDto> Get(int id, CancellationToken ct) => products.GetAsync(id, ct);

    /// <summary>Create a product with the storage conditions it demands. Humidity limits are optional.</summary>
    [HttpPost]
    [Authorize(Policy = Policies.Admin)]
    [ProducesResponseType<ProductDto>(201)]
    public async Task<ActionResult<ProductDto>> Create(UpsertProductRequest request, CancellationToken ct)
    {
        var product = await products.CreateAsync(request, ct);
        return Created($"/api/products/{product.Id}", product);
    }

    [HttpPut("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public Task<ProductDto> Update(int id, UpsertProductRequest request, CancellationToken ct) => products.UpdateAsync(id, request, ct);
}

/// <summary>The alerting rules. Thresholds are data, so they can be tuned without a release.</summary>
[ApiController]
[Route("api/alert-rules")]
[Produces("application/json")]
public sealed class AlertRulesController(AlertRuleService rules) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = Policies.AlertReader)]
    public Task<IReadOnlyList<AlertRuleDto>> List(CancellationToken ct) => rules.ListAsync(ct);

    /// <summary>Tune a rule's margin, horizon, severity or switch it off.</summary>
    [HttpPut("{id:int}")]
    [Authorize(Policy = Policies.Admin)]
    public Task<AlertRuleDto> Update(int id, UpdateAlertRuleRequest request, CancellationToken ct) => rules.UpdateAsync(id, request, ct);
}
