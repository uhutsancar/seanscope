using System.Net;
using System.Text.Json;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class AuthSecurityTests(ApiFixture api)
{
    private const int AuthRequestsPerMinute = 10;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Wrong_password_and_unknown_email_get_the_same_401_problem()
    {
        var user = TestUser.CreateUnique();
        using var session = api.CreateSession();
        (await session.RegisterAsync(user, Ct)).Dispose();
        (await session.LogoutAsync(Ct)).Dispose();

        using var wrongPassword = await session.LoginAsync(user with { Password = $"Wrong-{Guid.NewGuid():N}" }, Ct);
        using var unknownEmail = await session.LoginAsync(TestUser.CreateUnique(), Ct);

        wrongPassword.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        unknownEmail.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        var wrongPasswordProblem = await wrongPassword.ReadProblemAsync(Ct);
        wrongPasswordProblem.Code().ShouldBe("unauthorized");
        WithoutTraceId(wrongPasswordProblem).ShouldBe(WithoutTraceId(await unknownEmail.ReadProblemAsync(Ct)));
    }

    [Fact]
    public async Task Post_without_csrf_token_is_rejected_with_403()
    {
        var user = TestUser.CreateUnique();
        using var session = api.CreateSession();

        using var response = await session.PostWithoutCsrfAsync("/api/auth/register", new { user.Email, user.Password }, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("csrf_token_invalid");
        (await session.GetMeAsync(Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task Eleventh_auth_request_within_a_minute_gets_429()
    {
        using var session = api.CreateSession();
        var stranger = TestUser.CreateUnique();

        for (var attempt = 1; attempt <= AuthRequestsPerMinute; attempt++)
        {
            using var allowed = await session.LoginAsync(stranger, Ct);
            allowed.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, $"attempt {attempt}");
        }

        using var limited = await session.LoginAsync(stranger, Ct);

        limited.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        limited.Headers.RetryAfter.ShouldNotBeNull();
        (await limited.ReadProblemAsync(Ct)).Code().ShouldBe("rate_limited");
    }

    [Fact]
    public async Task Short_password_fails_validation_with_field_error()
    {
        using var session = api.CreateSession();
        var user = TestUser.CreateUnique() with { Password = "short-pw" };

        using var response = await session.RegisterAsync(user, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.ReadProblemAsync(Ct);
        problem.Code().ShouldBe("validation_failed");
        problem.GetProperty("errors").TryGetProperty("password", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Duplicate_email_fails_validation_on_email_field()
    {
        var user = TestUser.CreateUnique();
        using var first = api.CreateSession();
        using var second = api.CreateSession();
        (await first.RegisterAsync(user, Ct)).Dispose();

        using var response = await second.RegisterAsync(user, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        var problem = await response.ReadProblemAsync(Ct);
        problem.Code().ShouldBe("validation_failed");
        problem.GetProperty("errors").TryGetProperty("email", out _).ShouldBeTrue();
    }

    [Fact]
    public async Task Unknown_api_route_returns_404_problem()
    {
        using var session = api.CreateSession();

        using var response = await session.GetAsync($"/api/missing-{Guid.NewGuid():N}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("not_found");
    }

    private static string WithoutTraceId(JsonElement problem) =>
        JsonSerializer.Serialize(problem.EnumerateObject()
            .Where(property => property.Name != "traceId")
            .ToDictionary(property => property.Name, property => property.Value));
}
