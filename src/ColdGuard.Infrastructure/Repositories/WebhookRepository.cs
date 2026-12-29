using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Infrastructure.Data;

namespace ColdGuard.Infrastructure.Repositories;

public sealed class WebhookRepository(DbSession db) : RepositoryBase(db), IWebhookRepository
{
    private const string Columns = "id, name, url, secret, min_severity, is_active, last_enqueued_event_id, created_at";

    public Task<IReadOnlyList<WebhookSubscription>> ListAsync(CancellationToken ct) =>
        QueryAsync<WebhookSubscription>($"SELECT {Columns} FROM webhook_subscriptions ORDER BY id", null, ct);

    public Task<WebhookSubscription?> GetAsync(int id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<WebhookSubscription>($"SELECT {Columns} FROM webhook_subscriptions WHERE id = @id", new { id }, ct);

    /// <summary>A new subscriber starts from "now": it is not flooded with the whole alert history.</summary>
    public Task<int> CreateAsync(WebhookSubscription s, CancellationToken ct) =>
        ScalarAsync<int>("""
            INSERT INTO webhook_subscriptions (name, url, secret, min_severity, is_active, last_enqueued_event_id, created_at)
            VALUES (@Name, @Url, @Secret, @MinSeverity, @IsActive, (SELECT COALESCE(MAX(id), 0) FROM alert_events), @CreatedAt)
            RETURNING id
            """, new { s.Name, s.Url, s.Secret, MinSeverity = s.MinSeverity.ToString(), s.IsActive, s.CreatedAt }, ct);

    public Task UpdateAsync(WebhookSubscription s, CancellationToken ct) =>
        ExecuteAsync("UPDATE webhook_subscriptions SET name = @Name, url = @Url, min_severity = @MinSeverity, is_active = @IsActive WHERE id = @Id",
            new { s.Id, s.Name, s.Url, MinSeverity = s.MinSeverity.ToString(), s.IsActive }, ct);

    public Task<int> EnqueueNewEventsAsync(CancellationToken ct) =>
        ScalarAsync<int>("""
            WITH upto AS (
                SELECT COALESCE(MAX(id), 0) AS v FROM alert_events
                WHERE tx_id < pg_snapshot_xmin(pg_current_snapshot())),
            ins AS (
                INSERT INTO webhook_deliveries (subscription_id, alert_event_id, status, attempt_count, next_attempt_at)
                SELECT s.id, e.id, 'Pending', 0, now()
                FROM webhook_subscriptions s
                CROSS JOIN upto
                JOIN alert_events e ON e.id > s.last_enqueued_event_id AND e.id <= upto.v
                WHERE s.is_active AND (s.min_severity = 'Warning' OR e.severity = 'Critical')
                ON CONFLICT DO NOTHING
                RETURNING 1),
            upd AS (
                UPDATE webhook_subscriptions s SET last_enqueued_event_id = upto.v
                FROM upto WHERE s.is_active AND s.last_enqueued_event_id < upto.v
                RETURNING 1)
            SELECT COUNT(*)::int FROM ins
            """, null, ct);

    public Task<IReadOnlyList<PendingDelivery>> GetDueDeliveriesAsync(DateTime nowUtc, int limit, CancellationToken ct) =>
        QueryAsync<PendingDelivery>("""
            SELECT d.id AS delivery_id, d.subscription_id, d.alert_event_id, d.attempt_count
            FROM webhook_deliveries d
            JOIN webhook_subscriptions s ON s.id = d.subscription_id AND s.is_active
            WHERE d.status = 'Pending' AND d.next_attempt_at <= @nowUtc
            ORDER BY d.alert_event_id
            LIMIT @limit
            """, new { nowUtc, limit }, ct);

    public Task MarkDeliveredAsync(long deliveryId, int statusCode, DateTime atUtc, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE webhook_deliveries SET status = 'Delivered', attempt_count = attempt_count + 1, last_status_code = @statusCode,
                   last_error = NULL, delivered_at = @atUtc, next_attempt_at = NULL
            WHERE id = @deliveryId
            """, new { deliveryId, statusCode, atUtc }, ct);

    public Task MarkAttemptFailedAsync(long deliveryId, int? statusCode, string error, DateTime? nextAttemptUtc, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE webhook_deliveries SET attempt_count = attempt_count + 1, last_status_code = @statusCode, last_error = @error,
                   next_attempt_at = @nextAttemptUtc, status = CASE WHEN @nextAttemptUtc IS NULL THEN 'Failed' ELSE 'Pending' END
            WHERE id = @deliveryId
            """, new { deliveryId, statusCode, error, nextAttemptUtc }, ct);

    public Task<IReadOnlyList<DeliveryView>> ListDeliveriesAsync(int subscriptionId, int limit, CancellationToken ct) =>
        QueryAsync<DeliveryView>("""
            SELECT id, alert_event_id, status, attempt_count, next_attempt_at, last_status_code, last_error, delivered_at
            FROM webhook_deliveries WHERE subscription_id = @subscriptionId ORDER BY id DESC LIMIT @limit
            """, new { subscriptionId, limit }, ct);
}
