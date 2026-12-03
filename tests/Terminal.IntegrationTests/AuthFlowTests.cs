using System.Net;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.Identity;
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
    public async Task Logout_ends_every_copy_of_the_session_and_closes_its_hub_connections()
    {
        var clock = new OffsetTime();
        // HTTP and hubs only: background engines of a second host would join the shared consumer groups.
        var roles = new Dictionary<string, string?>(StringComparer.Ordinal) { ["Api:Roles"] = "http,live" };
        await using var factory = new TerminalApiFactory(api.ConnectionString, api.Messaging, roles, clock);
        var cookies = new CookieContainer();
        using var session = factory.CreateSession(LiveApi.NextIp(), cookies);
        (await session.RegisterAsync(TestUser.CreateUnique(), Ct)).EnsureSuccessStatusCode();
        var copied = new CookieContainer();
        copied.Add(TerminalApiFactory.BaseAddress, cookies.GetCookies(TerminalApiFactory.BaseAddress));
        await using var hub = MarketHubClient.Create(factory, copied);
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Closed += _ =>
        {
            closed.TrySetResult();
            return Task.CompletedTask;
        };
        await hub.StartAsync(Ct);

        (await session.LogoutAsync(Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await factory.Services.GetRequiredService<HubSessionValidator>().CheckAsync(Ct);
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        clock.Advance(IdentityModule.StampValidationInterval + TimeSpan.FromSeconds(1));
        using var thief = factory.CreateSession(LiveApi.NextIp(), copied);
        using var me = await thief.GetAsync("/api/me", Ct);
        me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, "a copied cookie dies with the session it was copied from");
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
