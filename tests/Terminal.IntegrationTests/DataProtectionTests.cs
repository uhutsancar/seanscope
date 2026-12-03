using System.Net;
using Npgsql;
using Shouldly;
using Terminal.Api.Http;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

/// <summary>The Data Protection key ring lives in PostgreSQL, so every API host on one database accepts the others' cookies.</summary>
public sealed class DataProtectionTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_session_and_csrf_token_from_one_host_are_accepted_by_another_and_after_a_restart()
    {
        var cookies = new CookieContainer();
        string token;
        await using (var hostA = new TerminalApiFactory(api.ConnectionString, api.Messaging))
        await using (var hostB = new TerminalApiFactory(api.ConnectionString, api.Messaging))
        {
            using var sessionA = hostA.CreateSession("10.251.0.1", cookies);
            using (var registered = await sessionA.RegisterAsync(TestUser.CreateUnique(), Ct))
            {
                registered.EnsureSuccessStatusCode();
            }

            token = (await sessionA.GetJsonAsync<CsrfTokenResponse>("/api/auth/csrf", Ct)).Token;

            using var sessionB = hostB.CreateSession("10.251.0.2", cookies);
            (await sessionB.GetMeAsync(Ct)).ShouldNotBeNull();
        }

        // Both hosts are gone; a new one reads the same key ring from the database.
        await using var restarted = new TerminalApiFactory(api.ConnectionString, api.Messaging);
        using var session = restarted.CreateSession("10.251.0.3", cookies);
        (await session.GetMeAsync(Ct)).ShouldNotBeNull();

        // A state-changing request carrying host A's token passes the antiforgery check (403 otherwise).
        using var logout = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        logout.Headers.Add("X-CSRF-TOKEN", token);
        using var response = await session.SendAsync(logout, Ct);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);

        await using var connection = new NpgsqlConnection(api.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var count = new NpgsqlCommand("SELECT count(*) FROM identity.data_protection_keys", connection);
        ((long)(await count.ExecuteScalarAsync(Ct))!).ShouldBeGreaterThan(0);
    }
}
