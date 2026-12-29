using System.Globalization;
using System.Text.Json;
using ColdGuard.Application.Abstractions;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Domain.Rules;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ColdGuard.Application.Services;

/// <summary>
/// The rule engine's orchestration: loads everything once, asks the pure domain functions
/// (<see cref="RuleEvaluator"/>, <see cref="AlertLifecycle"/>) what to do, and writes the result.
/// One transaction per location, so a failure in one city does not undo work for the others.
/// </summary>
public sealed class AlertEvaluationService(
    ILocationRepository locations,
    IRoomRepository rooms,
    IRequirementRepository requirements,
    IStockRepository stock,
    IProductRepository products,
    IWeatherRepository weather,
    IAlertRuleRepository rules,
    IAlertRepository alerts,
    IUnitOfWork uow,
    IClock clock,
    IOptions<AlertingOptions> options,
    ILogger<AlertEvaluationService> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<EvaluationRunResult> EvaluateAllAsync(CancellationToken ct)
    {
        var now = clock.UtcNow;
        var opts = options.Value;
        var policy = opts.ToPolicy();
        var counters = new Counters();

        var allRules = (await rules.ListAsync(ct)).Where(r => r.IsActive).ToList();
        var weatherRules = allRules.Where(r => r.Metric != Metric.DataFreshness).ToList();
        var staleRule = allRules.FirstOrDefault(r => r.Metric == Metric.DataFreshness);
        var keys = weatherRules.Select(r => new AlertKey(r.Metric, r.Direction)).Distinct().ToList();

        var activeLocations = (await locations.ListActiveAsync(ct)).ToDictionary(l => l.Id);
        var allRooms = (await rooms.ListAsync(ScopeFilter.None, null, null, ct))
            .Where(r => r.Status != RoomStatus.Decommissioned && activeLocations.ContainsKey(r.LocationId))
            .ToList();
        var roomIds = allRooms.Select(r => r.Id).ToList();

        var inForce = await requirements.GetInForceForRoomsAsync(roomIds, now, ct);
        var storedIds = await stock.GetStoredProductIdsAsync(roomIds, ct);
        var productIds = storedIds.Values.SelectMany(x => x).Distinct().ToList();
        var productById = productIds.Count == 0
            ? new Dictionary<int, Product>()
            : (await products.GetManyAsync(productIds, ct)).ToDictionary(p => p.Id);

        // A room matters if it is Active, or if it still holds stock while in Maintenance/Offline.
        var evaluated = allRooms
            .Where(r => r.Status == RoomStatus.Active || storedIds.ContainsKey(r.Id))
            .GroupBy(r => r.LocationId)
            .ToList();

        var locationIds = evaluated.Select(g => g.Key).ToList();
        var observations = await weather.GetLatestObservationsAsync(locationIds, ct);
        var forecasts = await weather.GetLatestForecastsAsync(locationIds, now, ct);
        var statuses = await locations.GetFetchStatusesAsync(ct);

        foreach (var group in evaluated)
        {
            var location = activeLocations[group.Key];
            try
            {
                await EvaluateLocationAsync(location, group.ToList(), keys, weatherRules, staleRule, inForce, storedIds, productById,
                    observations.GetValueOrDefault(location.Id), forecasts.GetValueOrDefault(location.Id) ?? Array.Empty<WeatherReading>(),
                    statuses.GetValueOrDefault(location.Id), policy, opts, now, counters, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One bad location must not stop the others.
                logger.LogError(ex, "Rule evaluation failed for location {LocationId} ({Location})", location.Id, location.Name);
            }
        }

        return counters.ToResult();
    }

    private async Task EvaluateLocationAsync(
        Location location,
        IReadOnlyList<RoomView> locationRooms,
        IReadOnlyList<AlertKey> keys,
        IReadOnlyList<AlertRule> weatherRules,
        AlertRule? staleRule,
        IReadOnlyDictionary<int, RoomRequirement> inForce,
        IReadOnlyDictionary<int, IReadOnlyList<int>> storedIds,
        IReadOnlyDictionary<int, Product> productById,
        WeatherReading? latestObservation,
        IReadOnlyList<WeatherReading> latestForecast,
        LocationFetchStatus? status,
        AlertPolicy policy,
        AlertingOptions opts,
        DateTime now,
        Counters counters,
        CancellationToken ct)
    {
        await using var tx = await uow.BeginAsync(ct);

        var unresolved = (await alerts.GetUnresolvedForLocationAsync(location.Id, ct))
            .ToDictionary(a => (a.RoomId, a.Metric, a.Direction));
        var lastResolved = (await alerts.GetRecentlyResolvedForLocationAsync(location.Id, now - policy.ReopenWindow, ct))
            .GroupBy(a => (a.RoomId, a.Metric, a.Direction))
            .ToDictionary(g => g.Key, g => g.OrderByDescending(a => a.ResolvedAt).First());

        // 1. Is there any recent weather for this city at all? (one alert per location, not per room)
        //    A location that has never been fetched is measured from its creation, so adding a city
        //    does not immediately raise a "stale" alert.
        var reference = status?.LastSuccessAt ?? location.CreatedAt;
        var freshness = RuleEvaluator.EvaluateFreshness(staleRule, reference, now, TimeSpan.FromMinutes(opts.StaleAfterMinutes));
        var freshnessKey = (RoomId: (int?)null, Metric.DataFreshness, Direction.None);
        var freshnessDecision = AlertLifecycle.Decide(freshness, unresolved.GetValueOrDefault(freshnessKey),
            lastResolved.GetValueOrDefault(freshnessKey), policy, now, clearHoldOverride: TimeSpan.Zero);
        await ApplyAsync(freshnessDecision, location, null, null, null,
            unresolved.GetValueOrDefault(freshnessKey), lastResolved.GetValueOrDefault(freshnessKey), now, counters, ct);

        // 2. Weather against every room.
        var window = WeatherWindow.Create(latestObservation, latestForecast, now,
            TimeSpan.FromMinutes(opts.MaxObservationAgeMinutes), TimeSpan.FromHours(opts.MaxForecastAgeHours));

        foreach (var room in locationRooms)
        {
            if (!inForce.TryGetValue(room.Id, out var requirement))
            {
                counters.Skipped++;
                logger.LogWarning("Room {Room} has no requirement in force and was not evaluated", room.Code);
                continue;
            }

            var stored = storedIds.GetValueOrDefault(room.Id)?.Select(id => productById[id]).ToList() ?? new List<Product>();
            var envelope = StorageEnvelope.Compute(requirement, stored);
            if (envelope.IsEmpty)
            {
                counters.Skipped++;
                logger.LogError("Room {Room} holds products whose conditions do not overlap; cannot evaluate", room.Code);
                continue;
            }

            counters.Rooms++;
            var exposure = new RoomExposure(envelope, room.HeatBufferC, room.ColdBufferC, room.HumidityBufferPct);

            foreach (var key in keys)
            {
                var dictKey = ((int?)room.Id, key.Metric, key.Direction);
                var evaluation = RuleEvaluator.Evaluate(key, weatherRules, exposure, window, policy.HysteresisFor(key.Metric), now);
                var open = unresolved.GetValueOrDefault(dictKey);
                var previous = lastResolved.GetValueOrDefault(dictKey);
                var decision = AlertLifecycle.Decide(evaluation, open, previous, policy, now);
                await ApplyAsync(decision, location, room, requirement, exposure, open, previous, now, counters, ct);
            }
        }

        await tx.CommitAsync(ct);
    }

    private async Task ApplyAsync(
        AlertDecision decision,
        Location location,
        RoomView? room,
        RoomRequirement? requirement,
        RoomExposure? exposure,
        Alert? open,
        Alert? previous,
        DateTime now,
        Counters counters,
        CancellationToken ct)
    {
        switch (decision.Kind)
        {
            case DecisionKind.None:
                return;

            case DecisionKind.Raise:
            {
                var b = decision.Breach!;
                var alert = new Alert
                {
                    LocationId = location.Id,
                    RoomId = room?.Id,
                    Metric = decision.Key.Metric,
                    Direction = decision.Key.Direction,
                    State = AlertState.Open,
                    RaisedAt = now,
                    OccurrenceCount = 1,
                    PeakValue = b.Value,
                    RoomRequirementId = requirement?.Id
                };
                SetEvidence(alert, b, location, room, requirement, exposure, now);
                alert.LastTriggeredAt = now;
                alert.LastNotifiedAt = now;
                alert.Id = await alerts.InsertAsync(alert, ct);
                await AddEventAsync(alert, AlertEventType.Raised, b.Reading?.Id, alert.EvaluationSnapshot, now, ct);
                counters.Raised++;
                return;
            }

            case DecisionKind.Reopen:
            {
                var b = decision.Breach!;
                var alert = previous!;
                alert.State = AlertState.Open;
                alert.ResolvedAt = null;
                alert.ResolutionReason = null;
                alert.ResolvedBy = null;
                alert.ClearSince = null;
                alert.OccurrenceCount++;
                alert.LastTriggeredAt = now;
                alert.LastNotifiedAt = now;
                alert.RoomRequirementId = requirement?.Id;
                alert.PeakValue = Worse(alert.Direction, alert.PeakValue, b.Value);
                if (b.Rule.Severity >= alert.Severity) SetEvidence(alert, b, location, room, requirement, exposure, now);
                alert.LatestReadingId = b.Reading?.Id;
                await alerts.UpdateAsync(alert, ct);
                await AddEventAsync(alert, AlertEventType.Reopened, b.Reading?.Id, Snapshot(b, location, room, requirement, exposure, now), now, ct);
                counters.Reopened++;
                return;
            }

            case DecisionKind.Continue:
            {
                var b = decision.Breach!;
                var alert = open!;
                alert.LastTriggeredAt = now;
                alert.LatestReadingId = b.Reading?.Id;
                alert.OccurrenceCount++;
                alert.ClearSince = null;
                alert.PeakValue = Worse(alert.Direction, alert.PeakValue, b.Value);

                var events = new List<AlertEventType>();
                if (decision.Escalate)
                {
                    SetEvidence(alert, b, location, room, requirement, exposure, now);
                    alert.State = AlertState.Open;          // a more severe situation needs a fresh acknowledgement
                    alert.LastNotifiedAt = now;
                    events.Add(AlertEventType.Escalated);
                    counters.Escalated++;
                }
                if (decision.ForecastConfirmed)
                {
                    if (!decision.Escalate) SetEvidence(alert, b, location, room, requirement, exposure, now);
                    alert.Basis = AlertBasis.Observation;
                    events.Add(AlertEventType.ForecastConfirmed);
                    counters.Confirmed++;
                }
                if (decision.Remind)
                {
                    alert.LastNotifiedAt = now;
                    events.Add(AlertEventType.Reminder);
                    counters.Reminders++;
                }

                await alerts.UpdateAsync(alert, ct);
                foreach (var type in events)
                    await AddEventAsync(alert, type, b.Reading?.Id, Snapshot(b, location, room, requirement, exposure, now), now, ct);
                return;
            }

            case DecisionKind.Clearing:
            {
                var alert = open!;
                if (alert.ClearSince is null)
                {
                    alert.ClearSince = decision.ClearSince;
                    await alerts.UpdateAsync(alert, ct);
                }
                return;
            }

            case DecisionKind.Resolve:
            {
                var alert = open!;
                alert.State = AlertState.Resolved;
                alert.ResolvedAt = now;
                alert.ResolutionReason = decision.ResolutionReason;
                await alerts.UpdateAsync(alert, ct);
                var details = JsonSerializer.Serialize(new { reason = decision.ResolutionReason, clearSince = decision.ClearSince }, Json);
                await AddEventAsync(alert, AlertEventType.Resolved, null, details, now, ct);
                counters.Resolved++;
                return;
            }
        }
    }

    private void SetEvidence(Alert alert, Breach b, Location location, RoomView? room, RoomRequirement? requirement, RoomExposure? exposure, DateTime now)
    {
        alert.AlertRuleId = b.Rule.Id;
        alert.Severity = b.Rule.Severity;
        alert.Basis = b.Basis;
        alert.TriggerReadingId = b.Reading?.Id;
        alert.TriggerValidAt = b.Reading?.ValidAt;
        alert.LatestReadingId = b.Reading?.Id;
        alert.TriggerValue = b.Value;
        alert.ThresholdValue = b.FirePoint;
        alert.Message = BuildMessage(b, location, room, exposure);
        alert.EvaluationSnapshot = Snapshot(b, location, room, requirement, exposure, now);
    }

    /// <summary>
    /// Everything needed to explain the alert months later, frozen at the moment it was decided.
    /// Rules and requirements can change afterwards; this does not.
    /// </summary>
    private static string Snapshot(Breach b, Location location, RoomView? room, RoomRequirement? requirement, RoomExposure? exposure, DateTime now) =>
        JsonSerializer.Serialize(new
        {
            evaluatedAtUtc = now,
            rule = new { b.Rule.Id, b.Rule.Code, b.Rule.Severity, b.Rule.Basis, b.Rule.Margin, b.Rule.ForecastHorizonHours },
            basis = b.Basis.ToString(),
            value = b.Value,
            firePoint = b.FirePoint,
            withstandLimit = b.WithstandLimit,
            reading = b.Reading is null ? null : new { b.Reading.Id, b.Reading.Kind, validAtUtc = b.Reading.ValidAt, fetchedAtUtc = b.Reading.FetchedAt, b.Reading.TemperatureC, b.Reading.HumidityPct, b.Reading.Provider },
            location = new { location.Id, location.Name, location.TimeZone },
            room = room is null ? null : new { room.Id, room.Code, room.HeatBufferC, room.ColdBufferC, room.HumidityBufferPct },
            requirement = requirement is null ? null : new { requirement.Id, requirement.MinTempC, requirement.MaxTempC, requirement.MinHumidityPct, requirement.MaxHumidityPct, effectiveFromUtc = requirement.EffectiveFrom },
            effectiveEnvelope = exposure is null ? null : new { exposure.Envelope.MinTempC, exposure.Envelope.MaxTempC, exposure.Envelope.MinHumidityPct, exposure.Envelope.MaxHumidityPct, narrowedByProducts = exposure.Envelope.LimitedBy }
        }, Json);

    private static string BuildMessage(Breach b, Location location, RoomView? room, RoomExposure? exposure)
    {
        var inv = CultureInfo.InvariantCulture;
        if (b.Rule.Metric == Metric.DataFreshness)
            return b.Value is null
                ? $"No weather data has ever been received for {location.Name}. Rooms there are not being watched; check them manually."
                : $"No weather data for {location.Name} for {b.Value} minutes (limit {b.FirePoint} min). Rooms there are not being watched; check them manually.";

        var unit = b.Rule.Metric == Metric.Temperature ? "°C" : "% RH";
        var what = b.Rule.Metric == Metric.Temperature ? "temperature" : "humidity";
        var side = b.Rule.Direction == Direction.High ? "high" : "low";
        var when = b.Reading is null ? "" : TimeZones.ToLocal(b.Reading.ValidAt, location.TimeZone).ToString("yyyy-MM-dd HH:mm zzz", inv);
        var source = b.Basis == AlertBasis.Forecast ? $"is forecast to reach {b.Value?.ToString("0.0", inv)} {unit} at {when}" : $"is {b.Value?.ToString("0.0", inv)} {unit} (observed {when})";
        var envelope = exposure is null ? "" : b.Rule.Metric == Metric.Temperature
            ? $"{exposure.Envelope.MinTempC.ToString("0.#", inv)}–{exposure.Envelope.MaxTempC.ToString("0.#", inv)} °C"
            : $"{exposure.Envelope.MinHumidityPct.ToString("0.#", inv)}–{exposure.Envelope.MaxHumidityPct.ToString("0.#", inv)} % RH";
        return $"Outside {what} in {location.Name} {source}. Room {room?.Code} must hold {envelope} and is rated for outside {what} up to the limit of " +
               $"{b.WithstandLimit?.ToString("0.0", inv)} {unit}; rule {b.Rule.Code} fires at {b.FirePoint?.ToString("0.0", inv)} {unit} ({side}).";
    }

    private async Task AddEventAsync(Alert alert, AlertEventType type, long? readingId, string? details, DateTime now, CancellationToken ct) =>
        await alerts.AddEventAsync(new AlertEvent
        {
            AlertId = alert.Id,
            EventType = type,
            OccurredAt = now,
            Severity = alert.Severity,
            State = alert.State,
            ReadingId = readingId,
            Details = details
        }, ct);

    private static decimal? Worse(Direction direction, decimal? current, decimal? candidate)
    {
        if (current is null) return candidate;
        if (candidate is null) return current;
        return direction == Direction.Low ? Math.Min(current.Value, candidate.Value) : Math.Max(current.Value, candidate.Value);
    }

    private sealed class Counters
    {
        public int Rooms, Skipped, Raised, Reopened, Escalated, Confirmed, Reminders, Resolved;
        public EvaluationRunResult ToResult() => new(Rooms, Skipped, Raised, Reopened, Escalated, Confirmed, Reminders, Resolved);
    }
}
