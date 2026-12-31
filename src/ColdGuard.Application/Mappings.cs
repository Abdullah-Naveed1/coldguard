using System.Text.Json;
using ColdGuard.Application.Contracts;
using ColdGuard.Domain;
using ColdGuard.Domain.Rules;

namespace ColdGuard.Application;

/// <summary>Entity/view → DTO conversions, kept in one place so controllers stay thin.</summary>
public static class Mappings
{
    public static UserDto ToDto(this User u, IReadOnlyList<int> rooms) =>
        new(u.Id, u.Username, u.DisplayName, u.Role, u.RegionId, u.IsActive, rooms);

    public static RequirementDto ToDto(this RoomRequirement r) =>
        new(r.Id, r.RoomId, r.MinTempC, r.MaxTempC, r.MinHumidityPct, r.MaxHumidityPct, r.EffectiveFrom, r.CreatedBy, r.CreatedAt);

    public static RoomDto ToDto(this RoomView r, RoomRequirement? current) =>
        new(r.Id, r.Code, r.Name, r.LocationId, r.LocationName, r.RegionId, r.CapacityM3, r.Status,
            r.HeatBufferC, r.ColdBufferC, r.HumidityBufferPct, current?.ToDto());

    public static ProductDto ToDto(this Product p) =>
        new(p.Id, p.Sku, p.Name, p.UnitOfMeasure, p.VolumePerUnitM3, p.MinTempC, p.MaxTempC, p.MinHumidityPct, p.MaxHumidityPct, p.IsActive);

    public static MovementDto ToDto(this MovementView m) =>
        new(m.Id, m.RoomId, m.ProductId, m.Sku, m.ProductName, m.Quantity, m.Direction, m.OccurredAt, m.RecordedBy, m.RecordedByName, m.Reference, m.Note);

    public static EnvelopeDto ToDto(this StorageEnvelope e) =>
        new(e.MinTempC, e.MaxTempC, e.MinHumidityPct, e.MaxHumidityPct, e.LimitedBy);

    public static WeatherReadingDto ToDto(this WeatherReading r, string timeZone) =>
        new(r.Id, r.LocationId, r.Kind, r.ValidAt, TimeZones.ToLocal(r.ValidAt, timeZone), r.FetchedAt, r.TemperatureC, r.HumidityPct, r.Provider);

    public static AlertRuleDto ToDto(this AlertRule r) =>
        new(r.Id, r.Code, r.Name, r.Metric, r.Direction, r.Basis, r.Margin, r.ForecastHorizonHours, r.Severity, r.IsActive, r.Description);

    public static AlertDto ToDto(this AlertView a) =>
        new(a.Id, a.LocationId, a.LocationName, a.RoomId, a.RoomCode, a.RuleCode, a.Metric, a.Direction, a.Severity, a.Basis, a.State,
            a.Message, a.RaisedAt, TimeZones.ToLocal(a.RaisedAt, a.TimeZone), a.LastTriggeredAt,
            a.TriggerValue, a.ThresholdValue, a.PeakValue, a.OccurrenceCount, a.TriggerReadingId, a.TriggerValidAt,
            a.ResolvedAt, a.ResolutionReason);

    public static AlertEventDto ToDto(this AlertEventView e) =>
        new(e.Id, e.AlertId, e.EventType, e.OccurredAt, e.Severity, e.State, e.ActorUserId, e.LocationId, e.RoomId, e.RoomCode,
            e.Metric, e.Direction, e.Message, ParseJson(e.Details));

    public static AcknowledgementDto ToDto(this AcknowledgementView a) =>
        new(a.Id, a.UserId, a.Username, a.AcknowledgedAt, a.Note);

    public static WebhookDto ToDto(this WebhookSubscription w) =>
        new(w.Id, w.Name, w.Url, w.MinSeverity, w.IsActive, w.CreatedAt);

    public static JsonElement? ParseJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
