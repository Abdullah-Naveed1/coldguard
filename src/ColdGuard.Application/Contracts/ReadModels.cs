using ColdGuard.Domain;

namespace ColdGuard.Application.Contracts;

// Shapes returned by repository queries that join several tables.

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Page, int PageSize, long TotalCount)
{
    public int TotalPages => PageSize == 0 ? 0 : (int)Math.Ceiling(TotalCount / (double)PageSize);
}

public sealed class LocationView
{
    public int Id { get; set; }
    public int RegionId { get; set; }
    public string RegionName { get; set; } = "";
    public string Name { get; set; } = "";
    public string CountryCode { get; set; } = "";
    public decimal Latitude { get; set; }
    public decimal Longitude { get; set; }
    public string TimeZone { get; set; } = "";
    public string? ProviderKey { get; set; }
    public bool IsActive { get; set; }
    public DateTime? LastSuccessAt { get; set; }
    public DateTime? LastAttemptAt { get; set; }
    public int ConsecutiveFailures { get; set; }
    public string? LastError { get; set; }
}

public sealed class RoomView
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public int LocationId { get; set; }
    public string LocationName { get; set; } = "";
    public string TimeZone { get; set; } = "";
    public int RegionId { get; set; }
    public decimal CapacityM3 { get; set; }
    public RoomStatus Status { get; set; }
    public decimal HeatBufferC { get; set; }
    public decimal ColdBufferC { get; set; }
    public decimal HumidityBufferPct { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    public StorageRoom ToEntity() => new()
    {
        Id = Id, Code = Code, Name = Name, LocationId = LocationId, CapacityM3 = CapacityM3, Status = Status,
        HeatBufferC = HeatBufferC, ColdBufferC = ColdBufferC, HumidityBufferPct = HumidityBufferPct,
        CreatedAt = CreatedAt, UpdatedAt = UpdatedAt
    };
}

public sealed class StockBalance
{
    public int ProductId { get; set; }
    public string Sku { get; set; } = "";
    public string ProductName { get; set; } = "";
    public string UnitOfMeasure { get; set; } = "";
    public decimal VolumePerUnitM3 { get; set; }
    public decimal Quantity { get; set; }
}

public sealed class MovementView
{
    public long Id { get; set; }
    public int RoomId { get; set; }
    public int ProductId { get; set; }
    public string Sku { get; set; } = "";
    public string ProductName { get; set; } = "";
    public decimal Quantity { get; set; }
    public MovementDirection Direction { get; set; }
    public DateTime OccurredAt { get; set; }
    public int RecordedBy { get; set; }
    public string RecordedByName { get; set; } = "";
    public string? Reference { get; set; }
    public string? Note { get; set; }
}

public sealed class AlertView
{
    public long Id { get; set; }
    public int LocationId { get; set; }
    public string LocationName { get; set; } = "";
    public string TimeZone { get; set; } = "";
    public int RegionId { get; set; }
    public int? RoomId { get; set; }
    public string? RoomCode { get; set; }
    public int AlertRuleId { get; set; }
    public string RuleCode { get; set; } = "";
    public Metric Metric { get; set; }
    public Direction Direction { get; set; }
    public Severity Severity { get; set; }
    public AlertBasis Basis { get; set; }
    public AlertState State { get; set; }
    public string Message { get; set; } = "";
    public DateTime RaisedAt { get; set; }
    public DateTime LastTriggeredAt { get; set; }
    public DateTime? ClearSince { get; set; }
    public long? TriggerReadingId { get; set; }
    public DateTime? TriggerValidAt { get; set; }
    public decimal? TriggerValue { get; set; }
    public decimal? ThresholdValue { get; set; }
    public decimal? PeakValue { get; set; }
    public int OccurrenceCount { get; set; }
    public int? RoomRequirementId { get; set; }
    public string? EvaluationSnapshot { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public string? ResolutionReason { get; set; }
    public int? ResolvedBy { get; set; }
}

public sealed class AlertEventView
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
    public int LocationId { get; set; }
    public int? RoomId { get; set; }
    public string? RoomCode { get; set; }
    public string LocationName { get; set; } = "";
    public Metric Metric { get; set; }
    public Direction Direction { get; set; }
    public string Message { get; set; } = "";
}

public sealed class AcknowledgementView
{
    public long Id { get; set; }
    public long AlertId { get; set; }
    public int UserId { get; set; }
    public string Username { get; set; } = "";
    public DateTime AcknowledgedAt { get; set; }
    public string? Note { get; set; }
}

public sealed class PendingDelivery
{
    public long DeliveryId { get; set; }
    public int SubscriptionId { get; set; }
    public long AlertEventId { get; set; }
    public int AttemptCount { get; set; }
}

public sealed class DeliveryView
{
    public long Id { get; set; }
    public long AlertEventId { get; set; }
    public string Status { get; set; } = "";
    public int AttemptCount { get; set; }
    public DateTime? NextAttemptAt { get; set; }
    public int? LastStatusCode { get; set; }
    public string? LastError { get; set; }
    public DateTime? DeliveredAt { get; set; }
}

public sealed class ForecastOutcome
{
    public long AlertId { get; set; }
    public string RuleCode { get; set; } = "";
    public bool Confirmed { get; set; }
    public string? ResolutionReason { get; set; }
    public AlertState State { get; set; }
}

public sealed class AlertQuery
{
    /// <summary>Open, Acknowledged, Resolved, or "Active" (= Open + Acknowledged). Default Active.</summary>
    public string? State { get; set; }
    public int? RoomId { get; set; }
    public int? LocationId { get; set; }
    public Severity? Severity { get; set; }
    /// <summary>Raised at or after (UTC).</summary>
    public DateTime? From { get; set; }
    /// <summary>Raised before (UTC).</summary>
    public DateTime? To { get; set; }
    public int Page { get; set; } = 1;
    public int PageSize { get; set; } = 50;
}
