using Microsoft.AspNetCore.Diagnostics;
using Terminal.Contracts;
using Terminal.Hosting;

namespace Terminal.Api.Http;

/// <summary>
/// When PostgreSQL (or Redis/Kafka) cannot be reached a request answers 503 with Retry-After, never a
/// success. An order's client then asks again with the same Idempotency-Key, which returns the order if it was
/// committed after all.
/// </summary>
internal sealed partial class DependencyUnavailableHandler(ILogger<DependencyUnavailableHandler> logger) : IExceptionHandler
{
    private const int RetryAfterSeconds = 5;

    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (!IsUnavailable(exception) || httpContext.Response.HasStarted)
        {
            return false;
        }

        LogUnavailable(logger, httpContext.Request.Path, exception.GetBaseException().Message);
        httpContext.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await ProblemResponses.WriteAsync(httpContext, StatusCodes.Status503ServiceUnavailable, ErrorCodes.ServiceUnavailable, "Hizmet geçici olarak kullanılamıyor; biraz sonra tekrar deneyin.");
        return true;
    }

    // EF Core wraps the driver's exception (DbUpdateException, InvalidOperationException), so the chain is walked.
    private static bool IsUnavailable(Exception? exception)
    {
        for (; exception is not null; exception = exception.InnerException)
        {
            if (TransientRetry.IsTransient(exception))
            {
                return true;
            }
        }

        return false;
    }

    // One line per request, without the stack: during an outage every request ends here, and the root cause (a refused
    // connection, a table whose migration has not run) is all the line has to say.
    [LoggerMessage(Level = LogLevel.Warning, Message = "{Path} answered 503: a dependency is unreachable ({Reason})")]
    private static partial void LogUnavailable(ILogger logger, string path, string reason);
}
