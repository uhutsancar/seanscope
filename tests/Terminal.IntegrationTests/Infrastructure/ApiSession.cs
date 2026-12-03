using System.Net.Http.Json;
using System.Text.Json;
using Shouldly;
using Terminal.Api.Http;
using Terminal.Modules.Identity;

namespace Terminal.IntegrationTests.Infrastructure;

public sealed record TestUser(string Email, string Password)
{
    public static TestUser CreateUnique() => new($"user-{Guid.NewGuid():N}@example.test", $"Pw-{Guid.NewGuid():N}");
}

public sealed class ApiSession(HttpClient client, string clientIp) : IDisposable
{
    public const string ClientIpHeader = "X-Test-Client-Ip";
    private const string CsrfHeader = "X-CSRF-TOKEN";

    public void Dispose() => client.Dispose();

    public Task<HttpResponseMessage> RegisterAsync(TestUser user, CancellationToken cancellationToken) =>
        PostAsync("/api/auth/register", new { user.Email, user.Password }, cancellationToken);

    public Task<HttpResponseMessage> LoginAsync(TestUser user, CancellationToken cancellationToken) =>
        PostAsync("/api/auth/login", new { user.Email, user.Password }, cancellationToken);

    public Task<HttpResponseMessage> LogoutAsync(CancellationToken cancellationToken) =>
        PostAsync("/api/auth/logout", body: null, cancellationToken);

    public Task<HttpResponseMessage> LogoutEverywhereAsync(CancellationToken cancellationToken) =>
        PostAsync("/api/auth/logout-everywhere", body: null, cancellationToken);

    public async Task<MeResponse?> GetMeAsync(CancellationToken cancellationToken)
    {
        using var response = await GetAsync("/api/me", cancellationToken);
        return response.IsSuccessStatusCode
            ? await response.Content.ReadFromJsonAsync<MeResponse>(cancellationToken)
            : null;
    }

    public Task<HttpResponseMessage> GetAsync(string path, CancellationToken cancellationToken) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Get, path), cancellationToken);

    public async Task<T> GetJsonAsync<T>(string path, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(path, cancellationToken);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<T>(cancellationToken))!;
    }

    public Task<HttpResponseMessage> PostAsync(string path, object? body, CancellationToken cancellationToken) =>
        SendWithCsrfAsync(HttpMethod.Post, path, body, ifMatch: null, headers: null, cancellationToken);

    public Task<HttpResponseMessage> PostAsync(string path, object? body, IReadOnlyDictionary<string, string> headers, CancellationToken cancellationToken) =>
        SendWithCsrfAsync(HttpMethod.Post, path, body, ifMatch: null, headers, cancellationToken);

    public Task<HttpResponseMessage> PutAsync(string path, object? body, string? ifMatch, CancellationToken cancellationToken) =>
        SendWithCsrfAsync(HttpMethod.Put, path, body, ifMatch, headers: null, cancellationToken);

    public Task<HttpResponseMessage> DeleteAsync(string path, CancellationToken cancellationToken) =>
        SendWithCsrfAsync(HttpMethod.Delete, path, body: null, ifMatch: null, headers: null, cancellationToken);

    public Task<HttpResponseMessage> PostWithoutCsrfAsync(string path, object? body, CancellationToken cancellationToken) =>
        SendAsync(CreateRequest(HttpMethod.Post, path, body), cancellationToken);

    public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Add(ClientIpHeader, clientIp);
        return client.SendAsync(request, cancellationToken);
    }

    private async Task<HttpResponseMessage> SendWithCsrfAsync(
        HttpMethod method,
        string path,
        object? body,
        string? ifMatch,
        IReadOnlyDictionary<string, string>? headers,
        CancellationToken cancellationToken)
    {
        var request = CreateRequest(method, path, body);
        foreach (var (name, value) in headers ?? new Dictionary<string, string>())
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        request.Headers.Add(CsrfHeader, await GetCsrfTokenAsync(cancellationToken));
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await SendAsync(request, cancellationToken);
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string path, object? body) =>
        new(method, path) { Content = body is null ? null : JsonContent.Create(body) };

    private async Task<string> GetCsrfTokenAsync(CancellationToken cancellationToken)
    {
        using var response = await GetAsync("/api/auth/csrf", cancellationToken);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfTokenResponse>(cancellationToken);
        return payload!.Token;
    }
}

public static class ProblemExtensions
{
    public static async Task<JsonElement> ReadProblemAsync(this HttpResponseMessage response, CancellationToken cancellationToken)
    {
        response.Content.Headers.ContentType?.MediaType.ShouldBe("application/problem+json");
        return await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
    }

    public static string? Code(this JsonElement problem) =>
        problem.TryGetProperty("code", out var code) ? code.GetString() : null;
}
