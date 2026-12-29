using System.Collections.Concurrent;
using ColdGuard.Application;
using ColdGuard.Application.Abstractions;
using ColdGuard.Domain;
using Microsoft.Extensions.Options;

namespace ColdGuard.Infrastructure.Weather;

/// <summary>
/// Shared, in-memory controls for the simulator: inject a heatwave or an outage during a demo or a test,
/// instead of waiting for real weather. Only registered when Weather:Provider = "Simulated".
/// </summary>
public sealed class SimulatorState
{
    public sealed record Override(decimal TemperatureOffsetC, decimal HumidityOffsetPct, bool ForecastOnly, DateTime UntilUtc);

    public ConcurrentDictionary<int, Override> Overrides { get; } = new();

    /// <summary>None, Timeout, RateLimited, Down.</summary>
    public string FailureMode { get; set; } = "None";
}

/// <summary>
/// Generates believable weather from latitude, season and local hour of day, deterministic per hour so a
/// repeated fetch returns the same values. Uses the same contract as the real provider, so everything
/// downstream (storage, rules, alerts) runs exactly as it would in production.
/// </summary>
public sealed class SimulatedWeatherProvider(SimulatorState state, IClock clock, IOptions<WeatherOptions> options) : IWeatherProvider
{
    public string Name => "simulator";

    public Task<ProviderBatchResult> FetchAsync(IReadOnlyList<Location> locations, CancellationToken ct)
    {
        if (state.FailureMode is not "None")
        {
            var reason = state.FailureMode switch
            {
                "Timeout" => "Simulated: provider did not answer in time",
                "RateLimited" => "Simulated: HTTP 429 Too Many Requests",
                _ => "Simulated: provider unavailable (HTTP 503)"
            };
            return Task.FromResult(new ProviderBatchResult(Array.Empty<ProviderWeather>(), locations.ToDictionary(l => l.Id, _ => reason)));
        }

        var now = clock.UtcNow;
        var currentHour = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        var list = new List<ProviderWeather>();
        foreach (var l in locations)
        {
            state.Overrides.TryGetValue(l.Id, out var ov);
            if (ov is not null && ov.UntilUtc < now) { state.Overrides.TryRemove(l.Id, out _); ov = null; }

            var currentValue = Generate(l, now, ov is { ForecastOnly: false } ? ov : null);
            var hourly = Enumerable.Range(1, options.Value.ForecastHours)
                .Select(h => currentHour.AddHours(h))
                .Select(t => Generate(l, t, ov is not null && t <= ov.UntilUtc ? ov : null))
                .ToList();
            // Stamped to the minute so every simulated fetch is a new observation (an injected heatwave shows up at once).
            list.Add(new ProviderWeather(l.Id, currentValue with { ValidAtUtc = new DateTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, 0, DateTimeKind.Utc) }, hourly));
        }
        return Task.FromResult(new ProviderBatchResult(list, new Dictionary<int, string>()));
    }

    private static ProviderReading Generate(Location l, DateTime utc, SimulatorState.Override? ov)
    {
        var lat = (double)Math.Abs(l.Latitude);
        var dayOfYear = utc.DayOfYear;
        // Northern summer peaks mid-July; flip for the southern hemisphere.
        var season = Math.Cos(2 * Math.PI * (dayOfYear - 196) / 365.0) * (l.Latitude >= 0 ? 1 : -1);
        var annualMean = 28 - 0.45 * Math.Max(0, lat - 15);
        var seasonalSwing = 4 + 0.3 * lat;
        // Hottest around 15:00 local solar time (longitude / 15 = hours offset from UTC).
        var solarHour = (utc.Hour + utc.Minute / 60.0 + (double)l.Longitude / 15.0 + 24) % 24;
        var daily = 6 * Math.Cos(2 * Math.PI * (solarHour - 15) / 24.0);
        var noise = Noise(l.Id, utc) * 1.5;

        var temp = annualMean + seasonalSwing * season + daily + noise;
        var humidity = Math.Clamp(50 - daily * 2.5 - season * 6 + Noise(l.Id + 7919, utc) * 6, 5, 100);

        var t = (decimal)Math.Round(temp, 1) + (ov?.TemperatureOffsetC ?? 0);
        var h = Math.Clamp((decimal)Math.Round(humidity, 0) + (ov?.HumidityOffsetPct ?? 0), 0, 100);
        return new ProviderReading(utc, t, h);
    }

    // Deterministic pseudo-random in [-1, 1] per location and hour.
    private static double Noise(int seed, DateTime utc)
    {
        var x = unchecked((uint)(seed * 73856093) ^ (uint)(utc.Ticks / TimeSpan.TicksPerHour * 19349663));
        x ^= x << 13; x ^= x >> 17; x ^= x << 5;
        return x / (double)uint.MaxValue * 2 - 1;
    }
}
