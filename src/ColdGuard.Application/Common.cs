using ColdGuard.Application.Abstractions;
using ColdGuard.Domain;

namespace ColdGuard.Application;

// ---------- Errors ----------
// Services throw these; one exception handler in the Api turns them into RFC 7807 problem responses.

public abstract class AppException(string message) : Exception(message)
{
    public abstract int StatusCode { get; }
    public abstract string Title { get; }
}

public sealed class NotFoundException(string what, object id) : AppException($"{what} {id} was not found.")
{
    public override int StatusCode => 404;
    public override string Title => "Not found";
}

/// <summary>The request is valid but conflicts with current state (stock too low, alert already resolved…).</summary>
public sealed class ConflictException(string message) : AppException(message)
{
    public override int StatusCode => 409;
    public override string Title => "Conflict";
}

/// <summary>Authenticated, but this user's role or scope does not cover the resource.</summary>
public sealed class ForbiddenException(string message) : AppException(message)
{
    public override int StatusCode => 403;
    public override string Title => "Forbidden";
}

public sealed class ValidationException(IDictionary<string, string[]> errors)
    : AppException("One or more validation errors occurred.")
{
    public ValidationException(string field, string error) : this(new Dictionary<string, string[]> { [field] = new[] { error } }) { }
    public IDictionary<string, string[]> Errors { get; } = errors;
    public override int StatusCode => 400;
    public override string Title => "Validation failed";
}

public sealed class InvalidCredentialsException() : AppException("Invalid username or password.")
{
    public override int StatusCode => 401;
    public override string Title => "Unauthorized";
}

// ---------- Options ----------

public sealed class WeatherOptions
{
    public const string Section = "Weather";
    /// <summary>"OpenMeteo" (real public API) or "Simulated" (offline demo and tests).</summary>
    public string Provider { get; set; } = "OpenMeteo";
    public bool SchedulerEnabled { get; set; } = true;
    public int FetchIntervalMinutes { get; set; } = 60;
    public int ForecastHours { get; set; } = 72;
    /// <summary>How many locations go into one HTTP request.</summary>
    public int BatchSize { get; set; } = 50;
    public string OpenMeteoBaseUrl { get; set; } = "https://api.open-meteo.com/";
    public int RequestTimeoutSeconds { get; set; } = 15;
    public int MaxRetries { get; set; } = 3;
    public int CircuitBreakerFailures { get; set; } = 5;
    public int CircuitBreakerOpenSeconds { get; set; } = 300;
    public int ForecastRetentionDays { get; set; } = 90;
}

public sealed class AlertingOptions
{
    public const string Section = "Alerting";
    /// <summary>An observation older than this is ignored.</summary>
    public int MaxObservationAgeMinutes { get; set; } = 120;
    /// <summary>A forecast fetched longer ago than this is ignored.</summary>
    public int MaxForecastAgeHours { get; set; } = 12;
    /// <summary>No successful fetch for this long raises the location-wide DATA_STALE alert.</summary>
    public int StaleAfterMinutes { get; set; } = 180;
    public decimal TemperatureHysteresisC { get; set; } = 1.0m;
    public decimal HumidityHysteresisPct { get; set; } = 3.0m;
    public int ClearHoldMinutes { get; set; } = 60;
    public int ReopenWindowHours { get; set; } = 6;
    public int WarningReminderHours { get; set; } = 6;
    public int CriticalReminderMinutes { get; set; } = 60;

    public Domain.Rules.AlertPolicy ToPolicy() => new()
    {
        TemperatureHysteresisC = TemperatureHysteresisC,
        HumidityHysteresisPct = HumidityHysteresisPct,
        ClearHold = TimeSpan.FromMinutes(ClearHoldMinutes),
        ReopenWindow = TimeSpan.FromHours(ReopenWindowHours),
        WarningReminderInterval = TimeSpan.FromHours(WarningReminderHours),
        CriticalReminderInterval = TimeSpan.FromMinutes(CriticalReminderMinutes)
    };
}

public sealed class WebhookOptions
{
    public const string Section = "Webhooks";
    public bool DispatcherEnabled { get; set; } = true;
    public int PollSeconds { get; set; } = 10;
    public int MaxAttempts { get; set; } = 8;
    public int TimeoutSeconds { get; set; } = 10;
}

// ---------- Time ----------

public static class TimeZones
{
    /// <summary>
    /// Converts a stored UTC instant to the wall-clock time of a location, for display only.
    /// .NET 6+ understands IANA ids ("Asia/Karachi") on Windows, Linux and macOS.
    /// </summary>
    public static DateTimeOffset ToLocal(DateTime utc, string timeZoneId)
    {
        var tz = Find(timeZoneId);
        var asUtc = DateTime.SpecifyKind(utc, DateTimeKind.Utc);
        return new DateTimeOffset(asUtc).ToOffset(tz.GetUtcOffset(asUtc));
    }

    public static bool IsValid(string timeZoneId)
    {
        try { TimeZoneInfo.FindSystemTimeZoneById(timeZoneId); return true; }
        catch (Exception) { return false; }
    }

    private static TimeZoneInfo Find(string id)
    {
        try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
        catch (Exception) { return TimeZoneInfo.Utc; }
    }

    /// <summary>Npgsql returns timestamptz as UTC already; this guards values built in code.</summary>
    public static DateTime AsUtc(DateTime value) => value.Kind switch
    {
        DateTimeKind.Utc => value,
        DateTimeKind.Local => value.ToUniversalTime(),
        _ => DateTime.SpecifyKind(value, DateTimeKind.Utc)
    };
}

// ---------- Access scope ----------

/// <summary>
/// What the current user may see and touch. Built once per request.
/// Administrator / Integration: everything (Integration is read-only, enforced by endpoint policies).
/// RegionalManager: rooms whose location is in their region. RoomOperator: only assigned rooms.
/// </summary>
public sealed class AccessScope
{
    public AccessScope(int userId, Role role, int? regionId, IReadOnlyCollection<int> roomIds)
    {
        UserId = userId;
        Role = role;
        RegionId = regionId;
        RoomIds = roomIds.ToHashSet();
    }

    public int UserId { get; }
    public Role Role { get; }
    public int? RegionId { get; }
    public IReadOnlySet<int> RoomIds { get; }

    public ScopeFilter Filter => Role switch
    {
        Role.RegionalManager => new ScopeFilter(RegionId ?? -1, null),
        Role.RoomOperator => new ScopeFilter(null, RoomIds),
        _ => ScopeFilter.None
    };

    public bool CanSeeRoom(int roomId, int roomRegionId) => Role switch
    {
        Role.Administrator or Role.Integration => true,
        Role.RegionalManager => RegionId == roomRegionId,
        Role.RoomOperator => RoomIds.Contains(roomId),
        _ => false
    };

    public bool CanSeeLocation(int regionId) => Role switch
    {
        Role.Administrator or Role.Integration => true,
        Role.RegionalManager => RegionId == regionId,
        // Operators can see a location-wide alert (missing weather) if they have a room there;
        // that check needs room data and is done by the alert service.
        _ => false
    };

    public void EnsureRoom(int roomId, int roomRegionId)
    {
        if (!CanSeeRoom(roomId, roomRegionId))
            throw new ForbiddenException($"Your role does not give you access to room {roomId}.");
    }
}

public interface IAccessScopeProvider
{
    Task<AccessScope> GetAsync(CancellationToken ct = default);
}

public sealed class AccessScopeProvider(ICurrentUser user, IUserRepository users) : IAccessScopeProvider
{
    private AccessScope? _cached;

    public async Task<AccessScope> GetAsync(CancellationToken ct = default)
    {
        if (_cached is not null) return _cached;
        if (!user.IsAuthenticated) throw new ForbiddenException("Not signed in.");

        var rooms = user.Role == Role.RoomOperator
            ? await users.GetAssignedRoomIdsAsync(user.UserId, ct)
            : Array.Empty<int>();
        return _cached = new AccessScope(user.UserId, user.Role, user.RegionId, rooms);
    }
}

public static class Paging
{
    public static (int Page, int PageSize) Normalise(int page, int pageSize, int max = 200) =>
        (Math.Max(1, page), Math.Clamp(pageSize, 1, max));
}
