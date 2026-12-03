using Microsoft.AspNetCore.Diagnostics;
using Npgsql;
using Terminal.Contracts;

namespace Terminal.Api.Http;

/// <summary>
/// A unique or exclusion constraint refused a write because another request got there first (two tabs adding the
/// same symbol, two registrations of one address at once). Retrying the same statement fails the same way, so it is
/// not an outage (503), and nothing is broken on the server either (500): the client is told its request conflicts
/// with the current state (409) and can read that state again.
/// </summary>
internal sealed partial class DatabaseConflictHandler(ILogger<DatabaseConflictHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (FindConflict(exception) is not { } conflict || httpContext.Response.HasStarted)
        {
            return false;
        }

        LogConflict(logger, httpContext.Request.Path, conflict.SqlState, conflict.ConstraintName);
        await ProblemResponses.WriteAsync(
            httpContext,
            StatusCodes.Status409Conflict,
            ErrorCodes.Conflict,
            "İstek aynı anda yapılan başka bir değişiklikle çakıştı. Güncel hâli görmek için tekrar dene.");
        return true;
    }

    // EF Core wraps the driver's exception (DbUpdateException), so the chain is walked.
    private static PostgresException? FindConflict(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (exception is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ExclusionViolation } conflict)
            {
                return conflict;
            }
        }

        return null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} answered 409: {SqlState} on constraint {Constraint}")]
    private static partial void LogConflict(ILogger logger, string path, string sqlState, string? constraint);
}
