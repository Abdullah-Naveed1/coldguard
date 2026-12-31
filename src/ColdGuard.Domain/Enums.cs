namespace ColdGuard.Domain;

/// <summary>The roles a user can hold. Stored as text in the database.</summary>
public enum Role
{
    Administrator,
    RegionalManager,
    RoomOperator,
    /// <summary>A machine account for an external system that only reads alerts.</summary>
    Integration
}

public enum RoomStatus
{
    Active,
    Maintenance,
    Offline,
    Decommissioned
}

public enum MovementDirection
{
    In,
    Out
}

public enum ReadingKind
{
    Observation,
    Forecast
}

public enum Metric
{
    Temperature,
    Humidity,
    /// <summary>Not a weather value: "do we have recent weather data at all?"</summary>
    DataFreshness
}

public enum Direction
{
    High,
    Low,
    None
}

/// <summary>Ordered: a larger value is more severe.</summary>
public enum Severity
{
    Warning = 1,
    Critical = 2
}

public enum AlertState
{
    Open,
    Acknowledged,
    Resolved
}

/// <summary>What kind of evidence an alert currently rests on.</summary>
public enum AlertBasis
{
    Observation,
    Forecast,
    System
}

public enum AlertEventType
{
    Raised,
    Escalated,
    ForecastConfirmed,
    Reminder,
    Acknowledged,
    Resolved,
    Reopened
}

public static class ResolutionReasons
{
    public const string ConditionCleared = "ConditionCleared";
    public const string ForecastWithdrawn = "ForecastWithdrawn";
    public const string ForecastNotRealised = "ForecastNotRealised";
    public const string DataRestored = "DataRestored";
    public const string ManuallyResolved = "ManuallyResolved";

    /// <summary>Reasons the system chose by itself; only these may be reopened automatically.</summary>
    public static bool IsAutomatic(string? reason) =>
        reason is ConditionCleared or ForecastWithdrawn or ForecastNotRealised or DataRestored;
}
