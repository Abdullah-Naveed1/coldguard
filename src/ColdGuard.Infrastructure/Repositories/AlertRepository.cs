using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Infrastructure.Data;

namespace ColdGuard.Infrastructure.Repositories;

public sealed class AlertRepository(DbSession db) : RepositoryBase(db), IAlertRepository
{
    private const string AlertColumns = """
        a.id, a.location_id, a.room_id, a.alert_rule_id, a.metric, a.direction, a.severity, a.basis, a.state, a.message,
        a.raised_at, a.last_triggered_at, a.last_notified_at, a.clear_since, a.trigger_reading_id, a.trigger_valid_at,
        a.latest_reading_id, a.trigger_value, a.threshold_value, a.peak_value, a.occurrence_count, a.room_requirement_id,
        a.evaluation_snapshot::text AS evaluation_snapshot, a.resolved_at, a.resolution_reason, a.resolved_by
        """;

    private const string ViewSql = $"""
        SELECT {AlertColumns}, l.name AS location_name, l.time_zone, l.region_id, r.code AS room_code, ar.code AS rule_code
        FROM alerts a
        JOIN locations l ON l.id = a.location_id
        JOIN alert_rules ar ON ar.id = a.alert_rule_id
        LEFT JOIN storage_rooms r ON r.id = a.room_id
        """;

    // Operators see alerts for their rooms, plus location-wide alerts where they have a room.
    private const string RoomScopeSql =
        " AND (a.room_id = ANY(@RoomIds) OR (a.room_id IS NULL AND a.location_id IN (SELECT location_id FROM storage_rooms WHERE id = ANY(@RoomIds))))";

    public async Task<PagedResult<AlertView>> ListAsync(AlertQuery q, ScopeFilter scope, CancellationToken ct)
    {
        var where = " WHERE 1 = 1";
        string? state = null;
        if (string.IsNullOrEmpty(q.State) || q.State.Equals("Active", StringComparison.OrdinalIgnoreCase)) where += " AND a.state <> 'Resolved'";
        else { where += " AND a.state = @state"; state = Enum.Parse<AlertState>(q.State, true).ToString(); }
        if (q.RoomId is not null) where += " AND a.room_id = @RoomId";
        if (q.LocationId is not null) where += " AND a.location_id = @LocationId";
        if (q.Severity is not null) where += " AND a.severity = @severity";
        if (q.From is not null) where += " AND a.raised_at >= @From";
        if (q.To is not null) where += " AND a.raised_at < @To";
        if (scope.RegionId is not null) where += " AND l.region_id = @RegionId";
        if (scope.RoomIds is not null) where += RoomScopeSql;

        var p = new
        {
            state, q.RoomId, q.LocationId, severity = q.Severity?.ToString(), q.From, q.To,
            scope.RegionId, RoomIds = scope.RoomIds?.ToArray(),
            limit = q.PageSize, offset = (q.Page - 1) * q.PageSize
        };
        var total = await ScalarAsync<long>("SELECT COUNT(*) FROM alerts a JOIN locations l ON l.id = a.location_id" + where, p, ct);
        // Most severe and most recent first: what an operator should look at.
        var items = await QueryAsync<AlertView>(ViewSql + where +
            " ORDER BY CASE a.severity WHEN 'Critical' THEN 0 ELSE 1 END, a.raised_at DESC, a.id DESC LIMIT @limit OFFSET @offset", p, ct);
        return new PagedResult<AlertView>(items, q.Page, q.PageSize, total);
    }

    public Task<AlertView?> GetViewAsync(long id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<AlertView>(ViewSql + " WHERE a.id = @id", new { id }, ct);

    public Task<Alert?> GetAsync(long id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<Alert>($"SELECT {AlertColumns} FROM alerts a WHERE a.id = @id", new { id }, ct);

    public Task<Alert?> GetForUpdateAsync(long id, CancellationToken ct) =>
        QuerySingleOrDefaultAsync<Alert>($"SELECT {AlertColumns} FROM alerts a WHERE a.id = @id FOR UPDATE", new { id }, ct);

    public Task<IReadOnlyList<Alert>> GetUnresolvedForLocationAsync(int locationId, CancellationToken ct) =>
        QueryAsync<Alert>($"SELECT {AlertColumns} FROM alerts a WHERE a.location_id = @locationId AND a.state <> 'Resolved' FOR UPDATE",
            new { locationId }, ct);

    public Task<IReadOnlyList<Alert>> GetRecentlyResolvedForLocationAsync(int locationId, DateTime sinceUtc, CancellationToken ct) =>
        QueryAsync<Alert>($"SELECT {AlertColumns} FROM alerts a WHERE a.location_id = @locationId AND a.state = 'Resolved' AND a.resolved_at >= @sinceUtc",
            new { locationId, sinceUtc }, ct);

    public Task<long> InsertAsync(Alert a, CancellationToken ct) =>
        ScalarAsync<long>("""
            INSERT INTO alerts (location_id, room_id, alert_rule_id, metric, direction, severity, basis, state, message,
                raised_at, last_triggered_at, last_notified_at, clear_since, trigger_reading_id, trigger_valid_at, latest_reading_id,
                trigger_value, threshold_value, peak_value, occurrence_count, room_requirement_id, evaluation_snapshot,
                resolved_at, resolution_reason, resolved_by)
            VALUES (@LocationId, @RoomId, @AlertRuleId, @Metric, @Direction, @Severity, @Basis, @State, @Message,
                @RaisedAt, @LastTriggeredAt, @LastNotifiedAt, @ClearSince, @TriggerReadingId, @TriggerValidAt, @LatestReadingId,
                @TriggerValue, @ThresholdValue, @PeakValue, @OccurrenceCount, @RoomRequirementId, CAST(@EvaluationSnapshot AS jsonb),
                @ResolvedAt, @ResolutionReason, @ResolvedBy)
            RETURNING id
            """, Params(a), ct);

    public Task UpdateAsync(Alert a, CancellationToken ct) =>
        ExecuteAsync("""
            UPDATE alerts SET alert_rule_id = @AlertRuleId, severity = @Severity, basis = @Basis, state = @State, message = @Message,
                last_triggered_at = @LastTriggeredAt, last_notified_at = @LastNotifiedAt, clear_since = @ClearSince,
                trigger_reading_id = @TriggerReadingId, trigger_valid_at = @TriggerValidAt, latest_reading_id = @LatestReadingId,
                trigger_value = @TriggerValue, threshold_value = @ThresholdValue, peak_value = @PeakValue,
                occurrence_count = @OccurrenceCount, room_requirement_id = @RoomRequirementId,
                evaluation_snapshot = CAST(@EvaluationSnapshot AS jsonb),
                resolved_at = @ResolvedAt, resolution_reason = @ResolutionReason, resolved_by = @ResolvedBy
            WHERE id = @Id
            """, Params(a), ct);

    private static object Params(Alert a) => new
    {
        a.Id, a.LocationId, a.RoomId, a.AlertRuleId, Metric = a.Metric.ToString(), Direction = a.Direction.ToString(),
        Severity = a.Severity.ToString(), Basis = a.Basis.ToString(), State = a.State.ToString(), a.Message,
        a.RaisedAt, a.LastTriggeredAt, a.LastNotifiedAt, a.ClearSince, a.TriggerReadingId, a.TriggerValidAt, a.LatestReadingId,
        a.TriggerValue, a.ThresholdValue, a.PeakValue, a.OccurrenceCount, a.RoomRequirementId, a.EvaluationSnapshot,
        a.ResolvedAt, a.ResolutionReason, a.ResolvedBy
    };

    public Task<long> AddEventAsync(AlertEvent e, CancellationToken ct) =>
        ScalarAsync<long>("""
            INSERT INTO alert_events (alert_id, event_type, occurred_at, actor_user_id, severity, state, reading_id, details)
            VALUES (@AlertId, @EventType, @OccurredAt, @ActorUserId, @Severity, @State, @ReadingId, CAST(@Details AS jsonb))
            RETURNING id
            """, new { e.AlertId, EventType = e.EventType.ToString(), e.OccurredAt, e.ActorUserId, Severity = e.Severity.ToString(), State = e.State.ToString(), e.ReadingId, e.Details }, ct);

    public Task<IReadOnlyList<AlertEvent>> ListEventsAsync(long alertId, CancellationToken ct) =>
        QueryAsync<AlertEvent>("""
            SELECT id, alert_id, event_type, occurred_at, actor_user_id, severity, state, reading_id, details::text AS details
            FROM alert_events WHERE alert_id = @alertId ORDER BY id
            """, new { alertId }, ct);

    public Task<IReadOnlyList<AlertEventView>> FeedAsync(long afterId, int limit, ScopeFilter scope, CancellationToken ct)
    {
        var sql = """
            SELECT e.id, e.alert_id, e.event_type, e.occurred_at, e.actor_user_id, e.severity, e.state, e.reading_id, e.details::text AS details,
                   a.location_id, a.room_id, r.code AS room_code, l.name AS location_name, a.metric, a.direction, a.message
            FROM alert_events e
            JOIN alerts a ON a.id = e.alert_id
            JOIN locations l ON l.id = a.location_id
            LEFT JOIN storage_rooms r ON r.id = a.room_id
            WHERE e.id > @afterId
              -- only events from transactions that finished before any still-running one started: no gaps
              AND e.tx_id < pg_snapshot_xmin(pg_current_snapshot())
            """;
        if (scope.RegionId is not null) sql += " AND l.region_id = @RegionId";
        if (scope.RoomIds is not null) sql += RoomScopeSql;
        return QueryAsync<AlertEventView>(sql + " ORDER BY e.id LIMIT @limit",
            new { afterId, limit, scope.RegionId, RoomIds = scope.RoomIds?.ToArray() }, ct);
    }

    public Task AddAcknowledgementAsync(AlertAcknowledgement ack, CancellationToken ct) =>
        ExecuteAsync("""
            INSERT INTO alert_acknowledgements (alert_id, user_id, acknowledged_at, note)
            VALUES (@AlertId, @UserId, @AcknowledgedAt, @Note)
            """, ack, ct);

    public Task<IReadOnlyList<AcknowledgementView>> ListAcknowledgementsAsync(long alertId, CancellationToken ct) =>
        QueryAsync<AcknowledgementView>("""
            SELECT k.id, k.alert_id, k.user_id, u.username, k.acknowledged_at, k.note
            FROM alert_acknowledgements k JOIN users u ON u.id = k.user_id
            WHERE k.alert_id = @alertId ORDER BY k.acknowledged_at
            """, new { alertId }, ct);

    public Task<IReadOnlyList<ForecastOutcome>> ForecastOutcomesAsync(DateTime fromUtc, DateTime toUtc, CancellationToken ct) =>
        QueryAsync<ForecastOutcome>("""
            SELECT a.id AS alert_id, ar.code AS rule_code, a.resolution_reason, a.state,
                   EXISTS (SELECT 1 FROM alert_events c WHERE c.alert_id = a.id AND c.event_type = 'ForecastConfirmed') AS confirmed
            FROM alerts a
            JOIN alert_rules ar ON ar.id = a.alert_rule_id
            WHERE a.raised_at >= @fromUtc AND a.raised_at < @toUtc
              AND EXISTS (SELECT 1 FROM alert_events r
                          WHERE r.alert_id = a.id AND r.event_type = 'Raised' AND r.details->>'basis' = 'Forecast')
            """, new { fromUtc, toUtc }, ct);
}
