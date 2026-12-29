namespace ColdGuard.Domain.Rules;

/// <summary>Tunable numbers for alert storms. Bound from configuration ("Alerting" section).</summary>
public sealed class AlertPolicy
{
    /// <summary>How much better than the firing point a value must be before we call the condition over.</summary>
    public decimal TemperatureHysteresisC { get; set; } = 1.0m;
    public decimal HumidityHysteresisPct { get; set; } = 3.0m;
    /// <summary>A condition must stay clear this long before the alert auto-resolves.</summary>
    public TimeSpan ClearHold { get; set; } = TimeSpan.FromMinutes(60);
    /// <summary>If the same condition returns this soon after an automatic resolve, reopen instead of raising new.</summary>
    public TimeSpan ReopenWindow { get; set; } = TimeSpan.FromHours(6);
    /// <summary>Unacknowledged alerts produce a reminder event this often.</summary>
    public TimeSpan WarningReminderInterval { get; set; } = TimeSpan.FromHours(6);
    public TimeSpan CriticalReminderInterval { get; set; } = TimeSpan.FromHours(1);

    public decimal HysteresisFor(Metric metric) => metric == Metric.Humidity ? HumidityHysteresisPct : TemperatureHysteresisC;
    public TimeSpan ReminderFor(Severity severity) => severity == Severity.Critical ? CriticalReminderInterval : WarningReminderInterval;
}

public enum DecisionKind
{
    /// <summary>Nothing to do.</summary>
    None,
    /// <summary>Create a new alert.</summary>
    Raise,
    /// <summary>Bring back a recently auto-resolved alert instead of creating a duplicate.</summary>
    Reopen,
    /// <summary>Alert already open and condition still present: update it, emit nothing unless flagged.</summary>
    Continue,
    /// <summary>Condition looks clear: start (or keep) the clear-hold timer.</summary>
    Clearing,
    /// <summary>Clear long enough: resolve automatically.</summary>
    Resolve
}

public sealed record AlertDecision(
    DecisionKind Kind,
    AlertKey Key,
    long? AlertId,
    Breach? Breach,
    bool Escalate = false,
    bool ForecastConfirmed = false,
    bool Remind = false,
    bool BreachResumed = false,
    DateTime? ClearSince = null,
    string? ResolutionReason = null);

/// <summary>
/// Pure function deciding what happens to the alert for one key. This is where alert storms are prevented:
/// at most one unresolved alert per room per key; a continuing condition updates that alert instead of
/// creating new ones; severity only goes up; clearing needs hysteresis plus a hold time.
/// </summary>
public static class AlertLifecycle
{
    public static AlertDecision Decide(
        KeyEvaluation evaluation,
        Alert? unresolved,
        Alert? lastResolved,
        AlertPolicy policy,
        DateTime nowUtc,
        TimeSpan? clearHoldOverride = null)
    {
        var key = evaluation.Key;
        var breach = evaluation.Breach;

        if (breach is not null)
        {
            if (unresolved is null)
            {
                var canReopen = lastResolved is { ResolvedAt: not null }
                                && ResolutionReasons.IsAutomatic(lastResolved.ResolutionReason)
                                && nowUtc - lastResolved.ResolvedAt.Value <= policy.ReopenWindow;
                return canReopen
                    ? new AlertDecision(DecisionKind.Reopen, key, lastResolved!.Id, breach,
                        Escalate: breach.Rule.Severity > lastResolved.Severity)
                    : new AlertDecision(DecisionKind.Raise, key, null, breach);
            }

            var escalate = breach.Rule.Severity > unresolved.Severity;
            var confirmed = unresolved.Basis == AlertBasis.Forecast && breach.Basis == AlertBasis.Observation;
            var remind = !escalate
                         && unresolved.State == AlertState.Open
                         && nowUtc - unresolved.LastNotifiedAt >= policy.ReminderFor(unresolved.Severity);

            return new AlertDecision(DecisionKind.Continue, key, unresolved.Id, breach,
                Escalate: escalate, ForecastConfirmed: confirmed, Remind: remind,
                BreachResumed: unresolved.ClearSince is not null);
        }

        if (unresolved is null) return new AlertDecision(DecisionKind.None, key, null, null);

        // Missing data never resolves anything.
        if (evaluation.Clear != ClearState.Clear) return new AlertDecision(DecisionKind.None, key, unresolved.Id, null);

        var hold = clearHoldOverride ?? policy.ClearHold;
        var clearSince = unresolved.ClearSince ?? nowUtc;
        if (nowUtc - clearSince < hold)
            return new AlertDecision(DecisionKind.Clearing, key, unresolved.Id, null, ClearSince: clearSince);

        return new AlertDecision(DecisionKind.Resolve, key, unresolved.Id, null,
            ClearSince: clearSince, ResolutionReason: ReasonFor(unresolved, nowUtc));
    }

    private static string ReasonFor(Alert alert, DateTime nowUtc) => alert.Basis switch
    {
        AlertBasis.System => ResolutionReasons.DataRestored,
        // A forecast alert that never got confirmed: either the predicted hour has passed without
        // the observation breaching (not realised) or a newer forecast stopped predicting it (withdrawn).
        AlertBasis.Forecast => alert.TriggerValidAt is { } validAt && validAt <= nowUtc
            ? ResolutionReasons.ForecastNotRealised
            : ResolutionReasons.ForecastWithdrawn,
        _ => ResolutionReasons.ConditionCleared
    };
}
