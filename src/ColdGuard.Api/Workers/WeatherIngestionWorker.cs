using ColdGuard.Application;
using ColdGuard.Application.Services;
using Microsoft.Extensions.Options;

namespace ColdGuard.Api;

public sealed class WeatherIngestionWorker(IServiceScopeFactory scopes, IOptionsMonitor<WeatherOptions> options, ILogger<WeatherIngestionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.CurrentValue.SchedulerEnabled)
        {
            logger.LogInformation("Weather scheduler disabled (Weather:SchedulerEnabled=false)");
            return;
        }

        await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);   // let the app finish starting
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WeatherCycleRunner>().TryRunAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                // Never let one bad cycle kill the scheduler.
                logger.LogError(ex, "Weather cycle failed");
            }

            var interval = TimeSpan.FromMinutes(Math.Max(1, options.CurrentValue.FetchIntervalMinutes));
            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }
}

