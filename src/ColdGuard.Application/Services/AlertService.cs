using System.Text.Json;
using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;

namespace ColdGuard.Application.Services;

/// <summary>Everything people and other systems do with alerts: read, acknowledge, resolve, audit, follow the feed.</summary>
public sealed class AlertService(
    IAlertRepository alerts,
    IAlertRuleRepository rules,
    IRoomRepository rooms,
    IRequirementRepository requirements,
    IWeatherRepository weather,
    IAccessScopeProvider scopes,
    IUnitOfWork uow,
    IClock clock)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<PagedResult<AlertDto>> ListAsync(AlertQuery query, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var (page, size) = Paging.Normalise(query.Page, query.PageSize);
        query.Page = page;
        query.PageSize = size;
        if (query.State is not null && query.State != "Active" && !Enum.TryParse<AlertState>(query.State, true, out _))
            throw new ValidationException("state", "Use Open, Acknowledged, Resolved or Active.");
        if (query.From is { } f) query.From = TimeZones.AsUtc(f);
        if (query.To is { } t) query.To = TimeZones.AsUtc(t);

        var result = await alerts.ListAsync(query, scope.Filter, ct);
        return new PagedResult<AlertDto>(result.Items.Select(a => a.ToDto()).ToList(), result.Page, result.PageSize, result.TotalCount);
    }

    public async Task<AlertDto> GetAsync(long id, CancellationToken ct) => (await GetVisibleAsync(id, ct)).ToDto();

    public async Task<AlertDto> AcknowledgeAsync(long id, AcknowledgeRequest request, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        await GetVisibleAsync(id, ct);

        await using (var tx = await uow.BeginAsync(ct))
        {
            var alert = await alerts.GetForUpdateAsync(id, ct) ?? throw new NotFoundException("Alert", id);
            if (alert.State == AlertState.Resolved) throw new ConflictException("The alert is already resolved.");
            if (alert.State == AlertState.Acknowledged) throw new ConflictException("The alert is already acknowledged.");

            var now = clock.UtcNow;
            alert.State = AlertState.Acknowledged;
            await alerts.UpdateAsync(alert, ct);
            await alerts.AddAcknowledgementAsync(new AlertAcknowledgement { AlertId = id, UserId = scope.UserId, AcknowledgedAt = now, Note = request.Note }, ct);
            await alerts.AddEventAsync(new AlertEvent
            {
                AlertId = id, EventType = AlertEventType.Acknowledged, OccurredAt = now, ActorUserId = scope.UserId,
                Severity = alert.Severity, State = alert.State,
                Details = JsonSerializer.Serialize(new { note = request.Note }, Json)
            }, ct);
            await tx.CommitAsync(ct);
        }
        return await GetAsync(id, ct);
    }

    /// <summary>
    /// A person closes an alert. This means "the situation is over", not "stop telling me":
    /// if the weather is still bad, the next evaluation raises a new alert. To silence an ongoing
    /// condition, acknowledge it instead.
    /// </summary>
    public async Task<AlertDto> ResolveAsync(long id, ResolveRequest request, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        await GetVisibleAsync(id, ct);

        await using (var tx = await uow.BeginAsync(ct))
        {
            var alert = await alerts.GetForUpdateAsync(id, ct) ?? throw new NotFoundException("Alert", id);
            if (alert.State == AlertState.Resolved) throw new ConflictException("The alert is already resolved.");

            var now = clock.UtcNow;
            alert.State = AlertState.Resolved;
            alert.ResolvedAt = now;
            alert.ResolvedBy = scope.UserId;
            alert.ResolutionReason = ResolutionReasons.ManuallyResolved;
            await alerts.UpdateAsync(alert, ct);
            await alerts.AddEventAsync(new AlertEvent
            {
                AlertId = id, EventType = AlertEventType.Resolved, OccurredAt = now, ActorUserId = scope.UserId,
                Severity = alert.Severity, State = alert.State,
                Details = JsonSerializer.Serialize(new { reason = alert.ResolutionReason, note = request.Note }, Json)
            }, ct);
            await tx.CommitAsync(ct);
        }
        return await GetAsync(id, ct);
    }

    /// <summary>"Why did this alert fire on that night?" - the reading, the limits in force, the rule as it was, and every step since.</summary>
    public async Task<AlertAuditDto> AuditAsync(long id, CancellationToken ct)
    {
        var view = await GetVisibleAsync(id, ct);
        var rule = await rules.GetAsync(view.AlertRuleId, ct) ?? throw new NotFoundException("Alert rule", view.AlertRuleId);
        var reading = view.TriggerReadingId is { } rid ? await weather.GetAsync(rid, ct) : null;
        var requirement = view.RoomRequirementId is { } qid ? await requirements.GetAsync(qid, ct) : null;
        var events = (await alerts.ListEventsAsync(id, ct))
            .Select(e => new AlertEventDto(e.Id, e.AlertId, e.EventType, e.OccurredAt, e.Severity, e.State, e.ActorUserId,
                view.LocationId, view.RoomId, view.RoomCode, view.Metric, view.Direction, view.Message, Mappings.ParseJson(e.Details)))
            .ToList();
        var acks = await alerts.ListAcknowledgementsAsync(id, ct);

        return new AlertAuditDto(
            view.ToDto(),
            rule.ToDto(),
            reading?.ToDto(view.TimeZone),
            requirement?.ToDto(),
            Mappings.ParseJson(view.EvaluationSnapshot),
            events,
            acks.Select(a => a.ToDto()).ToList());
    }

    /// <summary>
    /// Cursor-based change feed for consumers that poll. Ask for events after the last id you processed;
    /// ids only grow, so nothing is missed or repeated, however long the consumer was away.
    /// </summary>
    public async Task<AlertFeedDto> FeedAsync(long after, int limit, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        limit = Math.Clamp(limit, 1, 500);
        var items = await alerts.FeedAsync(Math.Max(0, after), limit + 1, scope.Filter, ct);
        var hasMore = items.Count > limit;
        var page = items.Take(limit).Select(e => e.ToDto()).ToList();
        return new AlertFeedDto(page, page.Count > 0 ? page[^1].Id : after, hasMore);
    }

    public async Task<ForecastAccuracyDto> ForecastAccuracyAsync(DateTime? fromUtc, DateTime? toUtc, CancellationToken ct)
    {
        var to = toUtc is null ? clock.UtcNow : TimeZones.AsUtc(toUtc.Value);
        var from = fromUtc is null ? to.AddDays(-30) : TimeZones.AsUtc(fromUtc.Value);
        var outcomes = await alerts.ForecastOutcomesAsync(from, to, ct);

        var confirmed = outcomes.Count(o => o.Confirmed);
        var notRealised = outcomes.Count(o => !o.Confirmed && o.ResolutionReason == ResolutionReasons.ForecastNotRealised);
        var withdrawn = outcomes.Count(o => !o.Confirmed && o.ResolutionReason == ResolutionReasons.ForecastWithdrawn);
        var open = outcomes.Count(o => o.State != AlertState.Resolved && !o.Confirmed);
        var decided = confirmed + notRealised;
        return new ForecastAccuracyDto(from, to, outcomes.Count, confirmed, notRealised, withdrawn, open,
            decided == 0 ? null : Math.Round(100.0 * confirmed / decided, 1));
    }

    private async Task<AlertView> GetVisibleAsync(long id, CancellationToken ct)
    {
        var scope = await scopes.GetAsync(ct);
        var view = await alerts.GetViewAsync(id, ct) ?? throw new NotFoundException("Alert", id);

        var visible = view.RoomId is { } roomId
            ? scope.CanSeeRoom(roomId, view.RegionId)
            : scope.Role == Role.RoomOperator
                ? (await rooms.ListAsync(scope.Filter, view.LocationId, null, ct)).Count > 0
                : scope.CanSeeLocation(view.RegionId);
        if (!visible) throw new ForbiddenException("This alert is outside your access scope.");
        return view;
    }
}
