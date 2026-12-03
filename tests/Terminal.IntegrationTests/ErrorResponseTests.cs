using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Shouldly;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class ErrorResponseTests(ApiFixture api)
{
    private const string ThrowPath = "/test/throw";
    private const string DuplicatePath = "/test/duplicate";
    private const string WrappedDuplicatePath = "/test/duplicate-wrapped";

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

    // Two requests inserting the same key at once: the loser's unique violation, raw from Npgsql or wrapped by EF Core.
    [Theory]
    [InlineData(DuplicatePath)]
    [InlineData(WrappedDuplicatePath)]
    public async Task A_unique_violation_returns_409_conflict_problem_without_internal_details(string path)
    {
        await using var factory = api.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureServices(services => services.AddSingleton<IStartupFilter, ThrowAtTheEnd>()));
        using var client = factory.CreateClient(new() { BaseAddress = TerminalApiFactory.BaseAddress });

        using var response = await client.GetAsync(path, Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        var problem = await response.ReadProblemAsync(Ct);
        problem.Code().ShouldBe("conflict");
        var body = problem.GetRawText();
        body.ShouldNotContain("duplicate key", Case.Insensitive);
        body.ShouldNotContain("pk_conflict_probe", Case.Insensitive);
    }

    // Added after the app's own pipeline, so the exception passes through the app's exception handler.
    private sealed class ThrowAtTheEnd : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Map(ThrowPath, branch => branch.Run(_ => throw new InvalidOperationException("secret-detail")));
            app.Map(DuplicatePath, branch => branch.Run(InsertTwiceAsync));
            app.Map(WrappedDuplicatePath, branch => branch.Run(async context =>
            {
                try
                {
                    await InsertTwiceAsync(context);
                }
                catch (PostgresException exception)
                {
                    throw new DbUpdateException("An error occurred while saving the entity changes.", exception);
                }
            }));
        };

        private static async Task InsertTwiceAsync(HttpContext context)
        {
            await using var command = context.RequestServices.GetRequiredService<NpgsqlDataSource>().CreateCommand("""
                CREATE TEMP TABLE IF NOT EXISTS conflict_probe (id int CONSTRAINT pk_conflict_probe PRIMARY KEY);
                INSERT INTO conflict_probe VALUES (1), (1);
                """);
            await command.ExecuteNonQueryAsync(context.RequestAborted);
        }
    }
}
