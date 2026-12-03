using System.Net;
using Microsoft.AspNetCore.SignalR;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Terminal.Modules.MarketRead;
using Terminal.Modules.MarketRead.Live;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>The market hub's per-user connection limit and per-connection call budget.</summary>
public sealed class MarketHubLimitTests(ApiFixture api)
{
    private const int MaxConnections = 2;
    private const int CallBurst = 3;
    private static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StaysOpen = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan Refill = TimeSpan.FromMilliseconds(1_200);
    private static readonly string[] Quote = [LiveChannels.Quote];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_connection_over_the_users_limit_is_closed_with_its_code_and_a_freed_slot_is_reused()
    {
        await using var host = CreateHost();
        var cookies = await SignInAsync(host, "10.253.0.1");
        await using var first = await StartAsync(host, cookies);
        await using var second = await StartAsync(host, cookies);

        var refused = MarketHubClient.Create(host, cookies);
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        refused.Closed += error =>
        {
            closed.TrySetResult(error);
            return Task.CompletedTask;
        };
        var error = await StartAndWaitForCloseAsync(refused, closed);
        await refused.DisposeAsync();

        error.ShouldNotBeNull().Message.ShouldContain("connection_limit_reached");
        second.State.ShouldBe(HubConnectionState.Connected);

        await first.DisposeAsync();
        (await ReconnectsWithinLimitAsync(host, cookies)).ShouldBeTrue("a closed connection never freed its slot");
    }

    [Fact]
    public async Task Calls_over_the_budget_are_refused_and_the_connection_stays_open()
    {
        await using var host = CreateHost();
        var cookies = await SignInAsync(host, "10.253.0.2");
        var instrumentId = await InstrumentAsync(host);
        await using var connection = await StartAsync(host, cookies);

        for (var call = 0; call < CallBurst; call++)
        {
            await connection.InvokeAsync<SubscribeResult>("Subscribe", instrumentId, Quote, null, Ct);
        }

        var refused = await Should.ThrowAsync<HubException>(() =>
            connection.InvokeAsync<SubscribeResult>("Subscribe", instrumentId, Quote, null, Ct));
        refused.Message.ShouldContain("rate_limited");
        connection.State.ShouldBe(HubConnectionState.Connected);

        await Task.Delay(Refill, Ct);
        await connection.InvokeAsync("Unsubscribe", instrumentId, Quote, null, Ct);
    }

    private TerminalApiFactory CreateHost() => new(api.ConnectionString, api.Messaging, new Dictionary<string, string?>(StringComparer.Ordinal)
    {
        ["MarketHub:MaxConnectionsPerUser"] = MaxConnections.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["MarketHub:CallBurst"] = CallBurst.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["MarketHub:CallsPerSecond"] = "1",
    });

    private static async Task<CookieContainer> SignInAsync(TerminalApiFactory host, string clientIp)
    {
        var cookies = new CookieContainer();
        using var session = host.CreateSession(clientIp, cookies);
        using var registered = await session.RegisterAsync(TestUser.CreateUnique(), Ct);
        registered.EnsureSuccessStatusCode();
        return cookies;
    }

    private static async Task<HubConnection> StartAsync(TerminalApiFactory host, CookieContainer cookies)
    {
        var connection = MarketHubClient.Create(host, cookies);
        await connection.StartAsync(Ct);
        return connection;
    }

    /// <summary>The refusal comes after the handshake, as a close message, though a fast one may already fail the start.</summary>
    private static async Task<Exception?> StartAndWaitForCloseAsync(HubConnection connection, TaskCompletionSource<Exception?> closed)
    {
        try
        {
            await connection.StartAsync(Ct);
        }
        catch (Exception error) when (error is HubException or InvalidOperationException or HttpRequestException)
        {
            return error;
        }

        return await closed.Task.WaitAsync(CloseWait, Ct);
    }

    /// <summary>The server frees the slot when it notices the close, which can lag the client's dispose.</summary>
    private static async Task<bool> ReconnectsWithinLimitAsync(TerminalApiFactory host, CookieContainer cookies)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            await using var connection = MarketHubClient.Create(host, cookies);
            await connection.StartAsync(Ct);
            await Task.Delay(StaysOpen, Ct);
            if (connection.State == HubConnectionState.Connected)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<Guid> InstrumentAsync(TerminalApiFactory host)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MarketReadDb>();
        return await db.Instruments.AsNoTracking().OrderBy(i => i.Id).Select(i => i.Id).FirstAsync(Ct);
    }
}
