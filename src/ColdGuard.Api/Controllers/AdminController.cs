using ColdGuard.Application;
using ColdGuard.Application.Contracts;
using ColdGuard.Application.Services;
using ColdGuard.Infrastructure.Weather;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace ColdGuard.Api.Controllers;

/// <summary>Operational controls for administrators: run the scheduler now, drive the simulator.</summary>
[ApiController]
[Route("api/admin")]
[Authorize(Policy = Policies.Admin)]
[Produces("application/json")]
public sealed class AdminController(IServiceProvider services, IOptions<WeatherOptions> weatherOptions) : ControllerBase
{
    [HttpPost("weather-cycle")]
    [ProducesResponseType<IngestionRunResult>(200)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IngestionRunResult> RunCycle(CancellationToken ct) =>
        await services.GetRequiredService<WeatherCycleRunner>().TryRunAsync(ct)
        ?? throw new ConflictException("A weather cycle is already running.");

    [HttpPost("evaluate")]
    public Task<EvaluationRunResult> Evaluate(CancellationToken ct) =>
        services.GetRequiredService<AlertEvaluationService>().EvaluateAllAsync(ct);

    [HttpPost("simulator/overrides")]
    public IActionResult SetOverride(SimulatorOverrideRequest request)
    {
        var state = SimulatorOrThrow();
        state.Overrides[request.LocationId] = new SimulatorState.Override(
            request.TemperatureOffsetC, request.HumidityOffsetPct, request.ForecastOnly,
            services.GetRequiredService<ColdGuard.Application.Abstractions.IClock>().UtcNow.AddHours(request.DurationHours));
        return Ok(state.Overrides);
    }

    [HttpDelete("simulator/overrides")]
    public IActionResult ClearOverrides()
    {
        SimulatorOrThrow().Overrides.Clear();
        return NoContent();
    }

    [HttpPut("simulator/failure")]
    public IActionResult SetFailure(SimulatorFailureRequest request)
    {
        if (request.Mode is not ("None" or "Timeout" or "RateLimited" or "Down"))
            throw new ValidationException("mode", "Use None, Timeout, RateLimited or Down.");
        SimulatorOrThrow().FailureMode = request.Mode;
        return Ok(new { mode = request.Mode });
    }

    private SimulatorState SimulatorOrThrow()
    {
        if (!weatherOptions.Value.Provider.Equals("Simulated", StringComparison.OrdinalIgnoreCase))
            throw new ConflictException("The simulator is not active. Set Weather:Provider to \"Simulated\".");
        return services.GetRequiredService<SimulatorState>();
    }
}
