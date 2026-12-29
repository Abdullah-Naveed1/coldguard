using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Domain.Rules;
using Microsoft.Extensions.Options;

namespace ColdGuard.Application.Services;

public sealed class LocationService(
    ILocationRepository locations,
    IRegionRepository regions,
    IAccessScopeProvider scopes,
    IClock clock,
    IOptions<AlertingOptions> alerting)
{
    public async Task<IReadOnlyList<RegionDto>> ListRegionsAsync(CancellationToken ct) =>
        (await regions.ListAsync(ct)).Select(r => new RegionDto(r.Id, r.Name)).ToList();

    public async Task<RegionDto> CreateRegionAsync(CreateRegionRequest request, CancellationToken ct)
    {
        if ((await regions.ListAsync(ct)).Any(r => string.Equals(r.Name, request.Name.Trim(), StringComparison.OrdinalIgnoreCase)))
            throw new ConflictException($"Region '{request.Name}' already exists.");
        var id = await regions.CreateAsync(request.Name.Trim(), ct);
        return new RegionDto(id, request.Name.Trim());
    }

    public async Task<IReadOnlyList<LocationDto>> ListAsync(bool includeInactive, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        // Managers: their region. Operators: locations that contain one of their rooms.
        var list = await locations.ListAsync(scope.Filter, includeInactive, ct);
        return list.Select(ToDto).ToList();
    }

    public async Task<LocationDto> GetAsync(int id, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var visible = await locations.ListAsync(scope.Filter, includeInactive: true, ct);
        var view = visible.FirstOrDefault(l => l.Id == id);
        if (view is null)
        {
            _ = await locations.GetAsync(id, ct) ?? throw new NotFoundException("Location", id);
            throw new ForbiddenException("This location is outside your access scope.");
        }
        return ToDto(view);
    }

    public async Task<LocationDto> CreateAsync(UpsertLocationRequest request, CancellationToken ct)
    {
        await ValidateAsync(request, ct);
        var id = await locations.CreateAsync(ToEntity(request, 0), ct);
        return await GetAsync(id, ct);
    }

    public async Task<LocationDto> UpdateAsync(int id, UpsertLocationRequest request, CancellationToken ct)
    {
        _ = await locations.GetAsync(id, ct) ?? throw new NotFoundException("Location", id);
        await ValidateAsync(request, ct);
        await locations.UpdateAsync(ToEntity(request, id), ct);
        return await GetAsync(id, ct);
    }

    private async Task ValidateAsync(UpsertLocationRequest request, CancellationToken ct)
    {
        if (await regions.GetAsync(request.RegionId, ct) is null) throw new NotFoundException("Region", request.RegionId);
        if (!TimeZones.IsValid(request.TimeZone))
            throw new ValidationException("timeZone", $"'{request.TimeZone}' is not a known IANA time zone id (e.g. 'Asia/Karachi').");
    }

    private static Location ToEntity(UpsertLocationRequest r, int id) => new()
    {
        Id = id,
        RegionId = r.RegionId,
        Name = r.Name.Trim(),
        CountryCode = r.CountryCode.ToUpperInvariant(),
        Latitude = Math.Round(r.Latitude, 5),
        Longitude = Math.Round(r.Longitude, 5),
        TimeZone = r.TimeZone,
        ProviderKey = r.ProviderKey,
        IsActive = r.IsActive
    };

    private LocationDto ToDto(LocationView l)
    {
        var staleAfter = TimeSpan.FromMinutes(alerting.Value.StaleAfterMinutes);
        double? age = l.LastSuccessAt is null ? null : Math.Round((clock.UtcNow - l.LastSuccessAt.Value).TotalMinutes, 1);
        var status = l.LastSuccessAt is null ? "NeverFetched"
            : clock.UtcNow - l.LastSuccessAt.Value > staleAfter ? "Stale"
            : l.ConsecutiveFailures > 0 ? "Degraded"
            : "Fresh";
        return new LocationDto(l.Id, l.RegionId, l.RegionName, l.Name, l.CountryCode, l.Latitude, l.Longitude, l.TimeZone,
            l.ProviderKey, l.IsActive,
            new WeatherFeedStatusDto(status, l.LastSuccessAt, l.LastAttemptAt, l.ConsecutiveFailures, l.LastError, age));
    }
}

public sealed class ProductService(IProductRepository products)
{
    public async Task<IReadOnlyList<ProductDto>> ListAsync(bool includeInactive, CancellationToken ct) =>
        (await products.ListAsync(includeInactive, ct)).Select(p => p.ToDto()).ToList();

    public async Task<ProductDto> GetAsync(int id, CancellationToken ct) =>
        (await products.GetAsync(id, ct) ?? throw new NotFoundException("Product", id)).ToDto();

    public async Task<ProductDto> CreateAsync(UpsertProductRequest request, CancellationToken ct)
    {
        Validate(request);
        var sku = request.Sku.Trim().ToUpperInvariant();
        if (await products.SkuExistsAsync(sku, null, ct)) throw new ConflictException($"SKU '{sku}' already exists.");
        var product = ToEntity(request, 0);
        product.Id = await products.CreateAsync(product, ct);
        return product.ToDto();
    }

    public async Task<ProductDto> UpdateAsync(int id, UpsertProductRequest request, CancellationToken ct)
    {
        _ = await products.GetAsync(id, ct) ?? throw new NotFoundException("Product", id);
        Validate(request);
        var sku = request.Sku.Trim().ToUpperInvariant();
        if (await products.SkuExistsAsync(sku, id, ct)) throw new ConflictException($"SKU '{sku}' already exists.");
        var product = ToEntity(request, id);
        await products.UpdateAsync(product, ct);
        return product.ToDto();
    }

    private static void Validate(UpsertProductRequest r)
    {
        var errors = new Dictionary<string, string[]>();
        if (r.MinTempC >= r.MaxTempC) errors["maxTempC"] = new[] { "Maximum temperature must be greater than minimum." };
        if (r.MinHumidityPct is { } a && r.MaxHumidityPct is { } b && a >= b)
            errors["maxHumidityPct"] = new[] { "Maximum humidity must be greater than minimum." };
        if (errors.Count > 0) throw new ValidationException(errors);
    }

    private static Product ToEntity(UpsertProductRequest r, int id) => new()
    {
        Id = id, Sku = r.Sku.Trim().ToUpperInvariant(), Name = r.Name.Trim(), UnitOfMeasure = r.UnitOfMeasure.Trim(),
        VolumePerUnitM3 = r.VolumePerUnitM3, MinTempC = r.MinTempC, MaxTempC = r.MaxTempC,
        MinHumidityPct = r.MinHumidityPct, MaxHumidityPct = r.MaxHumidityPct, IsActive = r.IsActive
    };
}

public sealed class AlertRuleService(IAlertRuleRepository rules)
{
    public async Task<IReadOnlyList<AlertRuleDto>> ListAsync(CancellationToken ct) =>
        (await rules.ListAsync(ct)).Select(r => r.ToDto()).ToList();

    /// <summary>
    /// Rules are seeded by migration (their codes are referenced by documentation and tests);
    /// administrators tune thresholds and switch them on/off rather than inventing new condition types.
    /// </summary>
    public async Task<AlertRuleDto> UpdateAsync(int id, UpdateAlertRuleRequest request, CancellationToken ct)
    {
        var rule = await rules.GetAsync(id, ct) ?? throw new NotFoundException("Alert rule", id);
        if (rule.Metric == Metric.DataFreshness && request.Margin != rule.Margin)
            throw new ValidationException("margin", "The data-freshness rule has no margin; change Alerting:StaleAfterMinutes instead.");
        if (rule.Basis == ReadingKind.Forecast && request.ForecastHorizonHours is null)
            throw new ValidationException("forecastHorizonHours", "Forecast rules need a horizon.");

        rule.Margin = request.Margin;
        rule.ForecastHorizonHours = rule.Basis == ReadingKind.Forecast ? request.ForecastHorizonHours : null;
        rule.Severity = request.Severity;
        rule.IsActive = request.IsActive;
        await rules.UpdateAsync(rule, ct);
        return rule.ToDto();
    }
}
