using Shouldly;
using Terminal.Contracts.Market;
using Terminal.Modules.PaperTrading.Fills;
using Terminal.Modules.PaperTrading.Orders;
using Xunit;

namespace Terminal.UnitTests;

public sealed class PaperOrderRulesTests
{
    private static readonly Guid InstrumentId = Guid.Parse("01938a4e-0000-7000-8000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Request_hash_ignores_decimal_spelling_and_case_but_not_any_field()
    {
        var hash = Normalize(new PlaceOrderRequest(InstrumentId, "buy", "limit", "day", 10m, 250.1m)).Hash();

        Normalize(new PlaceOrderRequest(InstrumentId, " BUY ", "Limit", null, 10.00m, 250.10m)).Hash().ShouldBe(hash);
        Normalize(new PlaceOrderRequest(InstrumentId, "buy", "limit", "gtc", 10m, 250.1m)).Hash().ShouldNotBe(hash);
        Normalize(new PlaceOrderRequest(InstrumentId, "buy", "limit", "day", 11m, 250.1m)).Hash().ShouldNotBe(hash);
        Normalize(new PlaceOrderRequest(InstrumentId, "buy", "limit", "day", 10m, 250.2m)).Hash().ShouldNotBe(hash);
        Normalize(new PlaceOrderRequest(InstrumentId, "sell", "limit", "day", 10m, 250.1m)).Hash().ShouldNotBe(hash);
        hash.Length.ShouldBe(64);
    }

    [Theory]
    [InlineData("buy", "limit", 0.0, 10.0, "quantity")]
    [InlineData("buy", "limit", 1.5, 10.0, "quantity")]
    [InlineData("buy", "limit", 1.0, null, "limitPrice")]
    [InlineData("buy", "market", 1.0, 10.0, "limitPrice")]
    [InlineData("hold", "limit", 1.0, 10.0, "side")]
    [InlineData("buy", "stop", 1.0, 10.0, "type")]
    public void Invalid_requests_name_the_field(string side, string type, double quantity, double? limit, string field)
    {
        var errors = new Dictionary<string, string[]>(StringComparer.Ordinal);

        OrderRequestRules.Normalize(new PlaceOrderRequest(InstrumentId, side, type, "day", (decimal)quantity, (decimal?)limit), errors).ShouldBeNull();

        errors.Keys.ShouldContain(field);
    }

    [Fact]
    public void Limit_prices_must_sit_exactly_on_their_tick()
    {
        var table = new TickSizeTable(
        [
            new TickRule(Markets.Bist, 100m, 249.90m, 0.10m),
            new TickRule(Markets.Bist, 250m, 499.75m, 0.25m),
            new TickRule(Markets.Us, 1m, null, 0.01m),
        ]);

        table.IsOnTick(Markets.Bist, 249.90m).ShouldBeTrue();
        table.IsOnTick(Markets.Bist, 250.25m).ShouldBeTrue();
        table.IsOnTick(Markets.Bist, 250.10m).ShouldBeFalse();
        table.IsOnTick(Markets.Us, 187.255m).ShouldBeFalse();
        table.IsOnTick(Markets.Us, 0m).ShouldBeFalse();
    }

    [Fact]
    public void Only_fresh_live_quotes_can_fill()
    {
        FillEligibility.IsUsable(Quote(Feeds.Synthetic, Now.AddSeconds(-5)), Now).ShouldBeTrue();
        FillEligibility.IsUsable(Quote(Feeds.AlpacaIex, Now), Now).ShouldBeTrue();
        FillEligibility.IsUsable(Quote(Feeds.Synthetic, Now.AddSeconds(-5.001)), Now).ShouldBeFalse();
        FillEligibility.IsUsable(Quote(Feeds.ApinoktamSnapshot, Now), Now).ShouldBeFalse();
        FillEligibility.IsUsable(Quote(Feeds.Synthetic, Now) with { Ask = null }, Now).ShouldBeFalse();
    }

    private static NormalizedOrder Normalize(PlaceOrderRequest request) =>
        OrderRequestRules.Normalize(request, new Dictionary<string, string[]>(StringComparer.Ordinal)).ShouldNotBeNull();

    private static MarketEvent Quote(string feed, DateTimeOffset at) => new()
    {
        EventId = Guid.NewGuid(),
        EventType = MarketEventType.Quote,
        InstrumentId = InstrumentId,
        Source = feed,
        Feed = feed,
        ExchangeTime = at,
        ReceivedAt = at,
        ProviderSequence = 1,
        Bid = 99m,
        Ask = 100m,
        CorrelationId = Guid.NewGuid(),
    };
}
