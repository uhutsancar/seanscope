using Shouldly;
using Terminal.Modules.PaperTrading.Orders;
using Xunit;

namespace Terminal.UnitTests;

public sealed class PaperSettlementTests
{
    private const decimal BistRate = 0.0004m;

    [Fact]
    public void Plan_example_ten_at_250_partly_filled_four_at_249_90_settles_to_the_kurus()
    {
        var reserve = Settlement.LimitBuyReserve(10, 250m, BistRate);
        reserve.ShouldBe(2501.00m);

        var fill = Settlement.Buy(reserve, remaining: 10, quantity: 4, price: 249.90m, BistRate).ShouldNotBeNull();

        fill.Closed.ShouldBe(1000.40m);
        fill.Trade.ShouldBe(999.60m);
        fill.Commission.ShouldBe(0.39m);
        fill.Cost.ShouldBe(999.99m);
        fill.Released.ShouldBe(0.41m);
        (reserve - fill.Closed).ShouldBe(1500.60m);
    }

    [Fact]
    public void The_last_fill_closes_whatever_reserve_is_left()
    {
        var fill = Settlement.Buy(1500.60m, remaining: 6, quantity: 6, price: 250m, BistRate).ShouldNotBeNull();

        fill.Closed.ShouldBe(1500.60m);
        fill.Commission.ShouldBe(0.60m);
        fill.Released.ShouldBe(0m);
    }

    [Fact]
    public void Commission_rounds_down_so_a_fill_at_the_limit_never_exceeds_its_reserve()
    {
        var reserve = Settlement.LimitBuyReserve(7, 250.10m, BistRate);

        var fill = Settlement.Buy(reserve, remaining: 7, quantity: 3, price: 250.10m, BistRate).ShouldNotBeNull();

        fill.Commission.ShouldBe(0.30m);
        fill.Released.ShouldBeGreaterThanOrEqualTo(0m);
    }

    [Fact]
    public void Market_buy_reserves_a_five_percent_buffer_and_does_not_fill_beyond_it()
    {
        var reserve = Settlement.MarketBuyReserve(10, 100m, 0m);
        reserve.ShouldBe(1050m);

        Settlement.Buy(reserve, 10, 10, 105m, 0m).ShouldNotBeNull().Released.ShouldBe(0m);
        Settlement.Buy(reserve, 10, 10, 105.01m, 0m).ShouldBeNull();
    }

    [Fact]
    public void Sell_proceeds_are_the_trade_less_the_rounded_down_commission()
    {
        var sale = Settlement.Sell(4, 249.90m, BistRate);

        sale.Trade.ShouldBe(999.60m);
        sale.Commission.ShouldBe(0.39m);
        sale.Proceeds.ShouldBe(999.21m);
    }

    [Fact]
    public void Average_cost_weights_by_quantity()
    {
        Settlement.WeightedAverage(0, 0, 4, 249.90m).ShouldBe(249.90m);
        Settlement.WeightedAverage(4, 249.90m, 6, 250m).ShouldBe(249.96m);
    }
}
