using ColdGuard.Domain;

namespace ColdGuard.Application.Abstractions;

// Everything the application needs from the outside world is an interface here.
// Infrastructure implements them; the Api project wires them together.

/// <summary>Injected so tests (and the simulator) control "now". Always UTC.</summary>
public interface IClock
{
    DateTime UtcNow { get; }
}

public interface ICurrentUser
{
    bool IsAuthenticated { get; }
    int UserId { get; }
    Role Role { get; }
    int? RegionId { get; }
}

/// <summary>A database transaction. Disposing without <see cref="CommitAsync"/> rolls back.</summary>
public interface ITransaction : IAsyncDisposable
{
    Task CommitAsync(CancellationToken ct = default);
}

public interface IUnitOfWork
{
    Task<ITransaction> BeginAsync(CancellationToken ct = default);
}

/// <summary>Cluster-wide lock so that only one instance runs the scheduler when the API is scaled out.</summary>
public interface IDistributedLock
{
    /// <returns>A handle to dispose when done, or null if another instance holds the lock.</returns>
    Task<IAsyncDisposable?> TryAcquireAsync(string name, CancellationToken ct = default);
}

public interface IPasswordHasher
{
    string Hash(string password);
    bool Verify(string hash, string password);
}

public interface ITokenService
{
    (string Token, DateTime ExpiresAtUtc) Issue(User user);
}

/// <summary>One location's weather as returned by a provider.</summary>
public sealed record ProviderWeather(
    int LocationId,
    ProviderReading? Current,
    IReadOnlyList<ProviderReading> Hourly);

public sealed record ProviderReading(DateTime ValidAtUtc, decimal TemperatureC, decimal HumidityPct);

public sealed record ProviderBatchResult(
    IReadOnlyList<ProviderWeather> Succeeded,
    IReadOnlyDictionary<int, string> Failed);

public interface IWeatherProvider
{
    string Name { get; }
    /// <summary>
    /// Fetches current conditions and an hourly forecast for many locations. Implementations should
    /// batch: one HTTP call can cover many coordinates. Must not throw for a single location's failure.
    /// </summary>
    Task<ProviderBatchResult> FetchAsync(IReadOnlyList<Location> locations, CancellationToken ct);
}

public sealed record WebhookSendResult(bool Success, int? StatusCode, string? Error);

public interface IWebhookSender
{
    Task<WebhookSendResult> SendAsync(WebhookSubscription subscription, string eventId, string jsonBody, CancellationToken ct);
}
