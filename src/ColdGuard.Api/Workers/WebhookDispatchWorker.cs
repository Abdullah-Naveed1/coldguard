using ColdGuard.Application;
using ColdGuard.Application.Services;
using Microsoft.Extensions.Options;

namespace ColdGuard.Api;

/// <summary>Polls the alert_events outbox and pushes new events to webhook subscribers.</summary>
public sealed class WebhookDispatchWorker(IServiceScopeFactory scopes, IOptionsMonitor<WebhookOptions> options, ILogger<WebhookDispatchWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.CurrentValue.DispatcherEnabled) return;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(2, options.CurrentValue.PollSeconds)));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<WebhookDispatchService>().DispatchOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger.LogError(ex, "Webhook dispatch failed");
            }
        }
    }
}
