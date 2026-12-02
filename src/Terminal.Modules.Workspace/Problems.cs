using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Terminal.Contracts;

namespace Terminal.Modules.Workspace;

internal static class Problems
{
    private const string CodeKey = "code";

    // Another user's resource answers exactly like a missing one, so its existence never leaks.
    public static IResult NotFound() => Problem(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "Kayıt bulunamadı.");

    public static IResult Invalid(string field, string message) => TypedResults.ValidationProblem(
        new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] },
        title: message,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [CodeKey] = ErrorCodes.ValidationFailed });

    public static IResult VersionRequired() => Problem(
        StatusCodes.Status428PreconditionRequired,
        ErrorCodes.ValidationFailed,
        "Kaydetmek için If-Match başlığında çalışma alanı sürümü gönderilmeli.");

    public static IResult VersionConflict(WorkspaceResponse current) => TypedResults.Problem(
        statusCode: StatusCodes.Status409Conflict,
        title: "Çalışma alanı başka bir yerde değişti.",
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [CodeKey] = ErrorCodes.WorkspaceVersionConflict,
            ["current"] = current,
        });

    private static ProblemHttpResult Problem(int status, string code, string title) => TypedResults.Problem(
        statusCode: status,
        title: title,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [CodeKey] = code });
}
