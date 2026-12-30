using System.Security.Cryptography;
using System.Text.Json;
using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ColdGuard.Application.Services;

public sealed class WebhookService(IWebhookRepository webhooks, IClock clock)
{
    public async Task<IReadOnlyList<WebhookDto>> ListAsync(CancellationToken ct) =>
        (await webhooks.ListAsync(ct)).Select(w => w.ToDto()).ToList();

    /// <summary>The signing secret is shown once, at creation, like an API key.</summary>
    public async Task<CreateWebhookResponse> CreateAsync(CreateWebhookRequest request, CancellationToken ct)
    {
        EnsureHttps(request.Url);
        var sub = new WebhookSubscription
        {
            Name = request.Name.Trim(),
            Url = request.Url,
            Secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(),
            MinSeverity = request.MinSeverity,
            IsActive = true,
            CreatedAt = clock.UtcNow
        };
        sub.Id = await webhooks.CreateAsync(sub, ct);
        return new CreateWebhookResponse(sub.ToDto(), sub.Secret);
    }

    public async Task<WebhookDto> UpdateAsync(int id, UpdateWebhookRequest request, CancellationToken ct)
    {
        var sub = await webhooks.GetAsync(id, ct) ?? throw new NotFoundException("Webhook", id);
        EnsureHttps(request.Url);
        sub.Name = request.Name.Trim();
        sub.Url = request.Url;
        sub.MinSeverity = request.MinSeverity;
        sub.IsActive = request.IsActive;
        await webhooks.UpdateAsync(sub, ct);
        return sub.ToDto();
    }

    public async Task<IReadOnlyList<DeliveryView>> ListDeliveriesAsync(int id, CancellationToken ct)
    {
        _ = await webhooks.GetAsync(id, ct) ?? throw new NotFoundException("Webhook", id);
        return await webhooks.ListDeliveriesAsync(id, 100, ct);
    }

    private static void EnsureHttps(string url)
    {
        // Plain http is allowed only to localhost, for testing a receiver on a developer machine.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new ValidationException("url", "Webhook URLs must use https (http is allowed only for localhost).");
    }
}

/// <summary>
/// Push delivery: turns new alert events into signed HTTP POSTs. At-least-once - a receiver can get
/// the same event twice and must de-duplicate on the event id. Failed deliveries retry with backoff;
/// after the last attempt the receiver can still catch up through the polling feed.
/// </summary>
public sealed class WebhookDispatchService(
    IWebhookRepository webhooks,
    IAlertRepository alerts,
    IWebhookSender sender,
    IDistributedLock distributedLock,
    IClock clock,
    IOptions<WebhookOptions> options,
    ILogger<WebhookDispatchService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() }
    };

    public async Task<int> DispatchOnceAsync(CancellationToken ct)
    {
        await using var handle = await distributedLock.TryAcquireAsync("coldguard:webhooks", ct);
        if (handle is null) return 0;

        await webhooks.EnqueueNewEventsAsync(ct);
        var due = await webhooks.GetDueDeliveriesAsync(clock.UtcNow, 100, ct);
        if (due.Count == 0) return 0;

        var subs = (await webhooks.ListAsync(ct)).ToDictionary(s => s.Id);
        var sent = 0;
        foreach (var delivery in due)
        {
            if (!subs.TryGetValue(delivery.SubscriptionId, out var sub)) continue;
            var evt = (await alerts.FeedAsync(delivery.AlertEventId - 1, 1, ScopeFilter.None, ct)).FirstOrDefault();
            if (evt is null || evt.Id != delivery.AlertEventId) continue;

            var body = JsonSerializer.Serialize(evt.ToDto(), Json);
            var result = await sender.SendAsync(sub, evt.Id.ToString(), body, ct);
            var now = clock.UtcNow;
            if (result.Success)
            {
                await webhooks.MarkDeliveredAsync(delivery.DeliveryId, result.StatusCode ?? 200, now, ct);
                sent++;
            }
            else
            {
                var attempt = delivery.AttemptCount + 1;
                DateTime? next = attempt >= options.Value.MaxAttempts ? null : now.Add(Backoff(attempt));
                await webhooks.MarkAttemptFailedAsync(delivery.DeliveryId, result.StatusCode, result.Error ?? "unknown", next, ct);
                logger.LogWarning("Webhook {Webhook} event {Event} attempt {Attempt} failed: {Error}", sub.Name, evt.Id, attempt, result.Error);
            }
        }
        return sent;
    }

    /// <summary>30 s, 1 min, 2 min, 4 min … capped at 1 h.</summary>
    public static TimeSpan Backoff(int attempt) => TimeSpan.FromSeconds(Math.Min(3600, 30 * Math.Pow(2, attempt - 1)));
}
