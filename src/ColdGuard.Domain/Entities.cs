namespace ColdGuard.Domain;

// Entities are plain classes that mirror the database tables. Dapper fills them by
// matching snake_case columns to PascalCase properties. All DateTime values are UTC.

public sealed class Region
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
}

public sealed class User
{
    public int Id { get; set; }
    public string Username { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public Role Role { get; set; }
    public int? RegionId { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class Location
{
    public int Id { get; set; }
    public int RegionId { get; set; }
    public string Name { get; set; } = "";
    public string CountryCode { get; set; } = "";
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    /// <summary>IANA time zone id, e.g. "Asia/Karachi". Used only for display, never for storage.</summary>
    public string TimeZone { get; set; } = "UTC";
    /// <summary>Optional provider-specific id. Open-Meteo needs only coordinates, so this is usually null.</summary>
    public string? ProviderKey { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class LocationFetchStatus
{
    public int LocationId { get; set; }
    public DateTime? LastAttemptAt { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public int ConsecutiveFailures { get; set; }
    public string? LastError { get; set; }
}

public sealed class StorageRoom
{
    public int Id { get; set; }
    public int LocationId { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public decimal CapacityM3 { get; set; }
    public RoomStatus Status { get; set; }
    /// <summary>How many degrees above the room's maximum the outside air can be before the plant struggles.</summary>
    public decimal HeatBufferC { get; set; }
    /// <summary>How many degrees below the room's minimum the outside air can be before the room gets too cold.</summary>
    public decimal ColdBufferC { get; set; }
    /// <summary>How many humidity points beyond the room's range the outside air can be.</summary>
    public decimal HumidityBufferPct { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class RoomRequirement
{
    public int Id { get; set; }
    public int RoomId { get; set; }
    public decimal MinTempC { get; set; }
    public decimal MaxTempC { get; set; }
    public decimal MinHumidityPct { get; set; }
    public decimal MaxHumidityPct { get; set; }
    public DateTime EffectiveFrom { get; set; }
    public int CreatedBy { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class Product
{
    public int Id { get; set; }
    public string Sku { get; set; } = "";
    public string Name { get; set; } = "";
    public string UnitOfMeasure { get; set; } = "";
    /// <summary>Space one unit takes in a room, so capacity can be checked across different products.</summary>
    public decimal VolumePerUnitM3 { get; set; }
    public decimal MinTempC { get; set; }
    public decimal MaxTempC { get; set; }
    public decimal? MinHumidityPct { get; set; }
    public decimal? MaxHumidityPct { get; set; }
    public bool IsActive { get; set; }
}

public sealed class StockMovement
{
    public long Id { get; set; }
    public int RoomId { get; set; }
    public int ProductId { get; set; }
    public decimal Quantity { get; set; }
    public MovementDirection Direction { get; set; }
    public DateTime OccurredAt { get; set; }
    public int RecordedBy { get; set; }
    public string? Reference { get; set; }
    public string? Note { get; set; }
}

public sealed class WeatherReading
{
    public long Id { get; set; }
    public int LocationId { get; set; }
    public ReadingKind Kind { get; set; }
    /// <summary>The moment the value describes.</summary>
    public DateTime ValidAt { get; set; }
    /// <summary>The moment we downloaded it.</summary>
    public DateTime FetchedAt { get; set; }
    public decimal TemperatureC { get; set; }
    public decimal HumidityPct { get; set; }
    public string Provider { get; set; } = "";
}

public sealed class AlertRule
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public Metric Metric { get; set; }
    public Direction Direction { get; set; }
    /// <summary>Which kind of reading the rule looks at.</summary>
    public ReadingKind Basis { get; set; }
    /// <summary>
    /// Distance inside the room's withstand limit at which the rule fires.
    /// 3 = fire 3 units before the limit; 0 = fire at the limit; -2 = fire only 2 units beyond it.
    /// </summary>
    public decimal Margin { get; set; }
    /// <summary>Forecast rules only: how far ahead to look.</summary>
    public int? ForecastHorizonHours { get; set; }
    public Severity Severity { get; set; }
    public bool IsActive { get; set; }
    public string? Description { get; set; }
}

public sealed class Alert
{
    public long Id { get; set; }
    public int LocationId { get; set; }
    /// <summary>Null for location-wide alerts (weather data missing for the whole city).</summary>
    public int? RoomId { get; set; }
    public int AlertRuleId { get; set; }
    public Metric Metric { get; set; }
    public Direction Direction { get; set; }
    public Severity Severity { get; set; }
    public AlertBasis Basis { get; set; }
    public AlertState State { get; set; }
    public DateTime RaisedAt { get; set; }
    public DateTime LastTriggeredAt { get; set; }
    public DateTime LastNotifiedAt { get; set; }
    public DateTime? ClearSince { get; set; }
    public long? TriggerReadingId { get; set; }
    /// <summary>Copied from the trigger reading: the hour the condition was observed or predicted for.</summary>
    public DateTime? TriggerValidAt { get; set; }
    public long? LatestReadingId { get; set; }
    public decimal? TriggerValue { get; set; }
    public decimal? ThresholdValue { get; set; }
    public decimal? PeakValue { get; set; }
    public int OccurrenceCount { get; set; }
    public int? RoomRequirementId { get; set; }
    public string? EvaluationSnapshot { get; set; }
    /// <summary>Human-readable explanation, written by the rule engine when the alert is raised or escalated.</summary>
    public string Message { get; set; } = "";
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionReason { get; set; }
    public int? ResolvedBy { get; set; }
}

public sealed class AlertAcknowledgement
{
    public long Id { get; set; }
    public long AlertId { get; set; }
    public int UserId { get; set; }
    public DateTime AcknowledgedAt { get; set; }
    public string? Note { get; set; }
}

public sealed class AlertEvent
{
    public long Id { get; set; }
    public long AlertId { get; set; }
    public AlertEventType EventType { get; set; }
    public DateTime OccurredAt { get; set; }
    public int? ActorUserId { get; set; }
    public Severity Severity { get; set; }
    public AlertState State { get; set; }
    public long? ReadingId { get; set; }
    public string? Details { get; set; }
}

public sealed class WebhookSubscription
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Secret { get; set; } = "";
    public Severity MinSeverity { get; set; }
    public bool IsActive { get; set; }
    public long LastEnqueuedEventId { get; set; }
    public DateTime CreatedAt { get; set; }
}
