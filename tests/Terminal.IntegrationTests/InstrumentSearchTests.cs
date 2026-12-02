using System.Net;
using Shouldly;
using Terminal.Contracts.Market;
using Terminal.IntegrationTests.Infrastructure;
using Xunit;

namespace Terminal.IntegrationTests;

public sealed class InstrumentSearchTests(ApiFixture api)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Symbol_and_name_prefixes_search_the_local_catalogue_without_any_outbound_http()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var before = api.Factory.OutboundHttp.Calls;

        var bySymbol = await SearchAsync(session, "q=thy");
        var byName = await SearchAsync(session, "q=garanti");

        bySymbol[0].Code.ShouldBe("BIST:THYAO");
        byName.ShouldContain(i => i.Code == "BIST:GARAN");
        api.Factory.OutboundHttp.Calls.ShouldBe(before);
        before.ShouldBe(0);
    }

    [Theory]
    [InlineData("ŞİŞE", "SISE")]
    [InlineData("sise", "SISE")]
    [InlineData("TÜRK HAVA", "THYAO")]
    [InlineData("turk hava", "THYAO")]
    [InlineData("ereğli", "EREGL")]
    [InlineData("İŞ BANK", "ISCTR")]
    [InlineData("ıs bank", "ISCTR")]
    [InlineData("Apple", "AAPL")]
    public async Task Search_ignores_case_and_turkish_characters(string query, string expectedSymbol)
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);

        var results = await SearchAsync(session, $"q={Uri.EscapeDataString(query)}");

        results.ShouldContain(i => i.Symbol == expectedSymbol);
    }

    [Fact]
    public async Task Exact_symbol_prefix_ranks_before_name_matches()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);

        var results = await SearchAsync(session, "q=a&limit=50");

        results.Count.ShouldBeGreaterThan(3);
        results.TakeWhile(i => i.Symbol.StartsWith('A')).Count().ShouldBeGreaterThan(0);
        results.SkipWhile(i => i.Symbol.StartsWith('A')).ShouldAllBe(i => !i.Symbol.StartsWith('A'));
    }

    [Fact]
    public async Task Market_filter_and_limit_narrow_the_results()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);

        var us = await SearchAsync(session, "market=us&limit=50");
        var two = await SearchAsync(session, "limit=2");

        us.Count.ShouldBe(20);
        us.ShouldAllBe(i => i.Market == "US" && i.Currency == "USD");
        two.Count.ShouldBe(2);
    }

    [Theory]
    [InlineData("limit=51")]
    [InlineData("limit=0")]
    [InlineData("market=LSE")]
    public async Task Out_of_range_parameters_fail_validation(string query)
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);

        using var response = await session.GetAsync($"/api/instruments?{query}", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.ReadProblemAsync(Ct)).Code().ShouldBe("validation_failed");
    }

    [Fact]
    public async Task Instrument_can_be_read_by_id_and_unknown_ids_are_404()
    {
        using var session = await api.CreateSignedInSessionAsync(Ct);
        var aapl = (await SearchAsync(session, "q=aapl"))[0];

        var read = await session.GetJsonAsync<InstrumentRef>($"/api/instruments/{aapl.Id}", Ct);
        using var missing = await session.GetAsync($"/api/instruments/{Guid.NewGuid()}", Ct);

        read.ShouldBe(aapl);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Catalogue_requires_a_session()
    {
        using var session = api.CreateSession();

        using var response = await session.GetAsync("/api/instruments?q=thy", Ct);

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    private static Task<List<InstrumentRef>> SearchAsync(ApiSession session, string query) =>
        session.GetJsonAsync<List<InstrumentRef>>($"/api/instruments?{query}", Ct);
}
