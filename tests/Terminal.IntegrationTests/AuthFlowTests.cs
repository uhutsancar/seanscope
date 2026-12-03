using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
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
    public async Task Logout_ends_this_session_and_every_copy_of_it_while_the_accounts_other_sessions_stay()
    {
        await using var live = new LiveIdentity(api, new OffsetTime());
        var user = TestUser.CreateUnique();
        var phone = await live.SignInAsync(user, register: true);
        var desktop = await live.SignInAsync(user, register: false);
        var copied = Copy(phone);
        await using var phoneHub = await live.OpenHubAsync(copied);
        await using var desktopHub = await live.OpenHubAsync(desktop);

        using (var session = live.Session(phone))
        {
            (await session.LogoutAsync(Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        await live.CheckHubsAsync();
        await phoneHub.Closed.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        desktopHub.Connection.State.ShouldBe(HubConnectionState.Connected, "another device's session is not signed out");
        await live.ShouldBeSignedOutAsync(copied, "a copied cookie dies with the session it was copied from");
        await live.ShouldBeSignedInAsync(desktop, user);
    }

    [Fact]
    public async Task Logout_everywhere_ends_every_session_of_the_account_and_closes_all_their_hub_connections()
    {
        await using var live = new LiveIdentity(api, new OffsetTime());
        var user = TestUser.CreateUnique();
        var phone = await live.SignInAsync(user, register: true);
        var desktop = await live.SignInAsync(user, register: false);
        await using var phoneHub = await live.OpenHubAsync(Copy(phone));
        await using var desktopHub = await live.OpenHubAsync(desktop);

        using (var session = live.Session(phone))
        {
            (await session.LogoutEverywhereAsync(Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        await live.CheckHubsAsync();
        await Task.WhenAll(phoneHub.Closed, desktopHub.Closed).WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await live.ShouldBeSignedOutAsync(desktop, "signing out everywhere ends the other devices' sessions too");
        await live.ShouldBeSignedInAsync(await live.SignInAsync(user, register: false), user);
    }

    [Fact]
    public async Task Me_reports_a_session_ended_elsewhere_at_once_while_other_requests_wait_for_the_periodic_check()
    {
        await using var live = new LiveIdentity(api, new OffsetTime());
        var user = TestUser.CreateUnique();
        var phone = await live.SignInAsync(user, register: true);
        var copied = Copy(phone);

        using (var session = live.Session(phone))
        {
            (await session.LogoutAsync(Ct)).StatusCode.ShouldBe(HttpStatusCode.NoContent);
        }

        using var stale = live.Session(copied);
        using (var workspaces = await stale.GetAsync("/api/workspaces", Ct))
        {
            workspaces.StatusCode.ShouldBe(HttpStatusCode.OK, "the cookie was checked less than a minute ago");
        }

        using var me = await stale.GetAsync("/api/me", Ct);
        me.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await me.ReadProblemAsync(Ct)).Code().ShouldBe("unauthorized");
    }

    private static CookieContainer Copy(CookieContainer cookies)
    {
        var copy = new CookieContainer();
        copy.Add(TerminalApiFactory.BaseAddress, cookies.GetCookies(TerminalApiFactory.BaseAddress));
        return copy;
    }

    /// <summary>An API serving HTTP and hubs with a clock of its own, so a session can age past its periodic check.</summary>
    private sealed class LiveIdentity(ApiFixture api, OffsetTime clock) : IAsyncDisposable
    {
        // HTTP and hubs only: background engines of a second host would join the shared consumer groups.
        private readonly TerminalApiFactory factory = new(
            api.ConnectionString,
            api.Messaging,
            new Dictionary<string, string?>(StringComparer.Ordinal) { ["Api:Roles"] = "http,live" },
            clock);

        public ApiSession Session(CookieContainer cookies) => factory.CreateSession(LiveApi.NextIp(), cookies);

        public Task<CookieContainer> SignInAsync(TestUser user, bool register) => LiveApi.SignInAsync(factory, user, register, Ct);

        public async Task<OpenHub> OpenHubAsync(CookieContainer cookies)
        {
            var hub = new OpenHub(MarketHubClient.Create(factory, cookies));
            await hub.Connection.StartAsync(Ct);
            return hub;
        }

        public Task<int> CheckHubsAsync() => factory.Services.GetRequiredService<HubSessionValidator>().CheckAsync(Ct);

        /// <summary>Past the cookie's periodic check, so every request compares it with the database again.</summary>
        public async Task ShouldBeSignedOutAsync(CookieContainer cookies, string because)
        {
            clock.Advance(IdentityModule.StampValidationInterval + TimeSpan.FromSeconds(1));
            using var session = Session(cookies);
            using var response = await session.GetAsync("/api/workspaces", Ct);
            response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, because);
        }

        public async Task ShouldBeSignedInAsync(CookieContainer cookies, TestUser user)
        {
            clock.Advance(IdentityModule.StampValidationInterval + TimeSpan.FromSeconds(1));
            using var session = Session(cookies);
            using (var response = await session.GetAsync("/api/workspaces", Ct))
            {
                response.StatusCode.ShouldBe(HttpStatusCode.OK);
            }

            (await session.GetMeAsync(Ct))!.Email.ShouldBe(user.Email);
        }

        public ValueTask DisposeAsync() => factory.DisposeAsync();
    }

    private sealed class OpenHub : IAsyncDisposable
    {
        private readonly TaskCompletionSource closed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public OpenHub(HubConnection connection)
        {
            Connection = connection;
            connection.Closed += _ =>
            {
                closed.TrySetResult();
                return Task.CompletedTask;
            };
        }

        public HubConnection Connection { get; }

        public Task Closed => closed.Task;

        public ValueTask DisposeAsync() => Connection.DisposeAsync();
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
