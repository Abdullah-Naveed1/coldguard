using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ColdGuard.Application.Services;

/// <summary>
/// One scheduler tick: fetch weather for every active location (batched, one call per location group,
/// never one per room), store it, then run the rule engine. Used by the background worker and by the
/// admin "run now" endpoint; a distributed lock makes sure only one cycle runs at a time.
/// </summary>
public sealed class WeatherCycleRunner(
    ILocationRepository locations,
    IWeatherRepository weather,
    IWeatherProvider provider,
    AlertEvaluationService evaluation,
    IDistributedLock distributedLock,
    IClock clock,
    IOptions<WeatherOptions> options,
    ILogger<WeatherCycleRunner> logger)
{
    public const string LockName = "coldguard:weather-cycle";

    /// <returns>Null when another instance is already running a cycle.</returns>
    public async Task<IngestionRunResult?> TryRunAsync(CancellationToken ct)
    {
        await using var handle = await distributedLock.TryAcquireAsync(LockName, ct);
        if (handle is null)
        {
            logger.LogInformation("Weather cycle skipped: another instance holds the lock");
            return null;
        }
        return await RunAsync(ct);
    }

    private async Task<IngestionRunResult> RunAsync(CancellationToken ct)
    {
        var opts = options.Value;
        var active = await locations.ListActiveAsync(ct);
        int ok = 0, failed = 0, stored = 0, calls = 0;

        foreach (var batch in active.Chunk(Math.Max(1, opts.BatchSize)))
        {
            calls++;
            ProviderBatchResult result;
            try
            {
                result = await provider.FetchAsync(batch, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Provider implementations should not throw, but if one does, the whole batch is a failure.
                result = new ProviderBatchResult(Array.Empty<ProviderWeather>(), batch.ToDictionary(l => l.Id, _ => ex.Message));
            }

            var fetchedAt = clock.UtcNow;
            foreach (var item in result.Succeeded)
            {
                var readings = ToReadings(item, fetchedAt, opts.ForecastHours);
                stored += await weather.InsertAsync(readings, ct);
                await locations.RecordFetchSuccessAsync(item.LocationId, fetchedAt, ct);
                ok++;
            }
            foreach (var (locationId, error) in result.Failed)
            {
                await locations.RecordFetchFailureAsync(locationId, fetchedAt, Truncate(error, 500), ct);
                failed++;
                logger.LogWarning("Weather fetch failed for location {LocationId}: {Error}", locationId, error);
            }
        }

        // Always evaluate, even if every fetch failed: that is how the DATA_STALE alert gets raised.
        var evaluationResult = await evaluation.EvaluateAllAsync(ct);

        try
        {
            var pruned = await weather.PruneForecastsAsync(clock.UtcNow.AddDays(-opts.ForecastRetentionDays), ct);
            if (pruned > 0) logger.LogInformation("Pruned {Count} old forecast rows", pruned);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Forecast pruning failed; will retry next cycle");
        }

        logger.LogInformation(
            "Weather cycle: {Ok}/{Total} locations fetched in {Calls} call(s), {Stored} readings stored; evaluation {@Evaluation}",
            ok, active.Count, calls, stored, evaluationResult);
        return new IngestionRunResult(active.Count, ok, failed, stored, calls, evaluationResult);
    }

    private IReadOnlyList<WeatherReading> ToReadings(ProviderWeather item, DateTime fetchedAt, int forecastHours)
    {
        var list = new List<WeatherReading>();
        if (item.Current is { } c)
            list.Add(new WeatherReading
            {
                LocationId = item.LocationId, Kind = ReadingKind.Observation, ValidAt = TimeZones.AsUtc(c.ValidAtUtc),
                FetchedAt = fetchedAt, TemperatureC = c.TemperatureC, HumidityPct = c.HumidityPct, Provider = provider.Name
            });

        var horizon = fetchedAt.AddHours(forecastHours);
        list.AddRange(item.Hourly
            .Where(h => h.ValidAtUtc > fetchedAt && h.ValidAtUtc <= horizon)   // past hours of "today" are not a forecast
            .Select(h => new WeatherReading
            {
                LocationId = item.LocationId, Kind = ReadingKind.Forecast, ValidAt = TimeZones.AsUtc(h.ValidAtUtc),
                FetchedAt = fetchedAt, TemperatureC = h.TemperatureC, HumidityPct = h.HumidityPct, Provider = provider.Name
            }));
        return list;
    }

    private static string Truncate(string s, int max) => s.Length <= max ? s : s[..max];
}

public sealed class WeatherQueryService(ILocationRepository locations, IWeatherRepository weather, IAccessScopeProvider scopes)
{
    public async Task<PagedResult<WeatherReadingDto>> ListAsync(int locationId, ReadingKind? kind, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var visible = await locations.ListAsync(scope.Filter, includeInactive: true, ct);
        var location = visible.FirstOrDefault(l => l.Id == locationId);
        if (location is null)
        {
            _ = await locations.GetAsync(locationId, ct) ?? throw new NotFoundException("Location", locationId);
            throw new ForbiddenException("This location is outside your access scope.");
        }

        var (p, size) = Paging.Normalise(page, pageSize, max: 500);
        var result = await weather.ListAsync(locationId, kind, fromUtc, toUtc, p, size, ct);
        return new PagedResult<WeatherReadingDto>(result.Items.Select(r => r.ToDto(location.TimeZone)).ToList(), result.Page, result.PageSize, result.TotalCount);
    }
}
