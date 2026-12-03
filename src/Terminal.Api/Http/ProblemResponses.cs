using Terminal.Contracts;

namespace Terminal.Api.Http;

internal static class ProblemResponses
{
    private const string CodeKey = "code";

    // Framework-generated problems (binding errors, unknown routes, unhandled exceptions) still carry a stable code.
    private static readonly Dictionary<int, string> CodesByStatus = new()
    {
        [StatusCodes.Status400BadRequest] = ErrorCodes.ValidationFailed,
        [StatusCodes.Status401Unauthorized] = ErrorCodes.Unauthorized,
        [StatusCodes.Status403Forbidden] = ErrorCodes.ForbiddenResource,
        [StatusCodes.Status404NotFound] = ErrorCodes.NotFound,
        [StatusCodes.Status409Conflict] = ErrorCodes.Conflict,
        [StatusCodes.Status413PayloadTooLarge] = ErrorCodes.ValidationFailed,
        [StatusCodes.Status429TooManyRequests] = ErrorCodes.RateLimited,
        [StatusCodes.Status500InternalServerError] = ErrorCodes.InternalError,
    };

    public static IServiceCollection AddApiProblemDetails(this IServiceCollection services)
    {
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
        return services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
        {
            var problem = context.ProblemDetails;
            if (!problem.Extensions.ContainsKey(CodeKey)
                && problem.Status is { } status
                && CodesByStatus.TryGetValue(status, out var code))
            {
                problem.Extensions[CodeKey] = code;
            }
        });
    }

    public static ValueTask WriteAsync(HttpContext context, int status, string code, string title)
    {
        context.Response.StatusCode = status;
        return context.RequestServices.GetRequiredService<IProblemDetailsService>().WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context,
            ProblemDetails = { Status = status, Title = title, Extensions = { [CodeKey] = code } },
        });
    }
}
