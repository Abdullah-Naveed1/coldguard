using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Infrastructure.Data;

namespace ColdGuard.Infrastructure.Repositories;

public sealed class WeatherRepository(DbSession db) : RepositoryBase(db), IWeatherRepository
{
    private const string Columns = "id, location_id, kind, valid_at, fetched_at, temperature_c, humidity_pct, provider";

    /// <summary>One round trip for a whole fetch: arrays are expanded server-side with UNNEST.</summary>
    public async Task<int> InsertAsync(IReadOnlyList<WeatherReading> r, CancellationToken ct)
    {
        if (r.Count == 0) return 0;
        return await ExecuteAsync("""
            INSERT INTO weather_readings (location_id, kind, valid_at, fetched_at, temperature_c, humidity_pct, provider)
            SELECT * FROM unnest(@loc::int[], @kind::text[], @valid::timestamptz[], @fetched::timestamptz[],
                                 @temp::numeric[], @hum::numeric[], @prov::text[])
            ON CONFLICT DO NOTHING
            """, new
        {
            loc = r.Select(x => x.LocationId).ToArray(),
            kind = r.Select(x => x.Kind.ToString()).ToArray(),
            valid = r.Select(x => x.ValidAt).ToArray(),
            fetched = r.Select(x => x.FetchedAt).ToArray(),
            temp = r.Select(x => Math.Round(x.TemperatureC, 2)).ToArray(),
            hum = r.Select(x => Math.Clamp(Math.Round(x.HumidityPct, 2), 0, 100)).ToArray(),
            prov = r.Select(x => x.Provider).ToArray()
        }, ct);
    }

    public async Task<IReadOnlyDictionary<int, WeatherReading>> GetLatestObservationsAsync(IReadOnlyCollection<int> locationIds, CancellationToken ct)
    {
        if (locationIds.Count == 0) return new Dictionary<int, WeatherReading>();
        var rows = await QueryAsync<WeatherReading>($"""
            SELECT DISTINCT ON (location_id) {Columns}
            FROM weather_readings
            WHERE kind = 'Observation' AND location_id = ANY(@ids)
            ORDER BY location_id, valid_at DESC
            """, new { ids = locationIds.ToArray() }, ct);
        return rows.ToDictionary(r => r.LocationId);
    }

    public async Task<IReadOnlyDictionary<int, IReadOnlyList<WeatherReading>>> GetLatestForecastsAsync(IReadOnlyCollection<int> locationIds, DateTime fromUtc, CancellationToken ct)
    {
        if (locationIds.Count == 0) return new Dictionary<int, IReadOnlyList<WeatherReading>>();
        var rows = await QueryAsync<WeatherReading>($"""
            WITH latest AS (
                SELECT location_id, MAX(fetched_at) AS fetched_at
                FROM weather_readings
                WHERE kind = 'Forecast' AND location_id = ANY(@ids)
                GROUP BY location_id)
            SELECT w.id, w.location_id, w.kind, w.valid_at, w.fetched_at, w.temperature_c, w.humidity_pct, w.provider
            FROM weather_readings w
            JOIN latest ON latest.location_id = w.location_id AND latest.fetched_at = w.fetched_at
            WHERE w.kind = 'Forecast' AND w.valid_at > @fromUtc
            ORDER BY w.location_id, w.valid_at
            """, new { ids = locationIds.ToArray(), fromUtc }, ct);
        return rows.GroupBy(r => r.LocationId).ToDictionary(g => g.Key, g => (IReadOnlyList<WeatherReading>)g.ToList());
    }

    public async Task<PagedResult<WeatherReading>> ListAsync(int locationId, ReadingKind? kind, DateTime? fromUtc, DateTime? toUtc, int page, int pageSize, CancellationToken ct)
    {
        var where = " WHERE location_id = @locationId";
        if (kind is not null) where += " AND kind = @kind";
        if (fromUtc is not null) where += " AND valid_at >= @fromUtc";
        if (toUtc is not null) where += " AND valid_at < @toUtc";
        var p = new { locationId, kind = kind?.ToString(), fromUtc, toUtc, limit = pageSize, offset = (page - 1) * pageSize };
        var total = await ScalarAsync<long>("SELECT COUNT(*) FROM weather_readings" + where, p, ct);
        var items = await QueryAsync<WeatherReading>(
            $"SELECT {Columns} FROM weather_readings {where} ORDER BY fetched_at DESC, valid_at LIMIT @limit OFFSET @offset", p, ct);
        return new PagedResult<WeatherReading>(items, page, pageSize, total);
    }

    public Task<WeatherReading?> GetAsync(long id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<WeatherReading>($"SELECT {Columns} FROM weather_readings WHERE id = @id", new { id }, ct);

    /// <summary>Old forecasts are bulky and mostly useless - except the ones that explain an alert, which are kept forever.</summary>
    public Task<int> PruneForecastsAsync(DateTime olderThanUtc, CancellationToken ct) =>
        ExecuteAsync("""
            DELETE FROM weather_readings w
            WHERE w.kind = 'Forecast' AND w.fetched_at < @olderThanUtc
              AND NOT EXISTS (SELECT 1 FROM alerts a WHERE a.trigger_reading_id = w.id OR a.latest_reading_id = w.id)
              AND NOT EXISTS (SELECT 1 FROM alert_events e WHERE e.reading_id = w.id)
            """, new { olderThanUtc }, ct);
}
