namespace ColdGuard.Domain.Rules;

/// <summary>Alerts are de-duplicated per room per (metric, direction): one heat alert, one cold alert…</summary>
public sealed record AlertKey(Metric Metric, Direction Direction)
{
    public override string ToString() => $"{Metric}/{Direction}";
}

/// <summary>The weather data we are willing to act on, already filtered for age.</summary>
public sealed record WeatherWindow(WeatherReading? Observation, IReadOnlyList<WeatherReading> Forecast)
{
    /// <summary>
    /// Drops data that is too old to trust. Stale data is never used to raise or to clear an alert:
    /// "no news" is not evidence that a room is safe.
    /// </summary>
    public static WeatherWindow Create(
        WeatherReading? latestObservation,
        IEnumerable<WeatherReading> latestForecastBatch,
        DateTime nowUtc,
        TimeSpan maxObservationAge,
        TimeSpan maxForecastAge)
    {
        var observation = latestObservation is not null && nowUtc - latestObservation.ValidAt <= maxObservationAge
            ? latestObservation
            : null;

        var forecast = latestForecastBatch
            .Where(f => nowUtc - f.FetchedAt <= maxForecastAge && f.ValidAt > nowUtc)
            .OrderBy(f => f.ValidAt)
            .ToList();

        return new WeatherWindow(observation, forecast);
    }
}

public enum ClearState
{
    /// <summary>Fresh data shows the condition is gone (with hysteresis).</summary>
    Clear,
    /// <summary>Not firing, but still too close to the line to call it over.</summary>
    NotClear,
    /// <summary>We have no fresh observation, so we cannot say.</summary>
    Unknown
}

public sealed record Breach(
    AlertRule Rule,
    AlertBasis Basis,
    WeatherReading? Reading,
    decimal? Value,
    decimal? FirePoint,
    decimal? WithstandLimit)
{
    /// <summary>How far past the point where the rule fires the value is. Bigger = worse.</summary>
    public decimal Exceedance => Value is null || FirePoint is null
        ? 0
        : Rule.Direction == Direction.Low ? FirePoint.Value - Value.Value : Value.Value - FirePoint.Value;
}

public sealed record KeyEvaluation(AlertKey Key, Breach? Breach, ClearState Clear);

/// <summary>
/// Pure function: compares weather against one room's exposure for one alert key.
/// It does not know about existing alerts - that is <see cref="AlertLifecycle"/>'s job.
/// </summary>
public static class RuleEvaluator
{
    public static KeyEvaluation Evaluate(
        AlertKey key,
        IEnumerable<AlertRule> rules,
        RoomExposure exposure,
        WeatherWindow weather,
        decimal hysteresis,
        DateTime nowUtc)
    {
        var applicable = rules
            .Where(r => r.IsActive && r.Metric == key.Metric && r.Direction == key.Direction)
            .ToList();

        var limit = exposure.WithstandLimit(key.Metric, key.Direction);
        var breaches = new List<Breach>();
        var anyFiringWithHysteresis = false;

        foreach (var rule in applicable)
        {
            var candidate = Check(rule, limit, rule.Margin, weather, nowUtc);
            if (candidate is not null) breaches.Add(candidate);

            // Same check with the margin widened: used to decide whether a condition is really over,
            // so a value hovering around the line does not open and close alerts every hour.
            if (Check(rule, limit, rule.Margin + hysteresis, weather, nowUtc) is not null)
                anyFiringWithHysteresis = true;
        }

        var strongest = breaches
            .OrderByDescending(b => b.Rule.Severity)
            .ThenBy(b => b.Basis == AlertBasis.Observation ? 0 : 1)   // what is happening beats what is predicted
            .ThenByDescending(b => b.Exceedance)
            .FirstOrDefault();

        var clear = strongest is not null || anyFiringWithHysteresis
            ? ClearState.NotClear
            : weather.Observation is null ? ClearState.Unknown : ClearState.Clear;

        return new KeyEvaluation(key, strongest, clear);
    }

    /// <summary>The location-wide "we have no recent weather" check.</summary>
    public static KeyEvaluation EvaluateFreshness(AlertRule? staleRule, DateTime? lastSuccessUtc, DateTime nowUtc, TimeSpan staleAfter)
    {
        var key = new AlertKey(Metric.DataFreshness, Direction.None);
        if (staleRule is null || !staleRule.IsActive) return new KeyEvaluation(key, null, ClearState.Clear);

        var isStale = lastSuccessUtc is null || nowUtc - lastSuccessUtc.Value > staleAfter;
        if (!isStale) return new KeyEvaluation(key, null, ClearState.Clear);

        var ageMinutes = lastSuccessUtc is null ? (decimal?)null : (decimal)Math.Round((nowUtc - lastSuccessUtc.Value).TotalMinutes);
        return new KeyEvaluation(key, new Breach(staleRule, AlertBasis.System, null, ageMinutes, (decimal)staleAfter.TotalMinutes, null), ClearState.NotClear);
    }

    private static Breach? Check(AlertRule rule, decimal limit, decimal margin, WeatherWindow weather, DateTime nowUtc)
    {
        var firePoint = rule.Direction == Direction.High ? limit - margin : limit + margin;

        if (rule.Basis == ReadingKind.Observation)
        {
            if (weather.Observation is null) return null;
            var value = ValueOf(weather.Observation, rule.Metric);
            return Fires(rule.Direction, value, firePoint)
                ? new Breach(rule, AlertBasis.Observation, weather.Observation, value, firePoint, limit)
                : null;
        }

        var horizonEnd = nowUtc.AddHours(rule.ForecastHorizonHours ?? 48);
        var inHorizon = weather.Forecast.Where(f => f.ValidAt <= horizonEnd).ToList();
        if (inHorizon.Count == 0) return null;

        // The worst predicted hour inside the horizon is the one that matters.
        var worst = rule.Direction == Direction.High
            ? inHorizon.MaxBy(f => ValueOf(f, rule.Metric))!
            : inHorizon.MinBy(f => ValueOf(f, rule.Metric))!;
        var worstValue = ValueOf(worst, rule.Metric);

        return Fires(rule.Direction, worstValue, firePoint)
            ? new Breach(rule, AlertBasis.Forecast, worst, worstValue, firePoint, limit)
            : null;
    }

    private static bool Fires(Direction direction, decimal value, decimal firePoint) =>
        direction == Direction.High ? value >= firePoint : value <= firePoint;

    public static decimal ValueOf(WeatherReading r, Metric metric) => metric switch
    {
        Metric.Temperature => r.TemperatureC,
        Metric.Humidity => r.HumidityPct,
        _ => throw new ArgumentOutOfRangeException(nameof(metric))
    };
}
