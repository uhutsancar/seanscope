using Microsoft.AspNetCore.HttpLogging;

namespace Terminal.Api.Http;

/// <summary>
/// One entry per request: method, path, status and duration. Headers are left out: they added some fifteen lines of
/// mostly redacted names to every request, and leaving them out keeps cookies, CSRF tokens and provider keys out of
/// the log by construction.
/// </summary>
internal static class RequestLogging
{
    public static IServiceCollection AddRequestLogging(this IServiceCollection services) =>
        services.AddHttpLogging(options =>
        {
            options.LoggingFields = HttpLoggingFields.RequestMethod
                | HttpLoggingFields.RequestPath
                | HttpLoggingFields.ResponseStatusCode
                | HttpLoggingFields.Duration;
            options.CombineLogs = true;
        });
}
