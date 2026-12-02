using Shouldly;
using Terminal.Contracts.Market;
using Terminal.MarketWorker.Bars;
using Xunit;

namespace Terminal.UnitTests;

public sealed class MinuteBarEngineTests
{
    private static readonly TimeSpan LateWindow = TimeSpan.FromMinutes(2);
    private static readonly DateTimeOffset Minute = new(2026, 3, 9, 14, 0, 0, TimeSpan.Zero);
    private int nextId;

    private static MinuteBarEngine NewEngine() => new(MarketCalendar.For(Markets.Us, alwaysOpen: true), LateWindow);

    private TradeTick Trade(int seconds, decimal price, decimal quantity, int? receivedSeconds = null, string? id = null) => new(
        id ?? $"t{++nextId}",
        Minute.AddSeconds(seconds),
        Minute.AddSeconds(receivedSeconds ?? seconds),
        price,
        quantity);

    private static IReadOnlyList<BarChange> Feed(MinuteBarEngine engine, params TradeTick[] trades) =>
        [.. trades.SelectMany(trade => engine.Apply(trade).Changes)];

    [Fact]
    public void Open_high_low_close_and_volume_follow_the_trades_of_the_minute()
    {
        var engine = NewEngine();

        var changes = Feed(engine, Trade(5, 10m, 1), Trade(20, 12m, 2), Trade(40, 9m, 3), Trade(55, 11m, 1), Trade(65, 11.5m, 1));

        var closed = changes.Single(change => change.Kind == BarChangeKind.Closed).Bar;
        closed.Bucket.Start.ShouldBe(Minute);
        (closed.Values.Open, closed.Values.High, closed.Values.Low, closed.Values.Close).ShouldBe((10m, 12m, 9m, 11m));
        closed.Values.Volume.ShouldBe(7m);
        closed.Values.TradeCount.ShouldBe(4);
        closed.IsFinal.ShouldBeTrue();
    }

    [Fact]
    public void A_repeated_provider_trade_id_is_counted_once()
    {
        var engine = NewEngine();

        Feed(engine, Trade(5, 10m, 4, id: "same"), Trade(6, 10m, 4, id: "same"));

        engine.OpenSlot!.Values.Volume.ShouldBe(4m);
        engine.OpenSlot.Values.TradeCount.ShouldBe(1);
    }

    [Fact]
    public void An_out_of_order_trade_lands_in_its_own_bucket_and_position()
    {
        var engine = NewEngine();

        Feed(engine, Trade(40, 12m, 1), Trade(5, 10m, 1, receivedSeconds: 41));

        var open = engine.OpenSlot!;
        open.Bucket.Start.ShouldBe(Minute);
        open.Values.Open.ShouldBe(10m);
        open.Values.Close.ShouldBe(12m);
    }

    [Fact]
    public void A_late_trade_inside_the_window_revises_the_closed_bar()
    {
        var engine = NewEngine();
        Feed(engine, Trade(10, 10m, 1), Trade(70, 11m, 1));

        var changes = Feed(engine, Trade(30, 15m, 2, receivedSeconds: 120));

        var revised = changes.ShouldHaveSingleItem();
        revised.Kind.ShouldBe(BarChangeKind.Revised);
        revised.Bar.Bucket.Start.ShouldBe(Minute);
        revised.Bar.Revision.ShouldBe(1);
        (revised.Bar.Values.High, revised.Bar.Values.Close, revised.Bar.Values.Volume).ShouldBe((15m, 15m, 3m));
    }

    [Fact]
    public void A_trade_later_than_the_window_is_not_applied_but_is_counted()
    {
        var engine = NewEngine();
        Feed(engine, Trade(10, 10m, 1), Trade(70, 11m, 1));

        var changes = Feed(engine, Trade(30, 15m, 2, receivedSeconds: 60 + 121));

        changes.ShouldBeEmpty();
        engine.LateDropped.ShouldBe(1);
        engine.Slots.Single(slot => slot.Bucket.Start == Minute).Values.Volume.ShouldBe(1m);
    }

    [Fact]
    public void A_minute_without_trades_produces_no_bar()
    {
        var engine = NewEngine();

        var changes = Feed(engine, Trade(10, 10m, 1), Trade(130, 11m, 1));

        changes.Where(change => change.Kind == BarChangeKind.Closed).Select(change => change.Bar.Bucket.Start).ShouldBe([Minute]);
        engine.OpenSlot!.Bucket.Start.ShouldBe(Minute.AddMinutes(2));
    }

    [Fact]
    public void A_quiet_open_bar_is_closed_by_the_timer_once_its_late_window_has_passed()
    {
        var engine = NewEngine();
        Feed(engine, Trade(10, 10m, 1));

        engine.Expire(Minute.AddMinutes(1) + LateWindow - TimeSpan.FromSeconds(1)).ShouldBeEmpty();
        var closed = engine.Expire(Minute.AddMinutes(1) + LateWindow).ShouldHaveSingleItem();

        closed.Kind.ShouldBe(BarChangeKind.Closed);
        engine.OpenSlot.ShouldBeNull();
    }

    [Fact]
    public void Restored_state_still_recognises_trades_it_has_already_counted()
    {
        var first = NewEngine();
        Feed(first, Trade(10, 10m, 5, id: "a"), Trade(20, 11m, 5, id: "b"));
        var copy = first.Slots.Select(slot => slot with { Values = slot.Values.Copy(), Seen = [.. slot.Seen] }).ToList();

        var restarted = NewEngine();
        restarted.Restore(copy);
        Feed(restarted, Trade(10, 10m, 5, id: "a"), Trade(20, 11m, 5, id: "b"));

        restarted.OpenSlot!.Values.Volume.ShouldBe(10m);
    }
}
