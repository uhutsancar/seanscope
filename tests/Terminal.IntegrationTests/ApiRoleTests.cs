using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Options;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.PaperTrading;
using Terminal.Modules.PaperTrading.Messaging;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>One binary in two roles: an HTTP and background host takes the order, a live host signals the account.</summary>
public sealed class ApiRoleTests(ApiFixture api)
{
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(100);
    private const int Attempts = 10;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_order_placed_on_the_http_host_is_signalled_by_the_live_host()
    {
        await using var httpHost = new TerminalApiFactory(api.ConnectionString, api.Messaging, Roles("http,background"));
        await using var liveHost = new TerminalApiFactory(api.ConnectionString, api.Messaging, Roles("live"));
        var cookies = new CookieContainer();
        using var session = httpHost.CreateSession("10.252.0.1", cookies);
        using (var registered = await session.RegisterAsync(TestUser.CreateUnique(), Ct))
        {
            registered.EnsureSuccessStatusCode();
        }

        var user = new PaperUser(session, (await session.GetJsonAsync<AccountResponse>("/api/paper/account", Ct)).Id);
        var instrument = await new PaperKit(api).InstrumentAsync("BIST:FROTO", Ct);

        // Each host serves only its own role.
        await using (var noHub = MarketHubClient.Create(httpHost, cookies, "/hubs/account"))
        {
            (await Should.ThrowAsync<HttpRequestException>(() => noHub.StartAsync(Ct))).StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        using var liveSession = liveHost.CreateSession("10.252.0.2", cookies);
        using (var noRest = await liveSession.GetAsync("/api/paper/account", Ct))
        {
            noRest.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        }

        var events = new ConcurrentBag<AccountChanged>();
        await using var hub = MarketHubClient.Create(liveHost, cookies, "/hubs/account");
        hub.On<AccountChanged>("accountChanged", events.Add);
        await hub.StartAsync(Ct);

        // The live host's fan-out joins its group at the latest offset; an event before that passes unseen, so retry.
        var signalled = false;
        for (var attempt = 0; attempt < Attempts && !signalled; attempt++)
        {
            var order = await PaperKit.PlaceAcceptedAsync(user, PaperKit.Limit(instrument, "buy", 1, 100m), Ct);
            signalled = await WaitAsync(() => events.Any(e => e.OrderId == order.Id));
        }

        signalled.ShouldBeTrue("the live host never signalled the order placed on the http host");
    }

    [Fact]
    public void An_unknown_role_name_stops_the_api_at_start()
    {
        using var host = new TerminalApiFactory(api.ConnectionString, api.Messaging, Roles("http,websockets"));

        var error = Should.Throw<OptionsValidationException>(() => host.CreateSession("10.252.0.3"));

        error.Message.ShouldContain("websockets");
    }

    private static Dictionary<string, string?> Roles(string roles) => new(StringComparer.Ordinal) { ["Api:Roles"] = roles };

    private static async Task<bool> WaitAsync(Func<bool> condition)
    {
        var deadline = DateTimeOffset.UtcNow + SignalTimeout;
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(Poll, Ct);
        }

        return condition();
    }
}
