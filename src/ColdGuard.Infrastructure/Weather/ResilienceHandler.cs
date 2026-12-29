using System.Net;
using ColdGuard.Application;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ColdGuard.Infrastructure.Weather;

/// <summary>
/// Shared state of the circuit breaker for the weather provider. Singleton, so every HttpClient
/// created by the factory sees the same state, and the health endpoint can report it.
/// </summary>
public sealed class ProviderCircuitBreaker(IOptions<WeatherOptions> options, TimeProvider time)
{
    private readonly object _gate = new();
    private int _consecutiveFailures;
    private DateTimeOffset? _openUntil;

    public string State
    {
        get
        {
            lock (_gate)
                return _openUntil is null ? "Closed" : time.GetUtcNow() < _openUntil ? "Open" : "HalfOpen";
        }
    }

    public DateTimeOffset? OpenUntil { get { lock (_gate) return _openUntil; } }

    /// <summary>Closed: let calls through. Open: fail immediately. Half-open: let one trial call through.</summary>
    public bool AllowRequest()
    {
        lock (_gate) return _openUntil is null || time.GetUtcNow() >= _openUntil;
    }

    public void RecordSuccess()
    {
        lock (_gate) { _consecutiveFailures = 0; _openUntil = null; }
    }

    public void RecordFailure(TimeSpan? openFor = null)
    {
        lock (_gate)
        {
            _consecutiveFailures++;
            if (openFor is not null || _consecutiveFailures >= options.Value.CircuitBreakerFailures)
                _openUntil = time.GetUtcNow() + (openFor ?? TimeSpan.FromSeconds(options.Value.CircuitBreakerOpenSeconds));
        }
    }
}

public sealed class CircuitOpenException(DateTimeOffset? until)
    : HttpRequestException($"Weather provider circuit is open until {until:O}; not calling it.");

/// <summary>
/// Wraps every call to the weather provider:
/// per-attempt timeout → retry transient failures with exponential backoff + jitter → honour Retry-After on 429 →
/// circuit breaker so a provider that is down is not hammered every cycle.
/// Written by hand (instead of Polly) so every rule is visible in one short file.
/// </summary>
public sealed class ResilienceHandler(
    ProviderCircuitBreaker breaker,
    IOptions<WeatherOptions> options,
    ILogger<ResilienceHandler> logger) : DelegatingHandler
{
    private static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(30);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var opts = options.Value;
        if (!breaker.AllowRequest()) throw new CircuitOpenException(breaker.OpenUntil);

        for (var attempt = 0; ; attempt++)
        {
            HttpResponseMessage? response = null;
            Exception? error = null;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(opts.RequestTimeoutSeconds));
            try
            {
                response = await base.SendAsync(request, timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                error = new TimeoutException($"Weather provider did not answer within {opts.RequestTimeoutSeconds}s.");
            }
            catch (HttpRequestException ex)
            {
                error = ex;
            }

            if (response is not null && response.IsSuccessStatusCode)
            {
                breaker.RecordSuccess();
                return response;
            }

            var status = response?.StatusCode;
            var transient = error is not null || status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int?)status >= 500;

            // 429 with a long Retry-After: stop now and open the circuit for that long, rather than block the cycle.
            if (status == HttpStatusCode.TooManyRequests && RetryAfter(response!) is { } wait && wait > MaxRetryAfter)
            {
                breaker.RecordFailure(openFor: wait);
                logger.LogWarning("Weather provider rate-limited us for {Wait}; pausing calls", wait);
                return response!;
            }

            if (!transient || attempt >= opts.MaxRetries)
            {
                if (transient) breaker.RecordFailure();
                if (error is not null) throw error;
                return response!;
            }

            var delay = (status == HttpStatusCode.TooManyRequests ? RetryAfter(response!) : null)
                        ?? TimeSpan.FromSeconds(Math.Pow(2, attempt)) + TimeSpan.FromMilliseconds(Random.Shared.Next(0, 500));
            logger.LogInformation("Weather call failed ({Reason}); retry {Attempt}/{Max} in {Delay}",
                error?.Message ?? status.ToString(), attempt + 1, opts.MaxRetries, delay);
            response?.Dispose();
            await Task.Delay(delay, ct);
        }
    }

    private static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is { } delta) return delta;
        if (header?.Date is { } date) return date - DateTimeOffset.UtcNow;
        return null;
    }
}
