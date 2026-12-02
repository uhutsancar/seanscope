using Microsoft.AspNetCore.HttpLogging;

namespace Terminal.Api.Http;

internal static class RequestLogging
{
    public static readonly IReadOnlyList<string> SensitiveHeaders =
    [
        "Authorization",
        "Cookie",
        "Set-Cookie",
        "X-CSRF-TOKEN",
        "x-api-key",
        "APCA-API-KEY-ID",
        "APCA-API-SECRET-KEY",
    ];

    public static IServiceCollection AddRequestLogging(this IServiceCollection services) =>
        services.AddHttpLogging(options =>
        {
            options.LoggingFields = HttpLoggingFields.RequestMethod
                | HttpLoggingFields.RequestPath
                | HttpLoggingFields.RequestHeaders
                | HttpLoggingFields.ResponseStatusCode
                | HttpLoggingFields.Duration;
            options.CombineLogs = true;
            foreach (var header in SensitiveHeaders)
            {
                options.RequestHeaders.Remove(header);
                options.ResponseHeaders.Remove(header);
            }
        });
}
