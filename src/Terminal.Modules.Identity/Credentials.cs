using Microsoft.AspNetCore.Identity;

namespace Terminal.Modules.Identity;

public sealed record CredentialsRequest(string? Email, string? Password);

public sealed record MeResponse(Guid Id, string Email, bool IsAdmin = false);

internal sealed record Credentials(string Email, string Password)
{
    private const int MaxEmailLength = 256;
    private const int MaxPasswordLength = 128;
    private const string EmailField = "email";
    private const string PasswordField = "password";
    private const string InvalidEmailMessage = "Geçerli bir e-posta adresi gir.";

    public static Credentials? TryRead(CredentialsRequest request, out Dictionary<string, string[]> errors)
    {
        var email = request.Email?.Trim() ?? "";
        var password = request.Password ?? "";
        errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        if (email.Length == 0 || email.Length > MaxEmailLength)
        {
            errors[EmailField] = [InvalidEmailMessage];
        }

        if (password.Length == 0)
        {
            errors[PasswordField] = ["Parola gir."];
        }
        else if (password.Length > MaxPasswordLength)
        {
            errors[PasswordField] = [$"Parola en fazla {MaxPasswordLength} karakter olabilir."];
        }

        return errors.Count == 0 ? new Credentials(email, password) : null;
    }

    public static Dictionary<string, string[]> ToValidationErrors(IEnumerable<IdentityError> identityErrors) =>
        identityErrors
            .GroupBy(error => error.Code.StartsWith("Password", StringComparison.Ordinal) ? PasswordField : EmailField)
            .ToDictionary(
                group => group.Key,
                group => group.Select(error => Describe(error.Code)).Distinct().ToArray(),
                StringComparer.Ordinal);

    private static string Describe(string identityErrorCode) => identityErrorCode switch
    {
        nameof(IdentityErrorDescriber.PasswordTooShort) =>
            $"Parola en az {IdentityModule.MinPasswordLength} karakter olmalı.",
        nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName) =>
            "Bu e-posta adresiyle kayıt oluşturulamıyor.",
        nameof(IdentityErrorDescriber.InvalidEmail) or nameof(IdentityErrorDescriber.InvalidUserName) =>
            InvalidEmailMessage,
        _ => "Kayıt bilgileri kabul edilmedi.",
    };
}
