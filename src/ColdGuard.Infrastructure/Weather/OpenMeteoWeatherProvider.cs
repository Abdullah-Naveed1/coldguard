using System.Globalization;
using System.Text.Json;
using ColdGuard.Application;
using ColdGuard.Application.Abstractions;
using ColdGuard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ColdGuard.Infrastructure.Weather;

/// <summary>
/// Open-Meteo (https://open-meteo.com): free, no API key, and it accepts many coordinates in ONE request,
/// which is how we keep the call count per cycle at ceil(locations / batch size) instead of one per room.
/// We ask for times as Unix seconds in GMT, so no time zone guessing is ever needed on our side.
/// </summary>
public sealed class OpenMeteoWeatherProvider(HttpClient http, IOptions<WeatherOptions> options, ILogger<OpenMeteoWeatherProvider> logger) : IWeatherProvider
{
    public string Name => "open-meteo";

    public async Task<ProviderBatchResult> FetchAsync(IReadOnlyList<Location> locations, CancellationToken ct)
    {
        if (locations.Count == 0) return new ProviderBatchResult(Array.Empty<ProviderWeather>(), new Dictionary<int, string>());
        var inv = CultureInfo.InvariantCulture;
        var lat = string.Join(',', locations.Select(l => l.Latitude.ToString("0.#####", inv)));
        var lon = string.Join(',', locations.Select(l => l.Longitude.ToString("0.#####", inv)));
        var days = Math.Clamp((int)Math.Ceiling(options.Value.ForecastHours / 24.0) + 1, 1, 16);
        var url = $"v1/forecast?latitude={lat}&longitude={lon}" +
                  "&current=temperature_2m,relative_humidity_2m" +
                  "&hourly=temperature_2m,relative_humidity_2m" +
                  $"&forecast_days={days}&timezone=GMT&timeformat=unixtime";

        try
        {
            using var response = await http.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
                return FailAll(locations, $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}");

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            // One location -> a JSON object; several -> an array in the same order as the coordinates.
            var items = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.EnumerateArray().ToList()
                : new List<JsonElement> { doc.RootElement };
            if (items.Count != locations.Count)
                return FailAll(locations, $"Provider returned {items.Count} results for {locations.Count} locations.");

            var ok = new List<ProviderWeather>();
            var failed = new Dictionary<int, string>();
            for (var i = 0; i < locations.Count; i++)
            {
                try { ok.Add(Parse(locations[i].Id, items[i])); }
                catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException)
                {
                    failed[locations[i].Id] = $"Unexpected response shape: {ex.Message}";
                }
            }
            return new ProviderBatchResult(ok, failed);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or JsonException)
        {
            logger.LogWarning(ex, "Open-Meteo batch of {Count} locations failed", locations.Count);
            return FailAll(locations, ex.Message);
        }
    }

    private static ProviderWeather Parse(int locationId, JsonElement root)
    {
        ProviderReading? current = null;
        if (root.TryGetProperty("current", out var c)
            && c.TryGetProperty("temperature_2m", out var ct) && ct.ValueKind == JsonValueKind.Number
            && c.TryGetProperty("relative_humidity_2m", out var ch) && ch.ValueKind == JsonValueKind.Number)
        {
            current = new ProviderReading(FromUnix(c.GetProperty("time").GetInt64()), ct.GetDecimal(), ch.GetDecimal());
        }

        var hourly = new List<ProviderReading>();
        var h = root.GetProperty("hourly");
        var times = h.GetProperty("time").EnumerateArray().ToList();
        var temps = h.GetProperty("temperature_2m").EnumerateArray().ToList();
        var hums = h.GetProperty("relative_humidity_2m").EnumerateArray().ToList();
        for (var i = 0; i < times.Count; i++)
        {
            // The provider sends null for hours it has no value for; skip rather than invent.
            if (temps[i].ValueKind != JsonValueKind.Number || hums[i].ValueKind != JsonValueKind.Number) continue;
            hourly.Add(new ProviderReading(FromUnix(times[i].GetInt64()), temps[i].GetDecimal(), hums[i].GetDecimal()));
        }
        return new ProviderWeather(locationId, current, hourly);
    }

    private static DateTime FromUnix(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;

    private static ProviderBatchResult FailAll(IReadOnlyList<Location> locations, string error) =>
        new(Array.Empty<ProviderWeather>(), locations.ToDictionary(l => l.Id, _ => error));
}
