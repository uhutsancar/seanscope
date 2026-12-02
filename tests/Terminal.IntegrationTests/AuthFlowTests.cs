using System.Net;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class AuthFlowTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Register_me_logout_login_flow_starts_and_ends_the_session()
    {
        var user = TestUser.CreateUnique();
        using var session = api.CreateSession();

        using (var registered = await session.RegisterAsync(user, Ct))
        {
            registered.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await session.GetMeAsync(Ct))!.Email.ShouldBe(user.Email);

        using (var loggedOut = await session.LogoutAsync(Ct))
        {
            loggedOut.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using (var meAfterLogout = await session.GetAsync("/api/me", Ct))
        {
            meAfterLogout.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
            (await meAfterLogout.ReadProblemAsync(Ct)).Code().ShouldBe("unauthorized");
        }

        using (var loggedIn = await session.LoginAsync(user, Ct))
        {
            loggedIn.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        (await session.GetMeAsync(Ct))!.Email.ShouldBe(user.Email);
    }

    [Fact]
    public async Task Session_cookie_is_http_only_secure_and_same_site_lax()
    {
        using var session = api.CreateSession();

        using var response = await session.RegisterAsync(TestUser.CreateUnique(), Ct);

        var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("terminal.session=", StringComparison.Ordinal));
        cookie.ShouldContain("httponly", Case.Insensitive);
        cookie.ShouldContain("secure", Case.Insensitive);
        cookie.ShouldContain("samesite=lax", Case.Insensitive);
    }

    [Fact]
    public async Task Me_without_session_returns_401_problem()
    {
        using var session = api.CreateSession();

        using var response = await session.GetAsync("/api/me", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("unauthorized");
    }
}
