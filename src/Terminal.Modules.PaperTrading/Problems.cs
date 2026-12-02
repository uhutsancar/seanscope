using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Terminal.Contracts;

namespace Terminal.Modules.PaperTrading;

internal static class Problems
{
    private const string CodeKey = "code";
    private const string ProblemContentType = "application/problem+json";
    private const string JsonContentType = "application/json";

    // Another account's order answers exactly like a missing one, so its existence never leaks.
    public static IResult NotFound() => Problem(StatusCodes.Status404NotFound, ErrorCodes.NotFound, "Kayıt bulunamadı.");

    public static IResult Invalid(Dictionary<string, string[]> errors) => TypedResults.ValidationProblem(
        errors,
        title: errors.Values.First()[0],
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [CodeKey] = ErrorCodes.ValidationFailed });

    public static IResult Invalid(string field, string message) =>
        Invalid(new Dictionary<string, string[]>(StringComparer.Ordinal) { [field] = [message] });

    public static IResult KeyMissing() => Problem(
        StatusCodes.Status400BadRequest,
        ErrorCodes.IdempotencyKeyMissing,
        "Idempotency-Key başlığı UUID olarak gönderilmeli.");

    public static IResult KeyReused() => Problem(
        StatusCodes.Status409Conflict,
        ErrorCodes.IdempotencyKeyReused,
        "Bu Idempotency-Key başka bir istekle kullanıldı.");

    /// <summary>A stored response is replayed with its status and body, whether it was an order or a refusal.</summary>
    public static IResult Stored(int status, string body) => TypedResults.Text(
        body,
        status >= StatusCodes.Status400BadRequest ? ProblemContentType : JsonContentType,
        Encoding.UTF8,
        status);

    private static ProblemHttpResult Problem(int status, string code, string title) => TypedResults.Problem(
        statusCode: status,
        title: title,
        extensions: new Dictionary<string, object?>(StringComparer.Ordinal) { [CodeKey] = code });
}
