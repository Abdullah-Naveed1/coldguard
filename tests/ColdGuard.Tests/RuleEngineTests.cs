using ColdGuard.Domain;
using ColdGuard.Domain.Rules;
using Xunit;

namespace ColdGuard.Tests;

// The rule engine is pure C# with no database, so its behaviour can be pinned down exactly.

public class StorageEnvelopeTests
{
    [Fact]
    public void Stored_products_narrow_the_room_requirement()
    {
        var envelope = StorageEnvelope.Compute(Data.Requirement(2, 8), new[] { Data.Product("INS", 2, 6), Data.Product("VAC", 2, 8) });

        Assert.Equal(2m, envelope.MinTempC);
        Assert.Equal(6m, envelope.MaxTempC);
        Assert.Equal("INS", Assert.Single(envelope.LimitedBy));
        Assert.False(envelope.IsEmpty);
    }

    [Fact]
    public void Incompatible_products_give_an_empty_envelope()
    {
        var envelope = StorageEnvelope.Compute(Data.Requirement(2, 8), Array.Empty<Product>()).With(Data.Product("ICE", -25, -18));
        Assert.True(envelope.IsEmpty);
    }

    [Fact]
    public void Products_without_humidity_limits_do_not_change_humidity()
    {
        var envelope = StorageEnvelope.Compute(Data.Requirement(2, 8, 35, 70), new[] { Data.Product("VAC", 2, 8) });
        Assert.Equal(35m, envelope.MinHumidityPct);
        Assert.Equal(70m, envelope.MaxHumidityPct);
    }

    [Theory]
    [InlineData(Metric.Temperature, Direction.High, 38)]   // max 8 + heat buffer 30
    [InlineData(Metric.Temperature, Direction.Low, -10)]   // min 2 - cold buffer 12
    [InlineData(Metric.Humidity, Direction.High, 90)]      // max 70 + 20
    [InlineData(Metric.Humidity, Direction.Low, 15)]       // min 35 - 20
    public void Withstand_limit_is_envelope_plus_buffer(Metric metric, Direction direction, decimal expected)
    {
        var exposure = Data.Exposure(minT: 2, maxT: 8);
        Assert.Equal(expected, exposure.WithstandLimit(metric, direction));
    }
}

public class RuleEvaluatorTests
{
    private static readonly AlertKey Heat = new(Metric.Temperature, Direction.High);

    [Fact]
    public void Nothing_fires_in_normal_weather()
    {
        var result = Evaluate(Heat, observed: 25);
        Assert.Null(result.Breach);
        Assert.Equal(ClearState.Clear, result.Clear);
    }

    [Fact]
    public void Warning_fires_within_margin_of_limit()
    {
        // limit 38, warning margin 3 -> fires at 35
        var result = Evaluate(Heat, observed: 35.5m);
        Assert.NotNull(result.Breach);
        Assert.Equal(Severity.Warning, result.Breach!.Rule.Severity);
        Assert.Equal(35m, result.Breach.FirePoint);
    }

    [Fact]
    public void Critical_beats_warning_when_both_fire()
    {
        var result = Evaluate(Heat, observed: 39);
        Assert.Equal("TEMP_HIGH_OBS_CRIT", result.Breach!.Rule.Code);
    }

    [Fact]
    public void Forecast_rule_uses_the_worst_hour_inside_its_horizon_only()
    {
        // 50 °C is predicted, but beyond the 48 h horizon: ignored. 39 °C at +10 h is inside: warning.
        var result = Evaluate(Heat, observed: 20, forecast: new[] { (10, 39m), (60, 50m) });
        Assert.Equal(AlertBasis.Forecast, result.Breach!.Basis);
        Assert.Equal(39m, result.Breach.Value);
    }

    [Fact]
    public void Observation_beats_forecast_at_equal_severity()
    {
        var result = Evaluate(Heat, observed: 36, forecast: new[] { (5, 37m) });
        Assert.Equal(AlertBasis.Observation, result.Breach!.Basis);
    }

    [Fact]
    public void Value_just_below_fire_point_is_not_clear_because_of_hysteresis()
    {
        // fires at 35; with 1 °C hysteresis it is only "clear" below 34
        var result = Evaluate(Heat, observed: 34.5m);
        Assert.Null(result.Breach);
        Assert.Equal(ClearState.NotClear, result.Clear);
    }

    [Fact]
    public void Without_a_fresh_observation_clear_state_is_unknown()
    {
        var result = Evaluate(Heat, observed: null);
        Assert.Equal(ClearState.Unknown, result.Clear);
    }

    [Fact]
    public void Stale_observation_is_ignored()
    {
        var now = Data.Now;
        var old = Data.Reading(ReadingKind.Observation, now.AddHours(-5), 45);
        var window = WeatherWindow.Create(old, Array.Empty<WeatherReading>(), now, TimeSpan.FromHours(2), TimeSpan.FromHours(12));
        Assert.Null(window.Observation);
    }

    [Fact]
    public void Old_forecast_fetch_is_ignored()
    {
        var now = Data.Now;
        var forecast = new[] { Data.Reading(ReadingKind.Forecast, now.AddHours(3), 45, fetchedAt: now.AddHours(-20)) };
        var window = WeatherWindow.Create(null, forecast, now, TimeSpan.FromHours(2), TimeSpan.FromHours(12));
        Assert.Empty(window.Forecast);
    }

    [Fact]
    public void Cold_rule_fires_below_cold_limit()
    {
        // min 2 - buffer 12 = -10; warning margin 2 -> fires at -8
        var result = Evaluate(new AlertKey(Metric.Temperature, Direction.Low), observed: -8.5m);
        Assert.Equal(Severity.Warning, result.Breach!.Rule.Severity);
    }

    [Fact]
    public void Data_freshness_fires_only_after_the_stale_limit()
    {
        var rule = Data.Rules.Single(r => r.Metric == Metric.DataFreshness);
        Assert.Null(RuleEvaluator.EvaluateFreshness(rule, Data.Now.AddMinutes(-60), Data.Now, TimeSpan.FromMinutes(180)).Breach);
        Assert.NotNull(RuleEvaluator.EvaluateFreshness(rule, Data.Now.AddMinutes(-200), Data.Now, TimeSpan.FromMinutes(180)).Breach);
    }

    private static KeyEvaluation Evaluate(AlertKey key, decimal? observed, (int Hours, decimal Value)[]? forecast = null)
    {
        var now = Data.Now;
        var obs = observed is null ? null : Data.Reading(ReadingKind.Observation, now.AddMinutes(-10), observed.Value, humidity: 50);
        var fc = (forecast ?? Array.Empty<(int, decimal)>()).Select(f => Data.Reading(ReadingKind.Forecast, now.AddHours(f.Hours), f.Value, fetchedAt: now.AddMinutes(-5)));
        var window = WeatherWindow.Create(obs, fc, now, TimeSpan.FromHours(2), TimeSpan.FromHours(12));
        return RuleEvaluator.Evaluate(key, Data.Rules, Data.Exposure(2, 8), window, 1.0m, now);
    }
}

public class AlertLifecycleTests
{
    private static readonly AlertPolicy Policy = new();
    private static readonly AlertKey Heat = new(Metric.Temperature, Direction.High);

    [Fact]
    public void New_breach_without_an_alert_raises()
    {
        var decision = AlertLifecycle.Decide(Breaching(Severity.Warning), null, null, Policy, Data.Now);
        Assert.Equal(DecisionKind.Raise, decision.Kind);
    }

    [Fact]
    public void Continuing_breach_updates_the_same_alert_instead_of_raising_another()
    {
        var open = Data.Alert(Severity.Warning, AlertState.Open, lastNotified: Data.Now.AddMinutes(-30));
        var decision = AlertLifecycle.Decide(Breaching(Severity.Warning), open, null, Policy, Data.Now);
        Assert.Equal(DecisionKind.Continue, decision.Kind);
        Assert.False(decision.Escalate);
        Assert.False(decision.Remind);
    }

    [Fact]
    public void Four_days_of_heatwave_produce_one_alert_and_a_few_reminders()
    {
        Alert? alert = null;
        int raised = 0, reminders = 0;
        for (var hour = 0; hour < 96; hour++)
        {
            var now = Data.Now.AddHours(hour);
            var d = AlertLifecycle.Decide(Breaching(Severity.Warning), alert, null, Policy, now);
            if (d.Kind == DecisionKind.Raise) { raised++; alert = Data.Alert(Severity.Warning, AlertState.Open, lastNotified: now); }
            if (d.Remind) { reminders++; alert!.LastNotifiedAt = now; }
        }
        Assert.Equal(1, raised);
        Assert.Equal(15, reminders);   // every 6 h while nobody acknowledges: 96/6 - 1

        // Once acknowledged, reminders stop.
        alert!.State = AlertState.Acknowledged;
        var after = AlertLifecycle.Decide(Breaching(Severity.Warning), alert, null, Policy, Data.Now.AddHours(200));
        Assert.False(after.Remind);
    }

    [Fact]
    public void Higher_severity_escalates_the_existing_alert()
    {
        var open = Data.Alert(Severity.Warning, AlertState.Acknowledged, lastNotified: Data.Now);
        var decision = AlertLifecycle.Decide(Breaching(Severity.Critical), open, null, Policy, Data.Now);
        Assert.Equal(DecisionKind.Continue, decision.Kind);
        Assert.True(decision.Escalate);
    }

    [Fact]
    public void Observation_after_forecast_alert_is_a_confirmation()
    {
        var open = Data.Alert(Severity.Warning, AlertState.Open, lastNotified: Data.Now, basis: AlertBasis.Forecast);
        var decision = AlertLifecycle.Decide(Breaching(Severity.Warning, AlertBasis.Observation), open, null, Policy, Data.Now);
        Assert.True(decision.ForecastConfirmed);
    }

    [Fact]
    public void Clear_condition_waits_for_the_hold_time_then_resolves()
    {
        var open = Data.Alert(Severity.Warning, AlertState.Open, lastNotified: Data.Now);
        var clear = new KeyEvaluation(Heat, null, ClearState.Clear);

        var first = AlertLifecycle.Decide(clear, open, null, Policy, Data.Now);
        Assert.Equal(DecisionKind.Clearing, first.Kind);

        open.ClearSince = first.ClearSince;
        var tooSoon = AlertLifecycle.Decide(clear, open, null, Policy, Data.Now.AddMinutes(30));
        Assert.Equal(DecisionKind.Clearing, tooSoon.Kind);

        var later = AlertLifecycle.Decide(clear, open, null, Policy, Data.Now.AddMinutes(61));
        Assert.Equal(DecisionKind.Resolve, later.Kind);
        Assert.Equal(ResolutionReasons.ConditionCleared, later.ResolutionReason);
    }

    [Fact]
    public void Missing_data_never_resolves_an_alert()
    {
        var open = Data.Alert(Severity.Critical, AlertState.Open, lastNotified: Data.Now);
        open.ClearSince = Data.Now.AddHours(-5);
        var decision = AlertLifecycle.Decide(new KeyEvaluation(Heat, null, ClearState.Unknown), open, null, Policy, Data.Now);
        Assert.Equal(DecisionKind.None, decision.Kind);
    }

    [Fact]
    public void Forecast_alert_whose_hour_passed_without_breach_is_not_realised()
    {
        var open = Data.Alert(Severity.Warning, AlertState.Open, lastNotified: Data.Now, basis: AlertBasis.Forecast);
        open.TriggerValidAt = Data.Now.AddHours(-1);
        open.ClearSince = Data.Now.AddHours(-2);
        var decision = AlertLifecycle.Decide(new KeyEvaluation(Heat, null, ClearState.Clear), open, null, Policy, Data.Now);
        Assert.Equal(ResolutionReasons.ForecastNotRealised, decision.ResolutionReason);
    }

    [Fact]
    public void Forecast_alert_withdrawn_before_its_hour_is_withdrawn()
    {
        var open = Data.Alert(Severity.Warning, AlertState.Open, lastNotified: Data.Now, basis: AlertBasis.Forecast);
        open.TriggerValidAt = Data.Now.AddHours(20);
        open.ClearSince = Data.Now.AddHours(-2);
        var decision = AlertLifecycle.Decide(new KeyEvaluation(Heat, null, ClearState.Clear), open, null, Policy, Data.Now);
        Assert.Equal(ResolutionReasons.ForecastWithdrawn, decision.ResolutionReason);
    }

    [Fact]
    public void Breach_soon_after_automatic_resolve_reopens_instead_of_duplicating()
    {
        var resolved = Data.Alert(Severity.Warning, AlertState.Resolved, lastNotified: Data.Now.AddHours(-3));
        resolved.ResolvedAt = Data.Now.AddHours(-2);
        resolved.ResolutionReason = ResolutionReasons.ConditionCleared;
        var decision = AlertLifecycle.Decide(Breaching(Severity.Warning), null, resolved, Policy, Data.Now);
        Assert.Equal(DecisionKind.Reopen, decision.Kind);
    }

    [Fact]
    public void Breach_after_a_manual_resolve_raises_a_new_alert()
    {
        var resolved = Data.Alert(Severity.Warning, AlertState.Resolved, lastNotified: Data.Now.AddHours(-3));
        resolved.ResolvedAt = Data.Now.AddHours(-1);
        resolved.ResolutionReason = ResolutionReasons.ManuallyResolved;
        var decision = AlertLifecycle.Decide(Breaching(Severity.Warning), null, resolved, Policy, Data.Now);
        Assert.Equal(DecisionKind.Raise, decision.Kind);
    }

    private static KeyEvaluation Breaching(Severity severity, AlertBasis basis = AlertBasis.Observation)
    {
        var rule = Data.Rules.First(r => r.Metric == Metric.Temperature && r.Direction == Direction.High && r.Severity == severity);
        return new KeyEvaluation(Heat, new Breach(rule, basis, null, 40, 35, 38), ClearState.NotClear);
    }
}

public class TimeZoneTests
{
    [Fact]
    public void Utc_instant_is_shown_in_the_location_wall_clock()
    {
        var local = Application.TimeZones.ToLocal(new DateTime(2026, 12, 18, 19, 0, 0, DateTimeKind.Utc), "Asia/Karachi");
        Assert.Equal(TimeSpan.FromHours(5), local.Offset);
        Assert.Equal(0, local.Hour);   // 19:00 UTC is midnight in Karachi
    }

    [Fact]
    public void Daylight_saving_is_handled_by_the_zone_database()
    {
        var summer = Application.TimeZones.ToLocal(new DateTime(2026, 7, 1, 12, 0, 0, DateTimeKind.Utc), "Europe/London");
        var winter = Application.TimeZones.ToLocal(new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc), "Europe/London");
        Assert.Equal(TimeSpan.FromHours(1), summer.Offset);
        Assert.Equal(TimeSpan.Zero, winter.Offset);
    }
}

/// <summary>Test data mirroring the seeded rules (0002_alert_rules.sql).</summary>
internal static class Data
{
    public static readonly DateTime Now = new(2026, 12, 18, 9, 0, 0, DateTimeKind.Utc);

    public static readonly AlertRule[] Rules =
    {
        Rule(1, "TEMP_HIGH_OBS_WARN", Metric.Temperature, Direction.High, ReadingKind.Observation, 3, null, Severity.Warning),
        Rule(2, "TEMP_HIGH_OBS_CRIT", Metric.Temperature, Direction.High, ReadingKind.Observation, 0, null, Severity.Critical),
        Rule(3, "TEMP_HIGH_FC_WARN", Metric.Temperature, Direction.High, ReadingKind.Forecast, 0, 48, Severity.Warning),
        Rule(4, "TEMP_HIGH_FC_CRIT", Metric.Temperature, Direction.High, ReadingKind.Forecast, -3, 24, Severity.Critical),
        Rule(5, "TEMP_LOW_OBS_WARN", Metric.Temperature, Direction.Low, ReadingKind.Observation, 2, null, Severity.Warning),
        Rule(6, "TEMP_LOW_OBS_CRIT", Metric.Temperature, Direction.Low, ReadingKind.Observation, 0, null, Severity.Critical),
        Rule(12, "DATA_STALE", Metric.DataFreshness, Direction.None, ReadingKind.Observation, 0, null, Severity.Warning),
    };

    private static AlertRule Rule(int id, string code, Metric m, Direction d, ReadingKind basis, decimal margin, int? horizon, Severity s) =>
        new() { Id = id, Code = code, Metric = m, Direction = d, Basis = basis, Margin = margin, ForecastHorizonHours = horizon, Severity = s, IsActive = true };

    public static RoomRequirement Requirement(decimal minT, decimal maxT, decimal minH = 35, decimal maxH = 70) =>
        new() { Id = 1, RoomId = 1, MinTempC = minT, MaxTempC = maxT, MinHumidityPct = minH, MaxHumidityPct = maxH };

    public static Product Product(string sku, decimal minT, decimal maxT) =>
        new() { Sku = sku, MinTempC = minT, MaxTempC = maxT, IsActive = true };

    public static RoomExposure Exposure(decimal minT, decimal maxT) =>
        new(StorageEnvelope.Compute(Requirement(minT, maxT), Array.Empty<Product>()), HeatBufferC: 30, ColdBufferC: 12, HumidityBufferPct: 20);

    public static WeatherReading Reading(ReadingKind kind, DateTime validAt, decimal temp, decimal humidity = 50, DateTime? fetchedAt = null) =>
        new() { Kind = kind, ValidAt = validAt, FetchedAt = fetchedAt ?? validAt, TemperatureC = temp, HumidityPct = humidity, LocationId = 1 };

    public static Alert Alert(Severity severity, AlertState state, DateTime lastNotified, AlertBasis basis = AlertBasis.Observation) =>
        new() { Id = 42, Severity = severity, State = state, Basis = basis, LastNotifiedAt = lastNotified, Metric = Metric.Temperature, Direction = Direction.High };
}
