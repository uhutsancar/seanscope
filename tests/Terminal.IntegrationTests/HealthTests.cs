using System.Net;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class HealthTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_report_healthy_when_postgres_is_reachable(string path)
    {
        using var session = api.CreateSession();

        using var response = await session.GetAsync(path, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Ready_fails_but_live_stays_up_when_postgres_is_unreachable()
    {
        await using var factory = new TerminalApiFactory(TerminalApiFactory.UnreachableDatabase, api.Messaging);
        using var session = factory.CreateSession("10.255.0.1");

        using var ready = await session.GetAsync("/health/ready", Ct);
        using var live = await session.GetAsync("/health/live", Ct);

        ready.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        live.StatusCode.ShouldBe(HttpStatusCode.OK);
    }
}
