using ColdGuard.Application;
using ColdGuard.Infrastructure.Weather;
using Dapper;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ColdGuard.Api;

public sealed class WeatherFeedHealthCheck(NpgsqlDataSource dataSource, ProviderCircuitBreaker breaker, IOptions<AlertingOptions> alerting) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        await using var c = await dataSource.OpenConnectionAsync(ct);
        var stale = await c.ExecuteScalarAsync<int>("""
            SELECT COUNT(*) FROM locations l
            LEFT JOIN location_fetch_status s ON s.location_id = l.id
            WHERE l.is_active AND (s.last_success_at IS NULL OR s.last_success_at < now() - make_interval(mins => @m))
            """, new { m = alerting.Value.StaleAfterMinutes });

        var data = new Dictionary<string, object> { ["staleLocations"] = stale, ["circuit"] = breaker.State };
        return stale == 0 && breaker.State == "Closed"
            ? HealthCheckResult.Healthy("Weather data is fresh", data)
            : HealthCheckResult.Degraded($"{stale} location(s) without fresh weather; circuit {breaker.State}", data: data);
    }
}

