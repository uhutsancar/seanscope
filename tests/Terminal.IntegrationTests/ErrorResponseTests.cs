using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class ErrorResponseTests(ApiFixture api)
{
    private const string ThrowPath = "/test/throw";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // An unreachable database is a defined outage (503 + Retry-After), no longer an unhandled 500.
    [Fact]
    public async Task Unreachable_database_returns_503_problem_with_retry_after_and_no_internal_details()
    {
        await using var factory = new TerminalApiFactory(TerminalApiFactory.UnreachableDatabase, api.Messaging);
        using var session = factory.CreateSession("10.254.0.1");

        // The first request is already an outage: the CSRF token's signing keys are stored in the database.
        using var response = await session.GetAsync("/api/auth/csrf", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.ServiceUnavailable);
        response.Headers.RetryAfter.ShouldNotBeNull();
        var problem = await response.ReadProblemAsync(Ct);
        problem.Code().ShouldBe("service_unavailable");
        var body = problem.GetRawText();
        body.ShouldNotContain("Npgsql", Case.Insensitive);
        body.ShouldNotContain("127.0.0.1");
    }

    [Fact]
    public async Task Unhandled_failure_returns_500_problem_with_code_and_no_internal_details()
    {
        await using var factory = api.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, ThrowAtTheEnd>()));
        using var client = factory.CreateClient(new() { BaseAddress = TerminalApiFactory.BaseAddress });

        using var response = await client.GetAsync(ThrowPath, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        var problem = await response.ReadProblemAsync(Ct);
        problem.Code().ShouldBe("internal_error");
        problem.GetRawText().ShouldNotContain("secret-detail");
    }

    // Added after the app's own pipeline, so the exception passes through the app's exception handler.
    private sealed class ThrowAtTheEnd : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Map(ThrowPath, branch => branch.Run(_ => throw new InvalidOperationException("secret-detail")));
        };
    }
}
