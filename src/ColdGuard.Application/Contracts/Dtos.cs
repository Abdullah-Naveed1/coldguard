using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using ColdGuard.Domain;

namespace ColdGuard.Application.Contracts;

// Request bodies carry DataAnnotations so [ApiController] rejects bad input with a 400 before any
// service code runs. Rules that need the database (unique codes, stock balance…) live in the services.

// ---------- Auth ----------
public sealed record LoginRequest([Required] string Username, [Required] string Password);
public sealed record LoginResponse(string AccessToken, DateTime ExpiresAtUtc, string TokenType, UserDto User);

// ---------- Users ----------
public sealed record UserDto(int Id, string Username, string DisplayName, Role Role, int? RegionId, bool IsActive, IReadOnlyList<int> AssignedRoomIds);

public sealed record CreateUserRequest(
    [Required, StringLength(50, MinimumLength = 3), RegularExpression("^[a-z0-9._-]+$", ErrorMessage = "Use lower-case letters, digits, '.', '_' or '-'.")] string Username,
    [Required, StringLength(100)] string DisplayName,
    [Required, StringLength(128, MinimumLength = 10)] string Password,
    [Required] Role Role,
    int? RegionId);

public sealed record UpdateUserRequest([Required, StringLength(100)] string DisplayName, [Required] Role Role, int? RegionId, bool IsActive);
public sealed record AssignRoomsRequest([Required] IReadOnlyList<int> RoomIds);

// ---------- Regions & locations ----------
public sealed record RegionDto(int Id, string Name);
public sealed record CreateRegionRequest([Required, StringLength(100)] string Name);

public sealed record LocationDto(
    int Id, int RegionId, string RegionName, string Name, string CountryCode,
    decimal Latitude, decimal Longitude, string TimeZone, string? ProviderKey, bool IsActive,
    WeatherFeedStatusDto WeatherFeed);

public sealed record WeatherFeedStatusDto(string Status, DateTime? LastSuccessAtUtc, DateTime? LastAttemptAtUtc, int ConsecutiveFailures, string? LastError, double? AgeMinutes);

public sealed record UpsertLocationRequest(
    [Required] int RegionId,
    [Required, StringLength(100)] string Name,
    [Required, StringLength(2, MinimumLength = 2)] string CountryCode,
    [Range(-90, 90)] decimal Latitude,
    [Range(-180, 180)] decimal Longitude,
    [Required] string TimeZone,
    string? ProviderKey,
    bool IsActive = true);

// ---------- Rooms ----------
public sealed record RequirementDto(int Id, int RoomId, decimal MinTempC, decimal MaxTempC, decimal MinHumidityPct, decimal MaxHumidityPct, DateTime EffectiveFromUtc, int CreatedBy, DateTime CreatedAtUtc);

public sealed record RoomDto(
    int Id, string Code, string Name, int LocationId, string LocationName, int RegionId,
    decimal CapacityM3, RoomStatus Status, decimal HeatBufferC, decimal ColdBufferC, decimal HumidityBufferPct,
    RequirementDto? CurrentRequirement);

public sealed record CreateRoomRequest(
    [Required] int LocationId,
    [Required, StringLength(20), RegularExpression("^[A-Z0-9-]+$", ErrorMessage = "Use upper-case letters, digits and '-'.")] string Code,
    [Required, StringLength(100)] string Name,
    [Range(0.1, 1_000_000)] decimal CapacityM3,
    [Range(0, 100)] decimal HeatBufferC = 25,
    [Range(0, 100)] decimal ColdBufferC = 10,
    [Range(0, 100)] decimal HumidityBufferPct = 10);

public sealed record UpdateRoomRequest(
    [Required, StringLength(100)] string Name,
    [Range(0.1, 1_000_000)] decimal CapacityM3,
    [Range(0, 100)] decimal HeatBufferC,
    [Range(0, 100)] decimal ColdBufferC,
    [Range(0, 100)] decimal HumidityBufferPct);

public sealed record ChangeRoomStatusRequest([Required] RoomStatus Status, [StringLength(500)] string? Reason);

public sealed record AddRequirementRequest(
    [Range(-80, 60)] decimal MinTempC,
    [Range(-80, 60)] decimal MaxTempC,
    [Range(0, 100)] decimal MinHumidityPct,
    [Range(0, 100)] decimal MaxHumidityPct,
    /// <summary>Optional; defaults to now. May be in the future, never in the past (history is immutable).</summary>
    DateTime? EffectiveFromUtc);

// ---------- Products ----------
public sealed record ProductDto(int Id, string Sku, string Name, string UnitOfMeasure, decimal VolumePerUnitM3, decimal MinTempC, decimal MaxTempC, decimal? MinHumidityPct, decimal? MaxHumidityPct, bool IsActive);

public sealed record UpsertProductRequest(
    [Required, StringLength(40)] string Sku,
    [Required, StringLength(150)] string Name,
    [Required, StringLength(20)] string UnitOfMeasure,
    [Range(0.000001, 1000)] decimal VolumePerUnitM3,
    [Range(-80, 60)] decimal MinTempC,
    [Range(-80, 60)] decimal MaxTempC,
    [Range(0, 100)] decimal? MinHumidityPct,
    [Range(0, 100)] decimal? MaxHumidityPct,
    bool IsActive = true);

// ---------- Stock ----------
public sealed record RecordMovementRequest(
    [Required] int ProductId,
    [Range(0.001, 1_000_000_000)] decimal Quantity,
    [Required] MovementDirection Direction,
    [StringLength(100)] string? Reference,
    [StringLength(500)] string? Note);

public sealed record MovementDto(long Id, int RoomId, int ProductId, string Sku, string ProductName, decimal Quantity, MovementDirection Direction, DateTime OccurredAtUtc, int RecordedBy, string RecordedByName, string? Reference, string? Note);

public sealed record StockLineDto(int ProductId, string Sku, string ProductName, string UnitOfMeasure, decimal Quantity, decimal VolumeM3);

public sealed record EnvelopeDto(decimal MinTempC, decimal MaxTempC, decimal MinHumidityPct, decimal MaxHumidityPct, IReadOnlyList<string> NarrowedByProducts);

public sealed record RoomStockDto(int RoomId, string RoomCode, DateTime AtUtc, IReadOnlyList<StockLineDto> Lines, decimal UsedM3, decimal CapacityM3, decimal FreeM3, EnvelopeDto? EffectiveConditions);

// ---------- Weather ----------
public sealed record WeatherReadingDto(long Id, int LocationId, ReadingKind Kind, DateTime ValidAtUtc, DateTimeOffset ValidAtLocal, DateTime FetchedAtUtc, decimal TemperatureC, decimal HumidityPct, string Provider);

public sealed record IngestionRunResult(int LocationsRequested, int LocationsSucceeded, int LocationsFailed, int ReadingsStored, int HttpCalls, EvaluationRunResult Evaluation);

public sealed record EvaluationRunResult(int RoomsEvaluated, int RoomsSkipped, int Raised, int Reopened, int Escalated, int Confirmed, int Reminders, int Resolved);

public sealed record SimulatorOverrideRequest(
    [Required] int LocationId,
    [Range(-60, 60)] decimal TemperatureOffsetC,
    [Range(-100, 100)] decimal HumidityOffsetPct,
    /// <summary>Apply to the forecast only (a predicted heatwave) or to observations as well (it is happening).</summary>
    bool ForecastOnly,
    [Range(1, 240)] int DurationHours = 48);

public sealed record SimulatorFailureRequest(
    /// <summary>None, Timeout, RateLimited or Down.</summary>
    [Required] string Mode);

// ---------- Alerts ----------
public sealed record AlertDto(
    long Id, int LocationId, string LocationName, int? RoomId, string? RoomCode,
    string RuleCode, Metric Metric, Direction Direction, Severity Severity, AlertBasis Basis, AlertState State,
    string Message,
    DateTime RaisedAtUtc, DateTimeOffset RaisedAtLocal, DateTime LastTriggeredAtUtc,
    decimal? TriggerValue, decimal? ThresholdValue, decimal? PeakValue, int OccurrenceCount,
    long? TriggerReadingId, DateTime? TriggerValidAtUtc,
    DateTime? ResolvedAtUtc, string? ResolutionReason);

public sealed record AlertEventDto(
    long Id, long AlertId, AlertEventType EventType, DateTime OccurredAtUtc, Severity Severity, AlertState State,
    int? ActorUserId, int LocationId, int? RoomId, string? RoomCode, Metric Metric, Direction Direction, string Message,
    JsonElement? Details);

public sealed record AlertFeedDto(IReadOnlyList<AlertEventDto> Items, long NextCursor, bool HasMore);

public sealed record AcknowledgeRequest([StringLength(1000)] string? Note);
public sealed record ResolveRequest([StringLength(1000)] string? Note);

public sealed record AcknowledgementDto(long Id, int UserId, string Username, DateTime AcknowledgedAtUtc, string? Note);

public sealed record AlertAuditDto(
    AlertDto Alert,
    AlertRuleDto Rule,
    WeatherReadingDto? TriggerReading,
    RequirementDto? RequirementInForce,
    JsonElement? EvaluationSnapshot,
    IReadOnlyList<AlertEventDto> Timeline,
    IReadOnlyList<AcknowledgementDto> Acknowledgements);

public sealed record ForecastAccuracyDto(DateTime FromUtc, DateTime ToUtc, int ForecastAlerts, int Confirmed, int NotRealised, int Withdrawn, int StillOpen, double? PrecisionPct);

// ---------- Rules ----------
public sealed record AlertRuleDto(int Id, string Code, string Name, Metric Metric, Direction Direction, ReadingKind Basis, decimal Margin, int? ForecastHorizonHours, Severity Severity, bool IsActive, string? Description);

public sealed record UpdateAlertRuleRequest([Range(-50, 50)] decimal Margin, [Range(1, 168)] int? ForecastHorizonHours, [Required] Severity Severity, bool IsActive);

// ---------- Webhooks ----------
public sealed record WebhookDto(int Id, string Name, string Url, Severity MinSeverity, bool IsActive, DateTime CreatedAtUtc);
public sealed record CreateWebhookResponse(WebhookDto Webhook, string Secret);
public sealed record CreateWebhookRequest([Required, StringLength(100)] string Name, [Required, Url] string Url, Severity MinSeverity = Severity.Warning);
public sealed record UpdateWebhookRequest([Required, StringLength(100)] string Name, [Required, Url] string Url, Severity MinSeverity, bool IsActive);
