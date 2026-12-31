using ColdGuard.Application;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace ColdGuard.Api;

/// <summary>
/// Single place that turns exceptions into RFC 7807 problem responses. Expected failures
/// (not found, conflict, forbidden…) keep their message; anything unexpected becomes a 500 with no
/// internals leaked, and the trace id ties the client's error to the server log line.
/// </summary>
public sealed class ProblemExceptionHandler(ILogger<ProblemExceptionHandler> logger, IProblemDetailsService problems) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext http, Exception exception, CancellationToken ct)
    {
        ProblemDetails problem;
        switch (exception)
        {
            case ValidationException v:
                problem = new ValidationProblemDetails(v.Errors) { Status = 400, Title = v.Title, Detail = v.Message };
                break;
            case AppException app:
                problem = new ProblemDetails { Status = app.StatusCode, Title = app.Title, Detail = app.Message };
                break;
            case PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg:
                // A race the service-level check could not catch (two requests creating the same code at once).
                problem = new ProblemDetails { Status = 409, Title = "Conflict", Detail = $"Duplicate value ({pg.ConstraintName})." };
                break;
            case PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.CheckViolation } pg:
                problem = new ProblemDetails { Status = 409, Title = "Conflict", Detail = $"The change breaks a data rule ({pg.ConstraintName})." };
                break;
            case BadHttpRequestException bad:
                problem = new ProblemDetails { Status = bad.StatusCode, Title = "Bad request", Detail = bad.Message };
                break;
            case OperationCanceledException when http.RequestAborted.IsCancellationRequested:
                // Client went away; nothing useful to send.
                return true;
            default:
                logger.LogError(exception, "Unhandled exception for {Method} {Path} (trace {TraceId})", http.Request.Method, http.Request.Path, http.TraceIdentifier);
                problem = new ProblemDetails { Status = 500, Title = "Server error", Detail = "An unexpected error occurred. Quote the traceId when reporting it." };
                break;
        }

        if (problem.Status >= 500) { /* already logged */ }
        else logger.LogInformation("Request {Method} {Path} failed with {Status}: {Detail}", http.Request.Method, http.Request.Path, problem.Status, problem.Detail);

        http.Response.StatusCode = problem.Status ?? 500;
        return await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem, Exception = exception });
    }
}
