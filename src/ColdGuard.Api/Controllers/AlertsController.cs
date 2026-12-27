using ColdGuard.Application.Contracts;
using ColdGuard.Application.Services;
using ColdGuard.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ColdGuard.Api.Controllers;

/// <summary>The alert API: what other systems and people consume.</summary>
[ApiController]
[Route("api/alerts")]
[Produces("application/json")]
public sealed class AlertsController(AlertService alerts) : ControllerBase
{
    /// <summary>List alerts. Default: active ones (Open + Acknowledged), most severe first.</summary>
    /// <param name="state">Open, Acknowledged, Resolved, or Active (default).</param>
    /// <param name="roomId">Only this room.</param>
    /// <param name="locationId">Only this location (includes the location-wide "weather data missing" alert).</param>
    /// <param name="severity">Warning or Critical.</param>
    /// <param name="fromUtc">Raised at or after this instant (ISO 8601, e.g. 2026-12-01T00:00:00Z).</param>
    /// <param name="toUtc">Raised before this instant.</param>
    /// <param name="page">1-based page number.</param>
    /// <param name="pageSize">Up to 200.</param>
    [HttpGet]
    [Authorize(Policy = Policies.AlertReader)]
    public Task<PagedResult<AlertDto>> List([FromQuery] string? state, [FromQuery] int? roomId, [FromQuery] int? locationId,
        [FromQuery] Severity? severity, [FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 50, CancellationToken ct = default) =>
        alerts.ListAsync(new AlertQuery
        {
            State = state, RoomId = roomId, LocationId = locationId, Severity = severity, From = fromUtc, To = toUtc,
            Page = page, PageSize = pageSize
        }, ct);

    [HttpGet("{id:long}")]
    [Authorize(Policy = Policies.AlertReader)]
    public Task<AlertDto> Get(long id, CancellationToken ct) => alerts.GetAsync(id, ct);

    /// <summary>"Someone is on it." Stops reminders until the alert escalates. Operators, managers and admins.</summary>
    [HttpPost("{id:long}/acknowledge")]
    [Authorize(Policy = Policies.Staff)]
    [ProducesResponseType<AlertDto>(200)]
    [ProducesResponseType<ProblemDetails>(409)]
    public Task<AlertDto> Acknowledge(long id, AcknowledgeRequest request, CancellationToken ct) => alerts.AcknowledgeAsync(id, request, ct);

    /// <summary>Close an alert because the situation is over. Managers and admins only; operators acknowledge.</summary>
    /// <remarks>If the weather is still breaching the limits, the next evaluation raises a new alert.</remarks>
    [HttpPost("{id:long}/resolve")]
    [Authorize(Policy = Policies.Manager)]
    [ProducesResponseType<AlertDto>(200)]
    [ProducesResponseType<ProblemDetails>(409)]
    public Task<AlertDto> Resolve(long id, ResolveRequest request, CancellationToken ct) => alerts.ResolveAsync(id, request, ct);

    /// <summary>Full explanation for an inspector: triggering reading, requirement in force, rule snapshot, timeline, acknowledgements.</summary>
    [HttpGet("{id:long}/audit")]
    [Authorize(Policy = Policies.AlertReader)]
    public Task<AlertAuditDto> Audit(long id, CancellationToken ct) => alerts.AuditAsync(id, ct);

    /// <summary>
    /// Change feed of alert events (raised, escalated, acknowledged, resolved…). Poll with the last id you processed:
    /// <c>GET /api/alerts/events?after=1234</c>. Ids only increase; an event is never skipped.
    /// </summary>
    /// <param name="after">Return events with id greater than this. Start with 0.</param>
    /// <param name="limit">Up to 500.</param>
    [HttpGet("events")]
    [Authorize(Policy = Policies.AlertReader)]
    public Task<AlertFeedDto> Events([FromQuery] long after = 0, [FromQuery] int limit = 100, CancellationToken ct = default) =>
        alerts.FeedAsync(after, limit, ct);

    /// <summary>How often forecast alerts came true in a period: confirmed vs not realised.</summary>
    [HttpGet("forecast-accuracy")]
    [Authorize(Policy = Policies.Manager)]
    public Task<ForecastAccuracyDto> ForecastAccuracy([FromQuery] DateTime? fromUtc, [FromQuery] DateTime? toUtc, CancellationToken ct) =>
        alerts.ForecastAccuracyAsync(fromUtc, toUtc, ct);
}
