using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class RequestLoggingTests(ApiFixture api)
{
    private static readonly TimeSpan LogTimeout = TimeSpan.FromSeconds(10);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Sensitive_headers_never_reach_the_log_output()
    {
        var probePath = $"/api/log-probe-{Guid.NewGuid():N}";
        var bearer = $"bearer-{Guid.NewGuid():N}";
        var cookie = $"cookie-{Guid.NewGuid():N}";
        var apiKey = $"key-{Guid.NewGuid():N}";
        using var session = api.CreateSession();
        using var request = new HttpRequestMessage(HttpMethod.Get, probePath);
        request.Headers.TryAddWithoutValidation("Authorization", $"Bearer {bearer}");
        request.Headers.TryAddWithoutValidation("Cookie", $"probe={cookie}");
        request.Headers.TryAddWithoutValidation("x-api-key", apiKey);
        request.Headers.TryAddWithoutValidation("APCA-API-KEY-ID", apiKey);
        request.Headers.TryAddWithoutValidation("APCA-API-SECRET-KEY", apiKey);

        (await session.SendAsync(request, Ct)).Dispose();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(LogTimeout);
        var entry = await api.Factory.Logs.WaitForAsync(e => e.Contains(probePath, StringComparison.Ordinal), timeout.Token);
        entry.ShouldContain("Authorization: [Redacted]");
        entry.ShouldContain("Cookie: [Redacted]");
        api.Factory.Logs.Snapshot().ShouldAllBe(e => !e.Contains(bearer) && !e.Contains(cookie) && !e.Contains(apiKey));
    }
}
